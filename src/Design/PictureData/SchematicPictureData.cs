// VPD-2 — the data block of a SCHEMATIC picture: what the page shows, as JSON.
//
// A wire is DRAWN as a filled outline, because some viewers paint a stroked path in the wrong colour (SchematicRenderer.DrawWire).
// Its centreline is here and nowhere in the drawing. Each component's pins are here too, at their points on the page, so a
// reader can follow the wiring without knowing any of circuitRF's symbols.

using CircuitRF.Design.Schematic;
using CircuitRF.Design.Symbol;

namespace CircuitRF.Design.PictureData;

public static class SchematicPictureData
{
    private const string About =
        "The schematic this picture shows, written by circuitRF. Coordinates are in schematic units, y down. pageToDrawing "
      + "[a,b,c,d,e,f] maps the picture's page (px,py, from its top left, y down) to the schematic: x = a*px + c*py + e, "
      + "y = b*px + d*py + f. A wire's xy is its centreline, x0,y0,x1,y1,... Wires and pins that share a point are connected; "
      + "wires that only cross are connected where junctions has their crossing; net labels with one name are one net. "
      + "Parameters are those the schematic shows; hiddenParameters counts the others that differ from the default. A cell's "
      + "pins and symbol are about its own origin: negate x if mirrorX, turn clockwise by rotation degrees, then add x,y.";

    /// <summary>
    /// The block for <paramref name="model"/>, whose render model is <paramref name="drawn"/>, on a page of
    /// <paramref name="width"/> by <paramref name="height"/> at <paramref name="zoom"/> with its top left at the pan point.
    /// What touches the page is written whole. Analyses, measurements and the technology reference are not on the page.
    /// </summary>
    public static PictureDataBlock Build(SchematicEditModel model, SchematicModel drawn, double panX, double panY, double zoom,
                                         double width, double height, bool includeHiddenParameters = false,
                                         int limitBytes = PictureDataBlock.FileLimitBytes)
    {
        double k = 1 / zoom, right = panX + width * k, bottom = panY + height * k;
        bool OnPage(double x0, double y0, double x1, double y1) => x0 <= right && x1 >= panX && y0 <= bottom && y1 >= panY;

        return PictureDataBlock.Build("schematic", About, w =>
        {
            w.Json.WriteNumber("gridSize", model.GridSize);
            w.Value("pageToDrawing", new[] { k, 0, 0, k, panX, panY });
        }, w =>
        {
            var names = new PictureCellNames();
            var cells = new Dictionary<string, PictureSymbol>(StringComparer.Ordinal);
            var shown = drawn.Components.Where(c => OnPage(c.FullBbMinX, c.FullBbMinY, c.FullBbMaxX, c.FullBbMaxY)).ToDictionary(c => c.Id);

            string? CellOf(EditableComponent c, SchematicComponent d)
            {
                if (c.CellRef is not { } cellRef) return null;
                if (!cells.TryGetValue(cellRef, out var cell))
                    cells[cellRef] = cell = new PictureSymbol
                    {
                        Name = names.Unique(PictureCellNames.Of(cellRef)),
                        Pins = [.. d.Ports.Select(p => new PicturePin { Name = p.Name, X = p.LocalX, Y = p.LocalY })],
                        // The primitives as the symbol file has them: they are the strokes on the page and hold nothing else. A
                        // picture in a symbol is the exception, since it is stored as a path.
                        Symbol = d.CellRefPrimitives?.Where(p => p is not BitmapPrimitive).ToList(),
                    };
                return cell.Name;
            }

            if (!w.Array("components", model.Components.Where(c => shown.ContainsKey(c.Id))
                                            .Select(c => RecordOf(c, shown[c.Id], CellOf(c, shown[c.Id]), includeHiddenParameters))))
                return false;

            // A label names the wire it sits on by its place in the list below, so the two are chosen together.
            var wires = model.Wires.Where(x => x.GetBoundingBox() is var b && OnPage(b.MinX, b.MinY, b.MaxX, b.MaxY)).ToList();
            if (!w.Array("wires", wires.Select(x => new PictureWire { Xy = [.. x.Points.SelectMany(p => new[] { p.X, p.Y })] })))
                return false;

            return w.Array("netLabels", model.NetLabels.Where(l => OnPage(l.X, l.Y, l.X, l.Y)).Select(l => new PictureNetLabel
                   {
                       Name = l.Name, X = l.X, Y = l.Y,
                       Wire = l.IsAnchored && wires.FindIndex(x => x.Id == l.OwnerWireId) is >= 0 and var i ? i : null,
                       AtX = l.IsAnchored ? l.X - l.OffsetX : null, AtY = l.IsAnchored ? l.Y - l.OffsetY : null,
                   }))
                && w.Array("junctions", drawn.ConnectionDots.Where(d => OnPage(d.X, d.Y, d.X, d.Y)).Select(d => new[] { d.X, d.Y }))
                && w.Array("graphics", Graphics(drawn).Where(g => SymbolGeometry.BboxOf(g.Shape) is var b && OnPage(b.MinX, b.MinY, b.MaxX, b.MaxY)))
                && Images()
                && w.Array("cells", cells.Values);

            bool Images()
            {
                int n = drawn.Bitmaps.Count(b => OnPage(b.X, b.Y, b.X + b.Width, b.Y + b.Height));
                if (n > 0) w.Json.WriteNumber("imagesLeftOut", n);
                return true;
            }
        }, limitBytes);
    }

    private static IEnumerable<PictureGraphic> Graphics(SchematicModel drawn)
    {
        static string? Argb(uint? c) => c is { } v ? $"#{v:x8}" : null;
        return drawn.Shapes.Select(s => new PictureGraphic
        {
            Shape = s.Primitive, Argb = Argb(s.ColorArgb), FillArgb = Argb(s.FillArgb), LineWidth = s.LineWidth,
            Dashed = s.Dashed ? true : null, Arrowheads = s.Arrowheads == ArrowheadStyle.None ? null : s.Arrowheads,
        }).Concat(drawn.Texts.Select(t => new PictureGraphic { Shape = t.Primitive }));
    }

    private static PictureComponent RecordOf(EditableComponent c, SchematicComponent drawn, string? cell, bool includeHidden)
    {
        var lines = c.LabelParameters().ToHashSet();
        var defaults = c.CellRef is null ? ComponentTypeRegistry.DefaultParameters(c.Symbol, c.PortCount) : [];
        // A blank value states nothing, and a default is what a new part has already.
        var hidden = c.Parameters.Where(p => !lines.Contains(p) && !string.IsNullOrWhiteSpace(p.Expression)
                                             && !defaults.Any(d => d.Name == p.Name && d.Expression == p.Expression && d.Unit == p.Unit)).ToList();
        string Shown(EditableParameter p)
            => c.ShowFileNameOnly && p.Name == "File" ? EditableComponent.FileNameOf(p.Expression) : p.Expression;

        var parameters = lines.Where(p => !string.IsNullOrEmpty(p.Expression))
            .Select(p => new PictureParameter { Name = p.Name, Value = Shown(p), Unit = NullIfEmpty(p.Unit) }).ToList();
        if (includeHidden)
            parameters.AddRange(hidden.Select(p => new PictureParameter
            {
                Name = p.Name, Value = IsPath(c, p) ? EditableComponent.FileNameOf(p.Expression) : p.Expression,
                Unit = NullIfEmpty(p.Unit), Shown = false,
            }));

        return new PictureComponent
        {
            Name = c.InstanceName,
            Type = cell is not null ? "Cell" : c.UnknownSymbolRawName ?? c.Symbol.ToString(),
            Cell = cell,
            X = c.X, Y = c.Y,
            Rotation = c.Rotation switch { SymbolRotation.R90 => 90, SymbolRotation.R180 => 180, SymbolRotation.R270 => 270, _ => 0 },
            MirrorX = c.MirrorX,
            Disabled = c.Disable == DisableState.None ? null : c.Disable.ToString().ToLowerInvariant(),
            ShowType = c.ShowTypeLabel ? null : false,
            ShowName = c.ShowInstanceName ? null : false,
            LabelOffsets = c.LabelOffsets.Any(o => o != (0, 0)) ? [.. c.LabelOffsets.SelectMany(o => new[] { o.DX, o.DY })] : null,
            Footprint = NullIfEmpty(c.FootprintLabelText()),
            Parameters = parameters,
            HiddenParameters = includeHidden || hidden.Count == 0 ? null : hidden.Count,
            Pins = [.. drawn.Ports.Select((p, i) =>
            {
                var (x, y) = SchematicGeometry.LocalToWorld(p.LocalX, p.LocalY, c.X, c.Y, c.Rotation, c.MirrorX);
                return new PicturePin { Name = p.Name, X = x, Y = y, Detached = c.IsPortDetached(i) ? true : null };
            })],
        };
    }

    /// <summary>A hidden parameter that is a file, or whose value is a place on this computer: only the file's name leaves.</summary>
    private static bool IsPath(EditableComponent c, EditableParameter p)
        => ComponentTypeRegistry.IsFilePathParameter(c.Symbol, p.Name) || p.Name == "File"
           || p.Expression.Trim().Trim('"') is var v && (v.StartsWith('/') || v.StartsWith('~') || v.StartsWith(@"\\")
                                                       || v.Length > 2 && char.IsAsciiLetter(v[0]) && v[1] == ':' && v[2] is '/' or '\\');

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}

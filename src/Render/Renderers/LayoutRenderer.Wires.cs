// Bond wires in the plan view: those of every cell the layout places, and the layout's own for a host that draws no wire overlay
// (the editor's overlay draws, selects and edits them).

using CircuitRF.Design.Layout;
using SkiaSharp;

namespace CircuitRF.Render;

public static partial class LayoutRenderer
{
    /// <summary>A cell whose wires span fewer device pixels than this shows none.</summary>
    private const double WireLodPixels = 4;

    /// <summary>A package's lead over the board's copper: enough to see it by, and the copper through it.</summary>
    private const byte LeadAlpha = 0x9C;

    private static void DrawBondWires(SKCanvas canvas, LayoutView view, Technology? tech, IReadOnlyList<LayoutSpatialEntry> candidates,
                                      IReadOnlyDictionary<int, LayoutInstance> dragOverrides, LayoutRenderOptions opts, PathSpace ps, double scaleUm,
                                      LayoutFrameCounters counters, SKRect visible)
    {
        if (tech is { WiresVisible: false }) return;
        var steps = new Dictionary<string, PlacedWires>(StringComparer.Ordinal);   // one answer per cell per frame
        double dbuPerNm = view.DbuPerMicron / 1000.0;
        using var pen = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, Color = opts.Theme.BondWire };

        void Draw(double[] xyNm, double diameterNm)
        {
            using var path = new SKPath();
            for (int i = 0; i < xyNm.Length; i += 2)
            {
                float x = ps.X(xyNm[i] * dbuPerNm), y = ps.Y(xyNm[i + 1] * dbuPerNm);
                if (i == 0) path.MoveTo(x, y); else path.LineTo(x, y);
            }
            // Its true thickness, and never thinner than a line can be seen.
            pen.StrokeWidth = (float)Math.Max(diameterNm / 1000.0, 1.0 / scaleUm);
            var at = path.Bounds;
            at.Inflate(pen.StrokeWidth, pen.StrokeWidth);
            if (at.IntersectsWith(visible)) canvas.DrawPath(path, pen);
        }

        // the leads first, whole, so that every wire drawn after them lands on one that is there to be seen
        using var plate = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = Em3dSectionRenderer.PackageLead.WithAlpha(LeadAlpha) };
        using var rim = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = (float)(1.5 / scaleUm), Color = Em3dSectionRenderer.PackageLeadEdge };
        void Lead(double[] xyNm)
        {
            using var path = new SKPath();
            for (int i = 0; i < xyNm.Length; i += 2)
            {
                float x = ps.X(xyNm[i] * dbuPerNm), y = ps.Y(xyNm[i + 1] * dbuPerNm);
                if (i == 0) path.MoveTo(x, y); else path.LineTo(x, y);
            }
            path.Close();
            canvas.DrawPath(path, plate);
            canvas.DrawPath(path, rim);
        }
        bool wired = opts.BondWires is not null || opts.OwnWiresOverlaid;
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
                foreach (var wire in opts.BondWires?.AllWires() ?? [])
                    if (wire.Points.Count >= 2) Draw([.. wire.Points.SelectMany(p => new double[] { p.X, p.Y })], wire.DiameterNm);

            foreach (var entry in candidates)
            {
                if (entry.Kind != SpatialEntryKind.Instance || entry.Index < 0 || entry.Index >= view.Instances.Count) continue;
                var inst = dragOverrides.TryGetValue(entry.Index, out var moved) ? moved : view.Instances[entry.Index];
                if (!steps.TryGetValue(inst.CellRef, out var wires))
                {
                    var step = CellHierarchy.ResolveForWalk(inst, opts.BaseDir ?? "", new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0, tech);
                    steps[inst.CellRef] = wires = step.State == InstanceResolutionState.Resolved ? PlacedWires.Of(step.SourceView!, step.ResolvedCellDir!) : PlacedWires.None;
                }
                counters.PlacesWires |= wires.Wires.Count > 0;
                if (wires.Wires.Count + wires.Leads.Count == 0 || Math.Max(wires.MaxX - wires.MinX, wires.MaxY - wires.MinY) / 1000.0 * inst.Mag * scaleUm < WireLodPixels) continue;

                double[] box = [wires.MinX, wires.MinY, wires.MaxX, wires.MinY, wires.MaxX, wires.MaxY, wires.MinX, wires.MaxY];
                for (int row = 0; row < Math.Max(1, inst.Rows); row++)
                    for (int col = 0; col < Math.Max(1, inst.Cols); col++)
                    {
                        var at = PlacedWires.Through(box, inst, row, col, view.DbuPerMicron);
                        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                        for (int i = 0; i < at.Length; i += 2)
                        {
                            float x = ps.X(at[i] * dbuPerNm), y = ps.Y(at[i + 1] * dbuPerNm);
                            (x0, y0, x1, y1) = (Math.Min(x0, x), Math.Min(y0, y), Math.Max(x1, x), Math.Max(y1, y));
                        }
                        if (x1 < visible.Left || x0 > visible.Right || y1 < visible.Top || y0 > visible.Bottom) continue;
                        if (pass == 0)
                        {
                            foreach (var l in wires.Leads)
                                if (l.Always || wired || wires.Wires.Count > 0) Lead(PlacedWires.Through(l.XyNm, inst, row, col, view.DbuPerMicron));
                        }
                        else foreach (var w in wires.Wires) Draw(PlacedWires.Through(w.XyNm, inst, row, col, view.DbuPerMicron), w.DiameterNm * inst.Mag);
                    }
            }
        }
    }
}

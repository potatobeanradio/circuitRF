// L8b D5 — the PLAN-VIEW surface-mesh overlay.
//
// This is the one place L8b reverses an earlier decision, and it reverses it for a good reason.
// LayoutRenderer.Mesh.cs draws kernel A's mesh as an INSET CROSS-SECTION PANEL, and its header says
// why: "the mesh lives in the CROSS-SECTION plane (x across the line, y above the ground plane); the
// layout canvas shows the PLAN view. There is no coordinate mapping between them, so painting mesh
// segments onto plan-view artwork would be a picture of nothing." That was correct and it STAYS
// correct for kernel A, which still exists and still produces cross-section meshes.
//
// Kernel B's surface mesh lives in the SAME (x, y) plane the canvas already draws. For the first time
// the coordinate mapping exists, and §10.5's "a system layer superimposed on the geometry drawing
// cell boundaries" is the right picture. Both overlays are here; WHICH ONE IS DRAWN FOLLOWS FROM
// WHICH MESH WAS COMPUTED, NOT FROM A MODE.
//
// R-em-15's contract is copied EXACTLY, as the inset already copies it from ShowPCellPins: never
// layer geometry, never counted in LayoutFrameCounters, never reachable by any exporter, defaulting
// to false so every export / one-shot render draws no mesh BY CONSTRUCTION, with the toggle default
// at the VM layer. This method takes no LayoutFrameCounters — deliberately, so "contributes to no
// geometry count" is true by construction rather than by remembering not to increment one.
//
// The engine works in METRES (R-mom-2) and the canvas in DBU. The mapping is one scalar because
// PlanarExtractor deliberately does NOT translate or centre the geometry: metres = dbu / (dbuPerMicron
// × 1e6), so metres → DBU is a multiply and nothing else. Do not add a centring step to the extractor
// without also giving this overlay the offset.

using SkiaSharp;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Render;

public static partial class LayoutRenderer
{
    /// <summary>Cell-boundary stroke, device pixels — constant at any zoom, like every other overlay
    /// stroke in this renderer.</summary>
    private const float PlanarMeshStrokeDevicePixels = 0.9f;

    /// <summary>
    /// Below this many device pixels per cell the individual boundaries stop being readable and the
    /// overlay would just be a solid wash. It then draws the mesh EXTENT only, so a user who has
    /// zoomed out still sees that a mesh exists and where — rather than a misleading solid block.
    /// </summary>
    private const double PlanarMeshMinCellDevicePixels = 2.5;

    /// <summary>
    /// Whether the current-density heat map also colours the cells the solver GREW beyond the drawn
    /// metal — the uniform calibration feed <c>PlanarFeedExtension</c> adds at a port whose own feed
    /// is too short. Off: the lead is not artwork, and colouring it paints current density outside
    /// the metal the user drew. The currents on it are still computed, still in the map and still in
    /// its normalisation; set this true to see them.
    /// </summary>
    internal static readonly bool ShowCurrentDensityOutsideDrawnMetal = false;

    /// <summary>
    /// Draws the surface mesh over the artwork, in world coordinates.
    ///
    /// <para><b>L8e provision, and the whole of it.</b> §10.5's current-density heat map is a
    /// PER-CELL SCALAR added later, not a rewrite: <paramref name="cellScalar"/> is that scalar, and
    /// passing null — which is all L8b ever does — takes the plain cell-boundary path. One
    /// colour-per-cell path with a null scalar today is the entire provision needed, and it is
    /// deliberately not exercised here because a heat map needs a SOLUTION to display and there is
    /// no solver until L8d.</para>
    /// </summary>
    internal static void DrawPlanarMeshOverlay(
        SKCanvas canvas, PlanarMeshReport report, LayoutRenderTheme theme,
        PathSpace ps, double dbuPerMicron, double scaleUm,
        Func<int, double>? cellScalar = null,
        Func<int, bool>? cellShown = null,
        IReadOnlyList<PlanarCurrentPiece>? pieces = null,
        double piecesMax = 0)
    {
        var cells = report.Mesh.Cells;
        if (cells.Count == 0) return;

        // metres → DBU. The extractor preserves layout coordinates, so there is no offset.
        double toDbu = dbuPerMicron * 1e6;

        float stroke = DevicePixelsToPathSpace(scaleUm, PlanarMeshStrokeDevicePixels);

        // ── Which branch: ask the TYPICAL cell size, never the smallest ────────────────────────
        //
        // Owner report, 2026-08-11: "the mesh rendering with conformal boundary cells is wrong at
        // some zoom levels — it certainly changes depending on zoom, and might be wrong at all of
        // them." It was, and this line is why.
        //
        // The decision used to read report.MinCellEdgeM — the GLOBALLY SMALLEST cell edge. With edge
        // meshing on (the default) the smallest cell is a refined sliver at a conductor rim and is a
        // small fraction of the bulk pitch, so ONE refined row dragged the WHOLE overlay into the
        // decimated branch — which draws grid rectangles and ignores every cut. Measured on a 20 mm
        // taper on the PCB starter: smallest edge 42.1 µm against a median grid step of 350.8 µm,
        // 8.3× — so the cut cells only appeared once the zoom was 8.3× past where they were already
        // perfectly readable, and at the natural fit-the-design zoom the conformal mesh was drawn
        // entirely as staircase rectangles. Staircase never showed it because for staircase the grid
        // rectangle IS the cell, so the wrong branch draws the right picture.
        //
        // The honest question is "can a user read individual cell boundaries?", which is about the
        // spacing they mostly see. The median of the mesh's own tensor grid steps answers it, and it
        // comes from PlanarMesh.GridX/GridY — the gridlines, a far smaller array than the cells.
        using var cellPaint = new SKPaint
        {
            Color       = theme.PlanarMeshCell.WithAlpha(200),
            IsStroke    = true,
            StrokeWidth = stroke,
            IsAntialias = true,
        };

        if (WouldDecimatePlanarMesh(report, scaleUm) && cellScalar is null)
        {
            // Too dense to draw every line — DECIMATE, do not collapse.
            //
            // Owner report, 2026-08-09: "Mesh does not render at low zoom levels. Need to see it at
            // all zoom levels." This branch used to draw the mesh's own bounding rectangle and
            // nothing else — which lands exactly on the artwork's own outline and therefore reads as
            // "the mesh did not render", measured at 610 differing pixels against 13,085 one zoom
            // step up. A mesh you cannot see is indistinguishable from a Mesh button that did
            // nothing, which is the bug next door.
            //
            // The surface mesh is a TENSOR-PRODUCT grid (L8b: per-axis spacing), so the honest
            // reduction is to draw a SUBSET OF THE REAL GRID LINES — every k-th distinct edge, with
            // k chosen so the drawn spacing clears the pixel floor. Every line drawn is a line that
            // is really there; only some are omitted. That degrades continuously all the way out and
            // still reads as a mesh, which a rectangle does not.
            DrawDecimatedGrid(canvas, cells, ps, toDbu, scaleUm, cellPaint);
            return;
        }

        if (cellScalar is null)
        {
            // One batched path for every cell boundary — the same batching rule DrawLayer's opaque
            // stroke pass uses, and for the same reason: overlapping identical strokes are idempotent.
            using var path = new SKPath();
            if (report.Mesh.Merge is { } merge)
                // PM-3 — the mesh is SOLVED in a merged basis: draw an internal edge only where it is
                // still the face of its own unknown, so the picture matches the count in the panel.
                AddMergedCells(path, report.Mesh, merge, ps, toDbu);
            else
                foreach (var c in cells) AddCell(path, c, ps, toDbu);
            canvas.DrawPath(path, cellPaint);
            return;
        }

        // L8e's path: one colour per cell. Not reached in L8b.
        using var fill = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };

        // PMS-6 R-pms6-2 — a local-grid map is drawn per support PIECE (a block cut at its strips' edges), because one
        // colour per block would average across the strips a refinement step exists to resolve. Then the block outlines
        // over them, so the mesh the colours sit on is still visible.
        if (pieces is not null)
        {
            foreach (var pc in pieces)
            {
                if (cellShown is not null && !cellShown(pc.Cell)) continue;
                fill.Color = HeatColor(piecesMax > 0 ? pc.Magnitude / piecesMax : 0, theme);
                if (pc.Ring is { } ring)
                {
                    // PCM-6 — a band element is coloured as its own polygon, never its bounding box.
                    using var piecePath = new SKPath();
                    AddRing(piecePath, ring, ps, toDbu);
                    canvas.DrawPath(piecePath, fill);
                    continue;
                }
                float x0 = ps.X(pc.XMin * toDbu), x1 = ps.X(pc.XMax * toDbu);
                float y0 = ps.Y(pc.YMax * toDbu), y1 = ps.Y(pc.YMin * toDbu);
                canvas.DrawRect(SKRect.Create(x0, y0, x1 - x0, y1 - y0), fill);
            }
            using var outline = new SKPath();
            foreach (var c in cells) AddCell(outline, c, ps, toDbu);
            canvas.DrawPath(outline, cellPaint);
            return;
        }
        for (int i = 0; i < cells.Count; i++)
        {
            if (cellShown is not null && !cellShown(i)) continue;
            var c = cells[i];
            fill.Color = HeatColor(cellScalar(i), theme);
            if (c.Region is null && c.Shape is null)
            {
                float x0 = ps.X(c.XMin * toDbu), x1 = ps.X(c.XMax * toDbu);
                float y0 = ps.Y(c.YMax * toDbu), y1 = ps.Y(c.YMin * toDbu);
                canvas.DrawRect(SKRect.Create(x0, y0, x1 - x0, y1 - y0), fill);
                continue;
            }
            using var cellPath = new SKPath();
            AddCell(cellPath, c, ps, toDbu);
            canvas.DrawPath(cellPath, fill);
        }
    }

    /// <summary>
    /// Whether the overlay falls back to a decimated grid at this zoom — the ONE expression the
    /// branch above is chosen by, exposed so it can be gated directly rather than inferred from
    /// pixels. A pixel comparison cannot separate "the cuts were drawn" from "the cell set differs"
    /// (conformal merges slivers, so even the decimated pictures differ) — which is exactly how the
    /// first attempt at a gate for this passed against the unfixed code.
    /// </summary>
    /// <param name="scaleUm">Device pixels per micron — the canvas's own zoom.</param>
    internal static bool WouldDecimatePlanarMesh(PlanarMeshReport report, double scaleUm)
        => TypicalGridStepM(report) * scaleUm * 1e6 < PlanarMeshMinCellDevicePixels;

    /// <summary>
    /// The median step of the mesh's own tensor-product grid, metres — the size of cell a user mostly
    /// sees, which is what decides whether individual boundaries are readable.
    ///
    /// <para><b>Deliberately NOT <c>PlanarMeshReport.MinCellEdgeM</c>.</b> That is the globally
    /// smallest edge, which with edge meshing on belongs to a refined sliver at a conductor rim; using
    /// it let one refined row decide the representation of the entire overlay. See the caller's own
    /// note for the measurement that established the gap.</para>
    ///
    /// <para>Falls back to the smallest edge for a mesh with no usable grid — a degenerate case that
    /// then behaves exactly as it did before.</para>
    /// </summary>
    private static double TypicalGridStepM(PlanarMeshReport report)
    {
        var gx = report.Mesh.GridX;
        var gy = report.Mesh.GridY;

        int n = Math.Max(gx.Count - 1, 0) + Math.Max(gy.Count - 1, 0);
        if (n <= 0) return report.MinCellEdgeM;

        var steps = new double[n];
        int k = 0;
        for (int i = 1; i < gx.Count; i++) steps[k++] = gx[i] - gx[i - 1];
        for (int i = 1; i < gy.Count; i++) steps[k++] = gy[i] - gy[i - 1];

        Array.Sort(steps);
        return steps[steps.Length / 2];
    }

    /// <summary>
    /// One cell's outline. <b>A CONFORMAL boundary cell is a polygon, not an <c>SKRect</c></b>, and
    /// the overlay is the only place a user can SEE that the mesh followed the metal — so this is the
    /// feature's own evidence rather than a cosmetic detail. A whole rectangle still takes
    /// <c>AddRect</c>, so a Manhattan overlay is drawn by exactly the call that drew it before.
    /// </summary>
    private static void AddCell(SKPath path, PlanarCell c, PathSpace ps, double toDbu)
    {
        // PCM-6 R-pcm6-2 — a band element (a triangle, a rotated rectangle, a curved-row trapezoid) is drawn as its own
        // polygon; its XMin…YMax are only the ring's bounding box.
        if (c.Shape is { } shape)
        {
            AddRing(path, shape.Ring, ps, toDbu);
            return;
        }
        if (c.Region is null)
        {
            float x0 = ps.X(c.XMin * toDbu), x1 = ps.X(c.XMax * toDbu);
            float y0 = ps.Y(c.YMax * toDbu), y1 = ps.Y(c.YMin * toDbu);   // Y is flipped in path space
            path.AddRect(SKRect.Create(x0, y0, x1 - x0, y1 - y0));
            return;
        }

        foreach (var piece in c.Region.Pieces)
        {
            if (piece.Count < 3) continue;
            path.MoveTo(ps.X(piece[0].X * toDbu), ps.Y(piece[0].Y * toDbu));
            for (int k = 1; k < piece.Count; k++)
                path.LineTo(ps.X(piece[k].X * toDbu), ps.Y(piece[k].Y * toDbu));
            path.Close();
        }
    }

    private static void AddRing(SKPath path, IReadOnlyList<EmPoint> ring, PathSpace ps, double toDbu)
    {
        if (ring.Count < 3) return;
        path.MoveTo(ps.X(ring[0].X * toDbu), ps.Y(ring[0].Y * toDbu));
        for (int k = 1; k < ring.Count; k++) path.LineTo(ps.X(ring[k].X * toDbu), ps.Y(ring[k].Y * toDbu));
        path.Close();
    }

    /// <summary>
    /// <b>PM-3 — the merged mesh's outline: what is solved, not what is gridded.</b> Under Mesh as
    /// Merged Shapes the cells and the grid are unchanged, but an interior gridline of a run carries no
    /// unknown of its own — the current across it is a fixed fraction of the neighbouring merged
    /// shapes' — so drawing it would show a mesh finer than the one being solved, and the picture
    /// would disagree with the unknown count beside it. An edge is drawn when it is the rim of the
    /// metal (no rooftop crosses it) or when the rooftop across it is still the face of its own
    /// unknown (<see cref="PlanarRooftopMerge.IsSolvedFace"/>); the merge is READ, never re-derived.
    /// A cut cell is never merged, nor is any neighbour of one, so it is drawn whole exactly as
    /// <see cref="AddCell"/> draws it. With nothing merged the merge is not attached and this is not
    /// reached, so that overlay is the plain one to the pixel.
    /// </summary>
    internal static void AddMergedCells(SKPath path, PlanarMesh mesh, PlanarRooftopMerge merge,
                                        PathSpace ps, double toDbu)
    {
        var hidden = HiddenSides(mesh, merge);
        var cells  = mesh.Cells;
        for (int i = 0; i < cells.Count; i++)
        {
            var c = cells[i];
            if (c.Region is not null) { AddCell(path, c, ps, toDbu); continue; }
            float x0 = ps.X(c.XMin * toDbu), x1 = ps.X(c.XMax * toDbu);
            float y0 = ps.Y(c.YMin * toDbu), y1 = ps.Y(c.YMax * toDbu);
            int h = hidden[i];
            if ((h & SideLeft)   == 0) { path.MoveTo(x0, y0); path.LineTo(x0, y1); }
            if ((h & SideRight)  == 0) { path.MoveTo(x1, y0); path.LineTo(x1, y1); }
            if ((h & SideBottom) == 0) { path.MoveTo(x0, y0); path.LineTo(x1, y0); }
            if ((h & SideTop)    == 0) { path.MoveTo(x0, y1); path.LineTo(x1, y1); }
        }
    }

    private const int SideLeft = 1, SideRight = 2, SideBottom = 4, SideTop = 8;

    /// <summary>Per cell, the sides NOT drawn under the merge: a side whose rooftop is an interior
    /// gridline of a run. An X rooftop joins <c>CellA</c> (lower x) to <c>CellB</c> across A's right
    /// side; a Y rooftop joins them across A's top. Vertical bases join nothing in the plane.</summary>
    internal static int[] HiddenSides(PlanarMesh mesh, PlanarRooftopMerge merge)
    {
        var hidden = new int[mesh.Cells.Count];
        for (int e = 0; e < mesh.Bases.Count; e++)
        {
            var b = mesh.Bases[e];
            if (b.Direction == PlanarBasisDirection.Z || merge.IsSolvedFace(e)) continue;
            if (b.Direction == PlanarBasisDirection.X) { hidden[b.CellA] |= SideRight; hidden[b.CellB] |= SideLeft; }
            else                                       { hidden[b.CellA] |= SideTop;   hidden[b.CellB] |= SideBottom; }
        }
        return hidden;
    }

    /// <summary>How many internal edges the merged overlay draws — the rooftops that are still a
    /// face. The gate: it equals what the merge says is solved.</summary>
    internal static int MergedOverlayInternalEdgeCount(PlanarMesh mesh, PlanarRooftopMerge merge)
    {
        int n = 0;
        for (int e = 0; e < mesh.Bases.Count; e++)
            if (mesh.Bases[e].Direction != PlanarBasisDirection.Z && merge.IsSolvedFace(e)) n++;
        return n;
    }

    /// <summary>
    /// The L8e heat-map ramp. <b>Single-hue, alpha-graded, over the mesh's own colour</b> rather than
    /// a rainbow: a rainbow needs a legend to be read at all, reads differently to a colour-blind
    /// user, and implies precision this quantity does not have. Alpha over one hue reads as "more
    /// current here" with no legend, and the SCALE — with its units and its normalisation — is stated
    /// in words beside it (<c>PlanarCurrentDensityMap.ScaleCaption</c>, R-res-8) rather than left to
    /// be guessed from the colours.
    /// </summary>
    private static SKColor HeatColor(double t, LayoutRenderTheme theme)
    {
        t = double.IsFinite(t) ? Math.Clamp(t, 0, 1) : 0;
        var c = theme.PlanarMeshCell;
        return new SKColor(c.Red, c.Green, c.Blue, (byte)Math.Round(40 + 200 * t));
    }

    /// <summary>
    /// §10.6's "show the de-embedding reference plane in the layout, so its location is never a
    /// mystery" — a line across the conductor at each port's own cut.
    ///
    /// <para><b>Nothing here is computed.</b> L8d's D2 fixes the calibration's cut at the shared edge of the
    /// two outermost cells, one cell in from the drawn metal; a port's De-embed distance moves the published plane, not this cut, and
    /// is drawn by <see cref="DrawShiftedPlanes"/>. This draws <c>PlanarPortResolution.ReferencePlaneM</c> verbatim,
    /// between that port's own outermost transverse gridlines.</para>
    /// </summary>
    internal static void DrawPlanarReferencePlanes(
        SKCanvas canvas, IReadOnlyList<PlanarPortResolution> ports, LayoutRenderTheme theme,
        PathSpace ps, double dbuPerMicron, double scaleUm)
    {
        if (ports.Count == 0) return;

        double toDbu = dbuPerMicron * 1e6;
        float stroke = DevicePixelsToPathSpace(scaleUm, 2.0f);

        using var paint = new SKPaint
        {
            Color       = theme.Selection,
            IsStroke    = true,
            StrokeWidth = stroke,
            IsAntialias = true,
            StrokeCap   = SKStrokeCap.Round,
        };

        foreach (var p in ports)
        {
            if (p.TransverseLines.Count < 2) continue;
            double t0 = p.TransverseLines[0] * toDbu;
            double t1 = p.TransverseLines[^1] * toDbu;
            double plane = p.ReferencePlaneM * toDbu;

            // Direction X means current flows along x, so the cut is a line of constant x.
            if (p.Direction == PlanarBasisDirection.X)
                canvas.DrawLine(ps.X(plane), ps.Y(t0), ps.X(plane), ps.Y(t1), paint);
            else
                canvas.DrawLine(ps.X(t0), ps.Y(plane), ps.X(t1), ps.Y(plane), paint);
        }
    }

    /// <summary>Where <paramref name="label"/>'s own De-embed distance puts its reference plane, or null when it states none or is not
    /// an edge port on a conductor.</summary>
    private static PlanarShiftedPlane? LabelPlane(LabelShape label, LayoutPortDirection.ConductorLookup? conductorAt, int dbuPerMicron)
    {
        if (label.PortDeembed is not > 0 || label.PortKind is not (null or PlanarPortKind.Edge) || conductorAt is null
            || LayoutPortDirection.Resolve(conductorAt, label) is not { Interior: false } hint) return null;
        var (ux, uy) = LayoutPortDirection.UnitVector(hint.Direction);
        var (px, py) = LayoutPortDirection.PerpendicularVector(hint.Direction);
        double m = 1e-6 / dbuPerMicron, d = label.PortDeembed.Value, half = hint.WidthDbu / 2.0;
        double x = hint.PlaneX + ux * d, y = hint.PlaneY + uy * d;
        return new PlanarShiftedPlane(0, new EmPoint((x - px * half) * m, (y - py * half) * m), new EmPoint((x + px * half) * m, (y + py * half) * m));
    }

    /// <summary>brief-em-port-plane-shift — each port's reference plane moved into its line: dashed, across the port's own width,
    /// with a short overhang so it reads over the metal's edges.</summary>
    private static void DrawShiftedPlanes(SKCanvas canvas, IReadOnlyList<PlanarShiftedPlane> planes, LayoutRenderTheme theme,
                                          PathSpace ps, double dbuPerMicron, double scaleUm)
    {
        double toDbu = dbuPerMicron * 1e6;
        float dash = DevicePixelsToPathSpace(scaleUm, 6f), over = DevicePixelsToPathSpace(scaleUm, 5f);
        using var paint = new SKPaint
        {
            Color = theme.Selection, IsStroke = true, StrokeWidth = DevicePixelsToPathSpace(scaleUm, 2.0f), IsAntialias = true,
            PathEffect = SKPathEffect.CreateDash([dash, dash * 0.6f], 0),
        };
        foreach (var p in planes)
        {
            float x0 = ps.X(p.A.X * toDbu), y0 = ps.Y(p.A.Y * toDbu), x1 = ps.X(p.B.X * toDbu), y1 = ps.Y(p.B.Y * toDbu);
            float len = MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
            if (!(len > 0)) continue;
            float ux = (x1 - x0) / len * over, uy = (y1 - y0) / len * over;
            canvas.DrawLine(x0 - ux, y0 - uy, x1 + ux, y1 + uy, paint);
        }
    }

    /// <summary>
    /// Draw a readable subset of a tensor-product mesh's grid lines: every k-th distinct X edge and
    /// every k-th distinct Y edge, k chosen per axis so consecutive drawn lines are at least
    /// <see cref="PlanarMeshMinCellDevicePixels"/> apart on screen.
    ///
    /// <para><b>Every drawn segment is a REAL CELL EDGE, never a line spanning the mesh's extent</b>
    /// (owner report, 2026-08-09: <i>"the mesh for the MKLOPF looks wrong when zoomed out — appears
    /// as a rect — but appears correct when I zoom in a little"</i>). This used to emit each kept
    /// vertical across the whole y-extent and each kept horizontal across the whole x-extent. For a
    /// straight MLIN that is right by accident: its metal FILLS its own bounding box, so a full-span
    /// line lies on real cell edges the whole way. A TAPER's cells occupy a wedge inside a far larger
    /// box, so full-span lines painted the box — which is exactly the bounding rectangle this
    /// decimation was introduced to stop drawing, arriving back through a different door. Zooming in
    /// past the pixel floor leaves this branch entirely, which is why it "fixed itself".</para>
    ///
    /// <para>Emitting the cells' own edges also means a mesh with a HOLE in it reads as one, rather
    /// than having the gap bridged by a line no cell shares.</para>
    ///
    /// <para><b>This branch draws the GRID rectangle even for a conformal boundary cell</b>, and that
    /// is deliberate: it only fires when a cell is smaller than a few device pixels, where the cut is
    /// sub-pixel and the thing being conveyed is the grid's density rather than any one cell's shape.
    /// Zooming in leaves this branch and every cut cell is then drawn as the polygon it is.</para>
    /// </summary>
    private static void DrawDecimatedGrid(
        SKCanvas canvas, IReadOnlyList<PlanarCell> cells,
        PathSpace ps, double toDbu, double scaleUm, SKPaint paint)
    {
        var xs = new SortedSet<double>();
        var ys = new SortedSet<double>();
        foreach (var c in cells)
        {
            if (c.IsBand) continue;   // PCM-6 — a band element has no grid lines; zoomed out, the grid's are what is drawn
            xs.Add(c.XMin); xs.Add(c.XMax);
            ys.Add(c.YMin); ys.Add(c.YMax);
        }
        if (xs.Count < 2 || ys.Count < 2) return;

        // Device pixels per metre — the same conversion the caller used for its own decision.
        double pxPerMetre = scaleUm * 1e6;
        double minStepM = PlanarMeshMinCellDevicePixels / Math.Max(pxPerMetre, 1e-30);

        // Which edge values survive. Exact double equality is sound here and is the same comparison
        // the previous version relied on: these values are the cells' own coordinates, put into the
        // set and taken back out unmodified — never recomputed.
        var keptX = Decimate(xs, minStepM);
        var keptY = Decimate(ys, minStepM);

        using var path = new SKPath();
        foreach (var c in cells)
        {
            if (c.IsBand) continue;
            float cx0 = ps.X(c.XMin * toDbu), cx1 = ps.X(c.XMax * toDbu);
            float cy0 = ps.Y(c.YMin * toDbu), cy1 = ps.Y(c.YMax * toDbu);

            if (keptX.Contains(c.XMin)) { path.MoveTo(cx0, cy0); path.LineTo(cx0, cy1); }
            if (keptX.Contains(c.XMax)) { path.MoveTo(cx1, cy0); path.LineTo(cx1, cy1); }
            if (keptY.Contains(c.YMin)) { path.MoveTo(cx0, cy0); path.LineTo(cx1, cy0); }
            if (keptY.Contains(c.YMax)) { path.MoveTo(cx0, cy1); path.LineTo(cx1, cy1); }
        }

        canvas.DrawPath(path, paint);
    }

    /// <summary>
    /// Every k-th value from <paramref name="sorted"/>, k chosen so consecutive kept values are at
    /// least <paramref name="minStep"/> apart. The FIRST and LAST are always kept, so the mesh's own
    /// outer extent survives however hard the interior is thinned.
    /// </summary>
    private static HashSet<double> Decimate(SortedSet<double> sorted, double minStep)
    {
        var kept = new HashSet<double>();
        double lastKept = double.NegativeInfinity;
        double max = sorted.Max;

        foreach (double v in sorted)
            if (v - lastKept >= minStep || v == max)
            {
                kept.Add(v);
                lastKept = v;
            }

        return kept;
    }
}

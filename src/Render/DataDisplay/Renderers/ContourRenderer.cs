// ================================================================
//  ContourRenderer.cs  —  Skia rendering for loadpull contours
//
//  All output is VECTOR (SKPath fills + gradient SKShaders), so it
//  exports crisply to PDF/SVG via SKDocument.CreatePdf / SKSvgCanvas
//  (canvas.DrawBitmap would embed a raster — deliberately avoided).
//
//  Three draw calls, all from PlotRenderer.Draw inside its viewport clip:
//
//    DrawTopoMapFill   — discrete colour bands as filled SKPaths, one
//                        per level threshold, built by "marching-squares
//                        fill" (per-cell ≥-threshold polygons). Band edges
//                        coincide with the iso-lines by construction;
//                        NaN cells drop out (clips to the Γ-disk).
//    DrawIsoLines      — polylines world→canvas via tf.ToCanvas;
//                        optional per-line level labels.
//    DrawHeatMapFill   — additive radial gradients (one per measured
//                        point) blended with SKBlendMode.Plus; density
//                        reads as heat. Pure vector (PDF radial shadings).
//
//  Draw order managed by PlotRenderer: fills first, lines over.
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using RfCore.Loadpull;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay
{
    internal static class ContourRenderer
    {
        // lw at a nominal 400×400 (zoom=1) canvas: min(400,400)/200 = 2.0.
        // All contour element sizes are expressed as multiples of lw so they
        // scale identically to grid lines when the canvas (already zoom-scaled)
        // grows or shrinks.
        private const float BaseLw = 2.0f;
        // ================================================================
        //  TopoMap fill  (§3 in brief) — VECTOR band paths
        // ================================================================

        /// <summary>
        /// Fill discrete elevation bands as vector SKPaths.  For N level
        /// thresholds there are N+1 bands; we paint back-to-front: the whole
        /// (non-NaN) footprint in band 0's colour, then the region value≥Lk in
        /// band (k+1)'s OPAQUE colour for each ascending level.  Because higher
        /// thresholds nest inside lower ones, paint order yields correct bands
        /// whose edges land exactly on the iso-lines, and every pixel ends up a
        /// single band colour (no translucent stacking).  The whole stack is
        /// composited through one SaveLayer alpha so the Smith grid shows through
        /// uniformly underneath.  NaN cells are skipped, so the fill clips
        /// naturally to the Γ-disk.  All vector → exports to PDF/SVG.
        /// </summary>
        public static void DrawTopoMapFill(
            SKCanvas        canvas,
            SurfaceGrid     grid,
            ContourLevelSet levels,
            TransformSet    tf,
            ContourColorMap colorMap = ContourColorMap.Hot,
            SurfacePlane    plane    = SurfacePlane.Gamma)
        {
            if (levels.Levels.Length == 0) return;
            int res = grid.XSpace.Length;
            if (res < 2 || grid.YSpace.Length != res) return;

            int nBands  = levels.Levels.Length + 1;
            var palette = BuildPalette(nBands, colorMap);

            // §1: on Smith/Polar (Γ-plane) clip to a circle so the fill has a clean
            // circular edge rather than ragged NaN-cell gaps at the boundary: the
            // measured footprint's when the grid carries it (its values run a cell
            // past it, so the colour goes right up to the clip), else the unit disk.
            bool needsClip = plane == SurfacePlane.Gamma;
            if (needsClip)
            {
                canvas.Save();
                var center = tf.ToCanvas(0.0, 0.0, useSecondary: false);
                var edge   = tf.ToCanvas(1.0, 0.0, useSecondary: false);
                float radius = Math.Abs(edge.X - center.X) * (float)Math.Min(grid.ClipRadius ?? 1.02, 1.02);
                using var circlePath = new SKPath();
                circlePath.AddCircle(center.X, center.Y, radius);
                canvas.ClipPath(circlePath, antialias: true);
            }

            // A DOCUMENT (Copy Window, File ▸ Export, circuitrf plot): no layer. Skia's SVG device drops a
            // layer's contents entirely (src/Render/RESOLVED.md, "SaveLayer content does not reach the file"),
            // so each band is drawn ONCE as its own region, lo ≤ v < hi, at the layer's alpha. The regions do
            // not overlap, so what reaches the page is the layer's composite: the grid shows through every band
            // equally and no band shows through another.
            if (PlotDocumentScope.IsActive)
            {
                using var bandPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
                for (int k = 0; k < nBands; k++)
                {
                    double lo = k == 0 ? double.NegativeInfinity : levels.Levels[k - 1];
                    double hi = k == nBands - 1 ? double.PositiveInfinity : levels.Levels[k];
                    using var band = BuildBandRegionPath(grid, lo, hi, tf);
                    // pure black nudged one bit: Skia's SVG device writes a black fill with no paint and drops its
                    // opacity with it, so the darkest band of a map reached the file as an opaque slab
                    var c = palette[k] is { Red: 0, Green: 0, Blue: 0 } ? new SKColor(1, 1, 1) : palette[k];
                    bandPaint.Color = c.WithAlpha(TopoLayerAlpha);
                    canvas.DrawPath(band, bandPaint);
                }
                if (needsClip) canvas.Restore();
                return;
            }

            // Composite all bands opaquely among themselves, then apply one global
            // alpha so the grid underneath shows through without inter-band blending.
            using var layerPaint = new SKPaint { Color = new SKColor(0, 0, 0, TopoLayerAlpha) };
            canvas.SaveLayer(layerPaint);

            // Band 0: the entire non-NaN footprint (region value ≥ −∞).
            using (var basePath = BuildGeqRegionPath(grid, double.NegativeInfinity, tf))
            using (var basePaint = new SKPaint { Color = palette[0], Style = SKPaintStyle.Fill, IsAntialias = true })
                canvas.DrawPath(basePath, basePaint);

            // Bands 1..N: region value ≥ levels[k], painted over, in ascending order.
            for (int k = 0; k < levels.Levels.Length; k++)
            {
                using var path  = BuildGeqRegionPath(grid, levels.Levels[k], tf);
                using var paint = new SKPaint { Color = palette[k + 1], Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawPath(path, paint);
            }

            canvas.Restore();  // pairs with SaveLayer

            if (needsClip)
                canvas.Restore();  // pairs with Save/ClipPath
        }

        /// <summary>Global translucency of the TopoMap fill over the grid (0–255).</summary>
        private const byte TopoLayerAlpha = 210;

        /// <summary>
        /// Build a vector SKPath covering every grid cell sub-region where the
        /// interpolated value is ≥ <paramref name="level"/>.  Per cell: classify
        /// the 4 corners (NaN corner ⇒ skip cell), then emit the polygon of the
        /// "inside" (≥level) sub-region using marching-squares geometry with
        /// linear edge interpolation.  Adjacent cells' polygons abut, so the
        /// union reads as one filled region; SKPath even-odd/winding handles the
        /// overlaps.  Coordinates mapped world→canvas via tf.ToCanvas.
        /// </summary>
        private static SKPath BuildGeqRegionPath(SurfaceGrid grid, double level, TransformSet tf)
        {
            int res  = grid.XSpace.Length;
            var path = new SKPath { FillType = SKPathFillType.Winding };

            // Scratch buffer for the per-cell polygon (max 8 vertices for a square cell).
            Span<SKPoint> poly = stackalloc SKPoint[8];

            for (int yi = 0; yi < res - 1; yi++)
            {
                for (int xi = 0; xi < res - 1; xi++)
                {
                    // Corner values (bl, br, tr, tl) — CCW from bottom-left.
                    double vBL = grid.Values[yi       * res + xi];
                    double vBR = grid.Values[yi       * res + xi + 1];
                    double vTR = grid.Values[(yi + 1) * res + xi + 1];
                    double vTL = grid.Values[(yi + 1) * res + xi];

                    // Any NaN corner ⇒ outside the Γ-disk; skip the whole cell.
                    if (double.IsNaN(vBL) || double.IsNaN(vBR) ||
                        double.IsNaN(vTR) || double.IsNaN(vTL))
                        continue;

                    // Corner world coords.
                    double xL = grid.XSpace[xi],     xR = grid.XSpace[xi + 1];
                    double yB = grid.YSpace[yi],      yT = grid.YSpace[yi + 1];

                    int n = BuildCellGeqPolygon(
                        level, vBL, vBR, vTR, vTL, xL, xR, yB, yT, tf, poly);

                    if (n >= 3)
                    {
                        path.MoveTo(poly[0]);
                        for (int i = 1; i < n; i++) path.LineTo(poly[i]);
                        path.Close();
                    }
                }
            }
            return path;
        }

        /// <summary>
        /// The region lo ≤ v &lt; hi, cell by cell, for a document's layer-free fill (DrawTopoMapFill). Each cell's
        /// polygon walks its boundary as <see cref="BuildCellGeqPolygon"/> does, keeping the corners inside the band
        /// and every crossing of lo or hi in the order the edge meets them, so a band's edges are the ≥ paths' edges
        /// and neighbouring bands meet on them without overlapping.
        /// </summary>
        private static SKPath BuildBandRegionPath(SurfaceGrid grid, double lo, double hi, TransformSet tf)
        {
            int res  = grid.XSpace.Length;
            var path = new SKPath { FillType = SKPathFillType.Winding };
            Span<SKPoint> poly = stackalloc SKPoint[12];
            for (int yi = 0; yi < res - 1; yi++)
                for (int xi = 0; xi < res - 1; xi++)
                {
                    double vBL = grid.Values[yi * res + xi],       vBR = grid.Values[yi * res + xi + 1];
                    double vTR = grid.Values[(yi + 1) * res + xi + 1], vTL = grid.Values[(yi + 1) * res + xi];
                    if (double.IsNaN(vBL) || double.IsNaN(vBR) || double.IsNaN(vTR) || double.IsNaN(vTL)) continue;
                    double xL = grid.XSpace[xi], xR = grid.XSpace[xi + 1], yB = grid.YSpace[yi], yT = grid.YSpace[yi + 1];
                    int n = 0;
                    AddBandEdge(lo, hi, vBL, vBR, xL, yB, xR, yB, tf, poly, ref n); // bottom
                    AddBandEdge(lo, hi, vBR, vTR, xR, yB, xR, yT, tf, poly, ref n); // right
                    AddBandEdge(lo, hi, vTR, vTL, xR, yT, xL, yT, tf, poly, ref n); // top
                    AddBandEdge(lo, hi, vTL, vBL, xL, yT, xL, yB, tf, poly, ref n); // left
                    if (n < 3) continue;
                    path.MoveTo(poly[0]);
                    for (int i = 1; i < n; i++) path.LineTo(poly[i]);
                    path.Close();
                }
            return path;
        }

        /// <summary>One cell edge of a band: its start corner if inside the band, then each crossing of lo or hi the
        /// edge makes, nearer first. The crossings use <see cref="AddEdge"/>'s test and interpolation.</summary>
        private static void AddBandEdge(
            double lo, double hi, double vStart, double vEnd,
            double xStart, double yStart, double xEnd, double yEnd,
            TransformSet tf, Span<SKPoint> outPoly, ref int n)
        {
            if (vStart >= lo && vStart < hi) outPoly[n++] = tf.ToCanvas(xStart, yStart, useSecondary: false);
            double tLo = Crossing(lo), tHi = Crossing(hi);
            if (tLo > tHi) (tLo, tHi) = (tHi, tLo);
            if (tLo <= 1) outPoly[n++] = tf.ToCanvas(xStart + tLo * (xEnd - xStart), yStart + tLo * (yEnd - yStart), useSecondary: false);
            if (tHi <= 1) outPoly[n++] = tf.ToCanvas(xStart + tHi * (xEnd - xStart), yStart + tHi * (yEnd - yStart), useSecondary: false);

            // +∞ for no crossing, so it sorts after a real one and fails the ≤ 1 test
            double Crossing(double level)
            {
                if (double.IsInfinity(level) || (vStart >= level) == (vEnd >= level)) return double.PositiveInfinity;
                return Math.Clamp((level - vStart) / (vEnd - vStart), 0.0, 1.0);
            }
        }

        /// <summary>
        /// Compute the polygon of the ≥level sub-region of one grid cell and write
        /// its canvas-space vertices into <paramref name="outPoly"/>; returns the
        /// vertex count (0 if the cell is entirely below level).  Walks the cell
        /// boundary CCW (BL→BR→TR→TL), keeping every corner that is ≥level and
        /// inserting the linearly-interpolated crossing point on each edge where
        /// the inside/outside state changes.  This is the filled-region companion
        /// to marching-squares line extraction; shared edges between neighbouring
        /// cells use identical crossing points, so bands tile seamlessly and their
        /// outer edges coincide with the iso-lines.
        /// </summary>
        private static int BuildCellGeqPolygon(
            double level,
            double vBL, double vBR, double vTR, double vTL,
            double xL, double xR, double yB, double yT,
            TransformSet tf, Span<SKPoint> outPoly)
        {
            // Fast paths: all-in / all-out.
            bool inBL = vBL >= level, inBR = vBR >= level,
                 inTR = vTR >= level, inTL = vTL >= level;

            if (!inBL && !inBR && !inTR && !inTL) return 0;

            int n = 0;
            // Corner coords in world space.
            // Edge order CCW: BL→BR (bottom), BR→TR (right), TR→TL (top), TL→BL (left).
            // For each edge: if the start corner is inside, emit it; then if the
            // edge crosses the level, emit the crossing point.
            AddEdge(level, inBL, vBL, vBR, xL, yB, xR, yB, tf, outPoly, ref n); // bottom
            AddEdge(level, inBR, vBR, vTR, xR, yB, xR, yT, tf, outPoly, ref n); // right
            AddEdge(level, inTR, vTR, vTL, xR, yT, xL, yT, tf, outPoly, ref n); // top
            AddEdge(level, inTL, vTL, vBL, xL, yT, xL, yB, tf, outPoly, ref n); // left
            return n;
        }

        /// <summary>
        /// Append, for one cell edge (start→end), the start corner (if inside) and
        /// the level crossing point (if the edge changes inside/outside state).
        /// Linear interpolation t = (level − vStart)/(vEnd − vStart).
        /// </summary>
        private static void AddEdge(
            double level, bool startInside,
            double vStart, double vEnd,
            double xStart, double yStart, double xEnd, double yEnd,
            TransformSet tf, Span<SKPoint> outPoly, ref int n)
        {
            if (startInside)
                outPoly[n++] = tf.ToCanvas(xStart, yStart, useSecondary: false);

            bool endInside = vEnd >= level;
            if (startInside != endInside)
            {
                double denom = vEnd - vStart;
                double t     = denom != 0 ? (level - vStart) / denom : 0.0;
                if (t < 0) t = 0; else if (t > 1) t = 1;
                double cx = xStart + t * (xEnd - xStart);
                double cy = yStart + t * (yEnd - yStart);
                outPoly[n++] = tf.ToCanvas(cx, cy, useSecondary: false);
            }
        }

        // ================================================================
        //  Iso-lines + labels  (§2 in brief)
        // ================================================================

        /// <summary>
        /// Stroke each polyline world-to-canvas. Must be called inside PlotRenderer's viewport clip.
        /// The labels are <see cref="DrawIsoLineLabels"/>, drawn once every line is down so no line crosses a label.
        /// </summary>
        public static void DrawIsoLines(
            SKCanvas                   canvas,
            (double W, double H)       canvasSize,
            IReadOnlyList<IsoPolyline> polylines,
            TransformSet               tf,
            SKColor                    lineColor,
            bool                       lineColorOverridden,
            float                      strokeWidth,
            ContourColorMap            colorMap        = ContourColorMap.Hot,
            bool                       fadeLineOpacity = false)
        {
            if (polylines == null || polylines.Count == 0) return;

            // Scale the stroke by canvas-proportional lw so it tracks zoom
            // identically to the Smith/Rect grid lines.
            using var linePaint = new SKPaint
            {
                StrokeWidth = strokeWidth * AxesRenderer.LineWidth(canvasSize) / BaseLw,
                IsAntialias = true,
                Style       = SKPaintStyle.Stroke,
                StrokeCap   = SKStrokeCap.Round,
                StrokeJoin  = SKStrokeJoin.Round,
            };

            // §5 — one line color for all iso-lines (per-level variation removed).
            SKColor baseLineColor = ResolveBaseLineColor(lineColor, lineColorOverridden, colorMap);
            var     fade          = LevelFade(polylines, fadeLineOpacity);

            foreach (var pl in polylines)
            {
                var pts = pl.Points;
                if (pts.Count < 2) continue;

                linePaint.Color = baseLineColor.WithAlpha((byte)Math.Round(baseLineColor.Alpha * fade(pl.Level)));

                using var path = new SKPath();
                path.MoveTo(tf.ToCanvas(pts[0].X, pts[0].Y, useSecondary: false));
                for (int i = 1; i < pts.Count; i++)
                    path.LineTo(tf.ToCanvas(pts[i].X, pts[i].Y, useSecondary: false));
                if (pl.Closed) path.Close();
                canvas.DrawPath(path, linePaint);
            }
        }

        /// <summary>Label every polyline. Must be called inside PlotRenderer's viewport clip, after the iso-lines of
        /// every contour on the plot.</summary>
        /// <param name="optima">The centres of the MXP/MXE discs drawn over the labels (<see cref="OptimaCentres"/>): a label
        /// one would touch slides along its own line to the nearest place clear of them, and of the other labels.</param>
        public static void DrawIsoLineLabels(
            SKCanvas                   canvas,
            (double W, double H)       canvasSize,
            IReadOnlyList<IsoPolyline> polylines,
            TransformSet               tf,
            SKColor                    labelBg,
            SKColor                    labelFg,
            double                     labelSpacing,
            float                      levelFontSize   = 9f,
            bool                       fadeLineOpacity = false,
            IReadOnlyList<SKPoint>?    optima          = null)
        {
            if (polylines == null || polylines.Count == 0) return;

            float lw = AxesRenderer.LineWidth(canvasSize);
            using var labelFont  = new SKFont(SkiaFonts.PlexRegular, levelFontSize * lw / BaseLw);
            using var labelPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
            using var bgPaint    = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
            using var bgStroke   = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 0.75f };

            // Label-box padding (canvas px), scaled by lw so it tracks zoom like the font — independent
            // of levelFontSize itself, which is why this is passed to the shared DrawIsoLineLabel
            // helper (R8A §4.1) as explicit padX/padY rather than derived from the font's point size
            // there (a user-adjustable LevelFontSize away from the 9f default would otherwise silently
            // change the padding too, which is not this extraction's job).
            float labelPadX = 4f * lw / BaseLw;
            float labelPadY = 3f * lw / BaseLw;

            // §3 — label positions are world-unit based so they don't shift on zoom.
            // spacingW is in world coordinates; a canvas-px guard keeps labels off tiny paths.
            const float  minLabelLenPx = 30f;
            double spacingW = Math.Max(labelSpacing, 1e-6);
            var    fade     = LevelFade(polylines, fadeLineOpacity);

            int ringIndex = 0;  // stagger counter across all labelled polylines

            var   labels = new List<(IsoPolyline Line, string Text, SKPoint At, SKSize Half, bool Blocked)>();
            float clear  = OptimumMarkerRadius(canvasSize) + 1.5f * OptimumMarkerRingWidth(canvasSize);

            foreach (var pl in polylines)
            {
                var pts = pl.Points;
                if (pts.Count < 2) continue;

                // Canvas-px guard: skip paths too short to read (zoom-invariant intent). This
                // guard is Data-Display-specific (it needs `tf` to measure in canvas px) and stays
                // here rather than moving into the shared helper below.
                if (PathCanvasLength(pts, tf) < minLabelLenPx) { ringIndex++; continue; }

                string text = FormatLevel(pl.Level);
                var    half = LabelHalfSize(labelFont, text, labelPadX, labelPadY);
                foreach (var (wx, wy) in ComputeLabelAnchors(pts, spacingW, ringIndex))
                {
                    var at = tf.ToCanvas(wx, wy, useSecondary: false);
                    labels.Add((pl, text, at, half, optima is not null && Touches(LabelBox(at, half), optima, clear)));
                }
                ringIndex++;
            }

            // The labels that stay are known before any label moves, so one that moves never lands on one that stays.
            var taken = labels.Where(l => !l.Blocked).Select(l => LabelBox(l.At, l.Half)).ToList();
            var view  = PlotRenderer.ViewportClipRect(tf.Viewport, canvasSize);
            foreach (var l in labels)
            {
                var at = l.At;
                if (l.Blocked)
                {
                    at = ClearPlaceOnLine(l.Line, tf, l.At, l.Half, optima!, clear, taken, view, step: lw);
                    taken.Add(LabelBox(at, l.Half));
                }

                float fadeF = fade(l.Line.Level);
                labelPaint.Color = labelFg.WithAlpha((byte)Math.Round(labelFg.Alpha * fadeF));
                // Translucent black is the default box, and Skia's SVG writer drops its paint (SvgSafeFill).
                bgPaint.Color    = SvgSafeFill.Of(labelBg.WithAlpha((byte)Math.Round(labelBg.Alpha * fadeF)));
                bgStroke.Color   = new SKColor(0, 0, 0, (byte)Math.Round(120 * fadeF));
                DrawLabelBox(canvas, at, l.Text, l.Half, labelFont, labelPaint, bgPaint, bgStroke);
            }
        }

        private static SKRect LabelBox(SKPoint at, SKSize half)
            => new(at.X - half.Width, at.Y - half.Height, at.X + half.Width, at.Y + half.Height);

        /// <summary>Whether a disc of <paramref name="radius"/> about any of <paramref name="centres"/> reaches into <paramref name="box"/>.</summary>
        private static bool Touches(SKRect box, IReadOnlyList<SKPoint> centres, float radius)
        {
            foreach (var p in centres)
            {
                float dx = p.X - Math.Clamp(p.X, box.Left, box.Right), dy = p.Y - Math.Clamp(p.Y, box.Top, box.Bottom);
                if (dx * dx + dy * dy < radius * radius) return true;
            }
            return false;
        }

        /// <summary>
        /// The place on <paramref name="line"/> nearest to <paramref name="from"/>, measured along it, where a label is in
        /// view and clear of the optima and of <paramref name="taken"/>; failing that, clear of the optima alone; failing
        /// that, <paramref name="from"/>.
        /// </summary>
        internal static SKPoint ClearPlaceOnLine(
            IsoPolyline line, TransformSet tf, SKPoint from, SKSize half, IReadOnlyList<SKPoint> optima, float clear,
            IReadOnlyList<SKRect> taken, SKRect view, float step)
        {
            var pts = line.Points.Select(p => tf.ToCanvas(p.X, p.Y, useSecondary: false)).ToList();
            if (line.Closed) pts.Add(pts[0]);

            // Arc length at each vertex, and where the label is along it.
            var   arc  = new float[pts.Count];
            float home = 0f, best = float.MaxValue;
            for (int i = 1; i < pts.Count; i++)
            {
                var   d   = pts[i] - pts[i - 1];
                float len = d.Length;
                arc[i] = arc[i - 1] + len;
                if (len <= 0f) continue;
                var   v    = from - pts[i - 1];
                float t    = Math.Clamp((v.X * d.X + v.Y * d.Y) / (len * len), 0f, 1f);
                float dist = SKPoint.Distance(from, new SKPoint(pts[i - 1].X + t * d.X, pts[i - 1].Y + t * d.Y));
                if (dist < best) { best = dist; home = arc[i - 1] + t * len; }
            }

            float total = arc[^1];
            step = Math.Max(step, 0.25f);
            SKPoint? overLabel = null;
            for (float d = step; d <= total; d += step)
                foreach (float at in (ReadOnlySpan<float>)[home + d, home - d])
                {
                    float s = at;
                    if (line.Closed) s = (s % total + total) % total;
                    else if (s < 0f || s > total) continue;

                    int i = Array.BinarySearch(arc, s);
                    if (i < 0) i = ~i;
                    i = Math.Clamp(i, 1, pts.Count - 1);
                    float len = arc[i] - arc[i - 1], t = len > 0f ? (s - arc[i - 1]) / len : 0f;
                    var   p   = new SKPoint(pts[i - 1].X + t * (pts[i].X - pts[i - 1].X), pts[i - 1].Y + t * (pts[i].Y - pts[i - 1].Y));

                    var box = LabelBox(p, half);
                    if (!view.Contains(box) || Touches(box, optima, clear)) continue;
                    if (!taken.Any(box.IntersectsWith)) return p;
                    overLabel ??= p;
                }
            return overLabel ?? from;
        }

        /// <summary>The opacity of a level's line and label: 1 at the peak level down to 0 at the lowest, or 1 throughout
        /// when not fading.</summary>
        private static Func<double, float> LevelFade(IReadOnlyList<IsoPolyline> polylines, bool fade)
        {
            if (!fade) return static _ => 1.0f;
            double min = double.MaxValue, max = double.MinValue;
            foreach (var pl in polylines)
            {
                if (pl.Level < min) min = pl.Level;
                if (pl.Level > max) max = pl.Level;
            }
            double range = Math.Max(max - min, 1e-9);
            return level => (float)Math.Max(0.0, 1.0 - (max - level) / range);
        }

        private static byte LerpByte(byte a, byte b, double t)
            => (byte)Math.Round(a + (b - a) * t);

        /// <summary>Bone's chosen iso-line color, which its MXP disc shares.</summary>
        private static readonly SKColor BoneLine = new(40, 95, 135);

        /// <summary>Bone's chosen MXE disc color.</summary>
        private static readonly SKColor BoneMxe = new(120, 135, 157);

        /// <summary>
        /// The single iso-line color actually drawn: the user's <paramref name="lineColor"/> when
        /// <paramref name="lineColorOverridden"/>, otherwise a high-contrast color auto-derived from the
        /// colormap midpoint (luminance-inverted then capped at 0.45 so it stays readable) — except Bone, whose
        /// line is a fixed <see cref="BoneLine"/>. Shared with the
        /// trace card's color-swatch so the indicator matches the rendered lines.
        /// </summary>
        internal static SKColor ResolveBaseLineColor(SKColor lineColor, bool lineColorOverridden,
            ContourColorMap colorMap)
        {
            if (lineColorOverridden) return lineColor;

            // Bone's derived line came out a neutral grey; a chosen blue is used instead.
            if (colorMap == ContourColorMap.Bone) return BoneLine.WithAlpha(lineColor.Alpha);

            var mapColor = ContourColormaps.Sample(colorMap, 0.5);
            float lum = (0.299f * mapColor.Red + 0.587f * mapColor.Green + 0.114f * mapColor.Blue) / 255f;
            byte hi = lum > 0.5f ? (byte)0 : (byte)255;
            byte r = LerpByte(mapColor.Red,   hi, 0.5);
            byte g = LerpByte(mapColor.Green, hi, 0.5);
            byte b = LerpByte(mapColor.Blue,  hi, 0.5);
            // §3: luminance ceiling — if the candidate is too light (Gray/Bone/Winter/GistHeat/Copper
            // midpoints land near 0.5 and can lerp toward white), scale down until luminance ≤ 0.45.
            float lineL = (0.299f * r + 0.587f * g + 0.114f * b) / 255f;
            const float LumCeiling = 0.45f;
            if (lineL > LumCeiling)
            {
                float scale = LumCeiling / lineL;
                r = (byte)Math.Round(r * scale);
                g = (byte)Math.Round(g * scale);
                b = (byte)Math.Round(b * scale);
            }
            return new SKColor(r, g, b, lineColor.Alpha);
        }

        // ================================================================
        //  HeatMap fill  (§4 in brief — experimental) — VECTOR
        // ================================================================

        /// <summary>
        /// Density heat map of the measured scatter points, rendered as VECTOR:
        /// each point is a radial gradient (hot, semi-opaque core → transparent
        /// edge) drawn with SKBlendMode.Plus so overlapping points accumulate
        /// toward the hot end.  No bitmap — exports to PDF/SVG as radial shadings.
        /// Experimental; behind the fill-type selector.
        /// </summary>
        public static void DrawHeatMapFill(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            ScatterReduction     scatter,
            TransformSet         tf,
            ContourColorMap      colorMap    = ContourColorMap.Hot,
            float                pointRadius = 28f)
        {
            if (scatter.Coords.Length == 0) return;

            // Per-point bloom: additive radial gradients in the chosen colormap hue.
            using var paint = new SKPaint
            {
                IsAntialias = true,
                Style       = SKPaintStyle.Fill,
                BlendMode   = SKBlendMode.Plus,
            };

            var coreRgb = ContourColormaps.Sample(colorMap, 1.0);
            var midRgb  = ContourColormaps.Sample(colorMap, 0.6);
            var colors = new SKColor[]
            {
                new SKColor(coreRgb.Red, coreRgb.Green, coreRgb.Blue, 120),
                new SKColor(midRgb.Red,  midRgb.Green,  midRgb.Blue,  70),
                new SKColor(0, 0, 0, 0),
            };
            var stops = new float[] { 0f, 0.5f, 1f };

            foreach (var coord in scatter.Coords)
            {
                var pt = tf.ToCanvas(coord.Real, coord.Imaginary, useSecondary: false);
                using var shader = SKShader.CreateRadialGradient(
                    pt, pointRadius, colors, stops, SKShaderTileMode.Clamp);
                paint.Shader = shader;
                canvas.DrawCircle(pt, pointRadius, paint);
            }
            paint.Shader = null;
        }

        // ================================================================
        //  Grid-point dots and optima markers
        // ================================================================

        /// <summary>Draw a small dot at each original measured loadpull point.</summary>
        public static void DrawGridPoints(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            ScatterReduction     scatter,
            TransformSet         tf,
            SKColor              color,
            float                pointRadius = 2.5f)
        {
            if (scatter.Coords.Length == 0) return;
            float lw              = AxesRenderer.LineWidth(canvasSize);
            float effectiveRadius = pointRadius * lw / BaseLw;
            using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };
            foreach (var coord in scatter.Coords)
            {
                var pt = tf.ToCanvas(coord.Real, coord.Imaginary, useSecondary: false);
                canvas.DrawCircle(pt, effectiveRadius, paint);
            }
        }

        /// <summary>Where <see cref="DrawOptimaMarkers"/> draws this contour's discs, in canvas pixels.</summary>
        internal static IEnumerable<SKPoint> OptimaCentres(ContourData cd, TransformSet tf)
        {
            if (cd.DisplayMxp && cd.MxpCoord is { } mxp) yield return tf.ToCanvas(mxp.Real, mxp.Imaginary, useSecondary: false);
            if (cd.DisplayMxe && cd.MxeCoord is { } mxe) yield return tf.ToCanvas(mxe.Real, mxe.Imaginary, useSecondary: false);
        }

        /// <summary>Draw MXP / MXE circle markers if enabled and coords are available.</summary>
        public static void DrawOptimaMarkers(
            SKCanvas canvas, ContourData cd, TransformSet tf, (double W, double H) canvasSize)
        {
            if (cd.DisplayMxp && cd.MxpCoord is { } mxp)
                DrawOptimumMarker(canvas, mxp, 'P', MxpAccent(cd.ColorMap), tf, canvasSize);
            if (cd.DisplayMxe && cd.MxeCoord is { } mxe)
                DrawOptimumMarker(canvas, mxe, 'E', MxeAccent(cd.ColorMap), tf, canvasSize);
        }

        /// <summary>
        /// The disc radius of an MXP/MXE glyph, in canvas pixels.
        ///
        /// <para><b>Shared with the contour MARKER glyph</b> (owner, 2026-08-18: <i>"reduce the marker
        /// render glyph size (and text) to match the same as the MXP and MXE glyphs and font size at
        /// any zoom level"</i>). The two used to be computed from different formulas that happened to
        /// land within 14 % of each other at one canvas size — and the marker's carried a
        /// <c>max(6f, …)</c> floor, so below roughly a 300 px plot it stopped shrinking while MXP/MXE
        /// kept going. That floor is precisely what made the RELATIVE size move with the zoom: at a
        /// 600 px plot the marker was 1.14 × the MXP disc, at 200 px it was 1.71 ×.</para>
        ///
        /// <para>Proportional to <see cref="AxesRenderer.LineWidth"/> and to nothing else — the canvas
        /// size already encodes the zoom, so never multiply by a zoom level here.</para>
        /// </summary>
        public static float OptimumMarkerRadius((double W, double H) canvasSize)
            => 3.5f * AxesRenderer.LineWidth(canvasSize);

        /// <summary>The letter size inside an MXP/MXE glyph. Shared with the contour marker's name.</summary>
        public static float OptimumMarkerFontSize((double W, double H) canvasSize)
            => 4.5f * AxesRenderer.LineWidth(canvasSize);

        /// <summary>The ring stroke around an MXP/MXE glyph. Shared with the contour marker's ring.</summary>
        public static float OptimumMarkerRingWidth((double W, double H) canvasSize)
            => 0.75f * AxesRenderer.LineWidth(canvasSize);

        private static void DrawOptimumMarker(
            SKCanvas canvas, Complex coord, char letter, SKColor accent, TransformSet tf,
            (double W, double H) canvasSize)
        {
            var pt = tf.ToCanvas(coord.Real, coord.Imaginary, useSecondary: false);
            // lw-proportional sizes: at BaseLw=2 (nominal 400px canvas) these match
            // the original constants 7/1.5/9, and scale with zoom like grid lines.
            float r  = OptimumMarkerRadius(canvasSize);
            float sw = OptimumMarkerRingWidth(canvasSize);
            float fs = OptimumMarkerFontSize(canvasSize);

            // Filled circle
            using var fill = new SKPaint { Color = accent, IsAntialias = true, Style = SKPaintStyle.Fill };
            canvas.DrawCircle(pt, r, fill);

            // Black ring
            using var ring = new SKPaint
                { Color = SKColors.Black, StrokeWidth = sw, IsAntialias = true, Style = SKPaintStyle.Stroke };
            canvas.DrawCircle(pt, r, ring);

            // Centered letter, black on every disc
            using var font    = new SKFont(SkiaFonts.PlexBold, fs);
            var       metrics = font.Metrics;
            float     baselineY = pt.Y - (metrics.Ascent + metrics.Descent) / 2f;

            using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            canvas.DrawText(letter.ToString(), pt.X, baselineY, SKTextAlign.Center, font, textPaint);
        }

        private static SKColor MxpAccent(ContourColorMap colorMap)
            => colorMap == ContourColorMap.Bone ? BoneLine : EnsureBright(ContourColormaps.Sample(colorMap, 0.15));

        private static SKColor MxeAccent(ContourColorMap colorMap)
            => colorMap == ContourColorMap.Bone ? BoneMxe : EnsureBright(ContourColormaps.Sample(colorMap, 0.85));

        private static SKColor EnsureBright(SKColor c)
        {
            // Mix 60% toward white so the accent is always legible on the fill.
            byte r = (byte)(c.Red   + (255 - c.Red)   * 0.6f);
            byte g = (byte)(c.Green + (255 - c.Green) * 0.6f);
            byte b = (byte)(c.Blue  + (255 - c.Blue)  * 0.6f);
            return new SKColor(r, g, b, 255);
        }

        // ================================================================
        //  Helpers
        // ================================================================

        // Build a palette of nBands OPAQUE colours from the selected colormap.
        // Opaque because DrawTopoMapFill composites bands through one SaveLayer
        // alpha (TopoLayerAlpha); per-band translucency would double-dip.
        private static SKColor[] BuildPalette(int nBands, ContourColorMap colorMap)
        {
            var c = new SKColor[nBands];
            for (int i = 0; i < nBands; i++)
            {
                double t = nBands > 1 ? (double)i / (nBands - 1) : 0.0;
                c[i] = ContourColormaps.Sample(colorMap, t);
            }
            return c;
        }

        private static float PathCanvasLength(IReadOnlyList<(double X, double Y)> pts, TransformSet tf)
        {
            float len  = 0f;
            var   prev = tf.ToCanvas(pts[0].X, pts[0].Y, useSecondary: false);
            for (int i = 1; i < pts.Count; i++)
            {
                var cur = tf.ToCanvas(pts[i].X, pts[i].Y, useSecondary: false);
                float dx = cur.X - prev.X, dy = cur.Y - prev.Y;
                len += MathF.Sqrt(dx * dx + dy * dy);
                prev = cur;
            }
            return len;
        }

        private static string FormatLevel(double level)
        {
            double abs = Math.Abs(level);
            if (abs >= 100 || abs == 0) return level.ToString("F0");
            if (abs >= 10)              return level.ToString("F1");
            return                             level.ToString("F2");
        }

        // ================================================================
        //  R8A §4 — one polyline's iso-line label(s), shared by Data Display's own DrawIsoLines
        //  (a pure extraction there) and harmonicaRF's HarmonicaPanelRenderer.DrawContours (which had
        //  no label-drawing code of its own at all — R8A §4.1).
        // ================================================================

        /// <summary>
        /// Draws every label this polyline gets: world-unit arc walk, per-ring stagger, padded centred
        /// background box, baseline offset from the font metrics. <paramref name="project"/> is the
        /// caller's own world→canvas map — Data Display passes <c>tf.ToCanvas(..., useSecondary: false)</c>,
        /// harmonicaRF passes <c>tf.PrimaryToCanvas</c>; both are the same map on a Smith plot but the two
        /// callers use different transform TYPES for it, so a delegate is the shared surface rather than
        /// picking one type and making the other caller wrong. <paramref name="padX"/>/<paramref name="padY"/>
        /// are canvas-px, explicit rather than derived from <paramref name="font"/>'s point size — Data
        /// Display's own padding tracks zoom (`lw`) independently of its user-adjustable label font size,
        /// and deriving it from the font here would silently couple the two.
        /// </summary>
        internal static void DrawIsoLineLabel(
            SKCanvas canvas,
            IReadOnlyList<(double X, double Y)> pts,
            Func<double, double, SKPoint> project,
            double level, double spacingWorld, int ringIndex,
            SKFont font, SKPaint labelPaint, SKPaint bgPaint, SKPaint bgStroke,
            float padX, float padY)
            => DrawIsoLineLabel(canvas, pts, project, FormatLevel(level), spacingWorld, ringIndex,
                                font, labelPaint, bgPaint, bgStroke, padX, padY);

        /// <summary>
        /// The same label, with the caller's own TEXT instead of a formatted level.
        /// </summary>
        /// <remarks>
        /// <b>The box is the point of this overload, not the string.</b> The Smith Chart tool labels
        /// each per-frequency load point, and what it needs is the padded, world-unit-placed,
        /// staggered box the loadpull iso-lines already draw — but its label is a FREQUENCY, which
        /// <see cref="FormatLevel"/> has no way to spell. Drawing a second box beside this one is
        /// how the two surfaces drift apart in appearance, which is exactly what the reuse exists to
        /// prevent, so the level overload above now delegates here and there is still one box.
        /// </remarks>
        internal static void DrawIsoLineLabel(
            SKCanvas canvas,
            IReadOnlyList<(double X, double Y)> pts,
            Func<double, double, SKPoint> project,
            string labelText, double spacingWorld, int ringIndex,
            SKFont font, SKPaint labelPaint, SKPaint bgPaint, SKPaint bgStroke,
            float padX, float padY)
        {
            var anchors = ComputeLabelAnchors(pts, spacingWorld, ringIndex);
            if (anchors.Count == 0) return;

            var half = LabelHalfSize(font, labelText, padX, padY);
            foreach (var (wx, wy) in anchors)
                DrawLabelBox(canvas, project(wx, wy), labelText, half, font, labelPaint, bgPaint, bgStroke);
        }

        private static SKSize LabelHalfSize(SKFont font, string text, float padX, float padY)
        {
            var metrics = font.Metrics;   // ascent is negative
            return new SKSize(font.MeasureText(text) / 2f + padX, (metrics.Descent - metrics.Ascent) / 2f + padY);
        }

        /// <summary>One label. The box is centred on <paramref name="pm"/> in both axes and the text in the box: the
        /// baseline offset places the glyph block's midpoint at <c>pm.Y</c>.</summary>
        private static void DrawLabelBox(SKCanvas canvas, SKPoint pm, string text, SKSize half,
                                         SKFont font, SKPaint labelPaint, SKPaint bgPaint, SKPaint bgStroke)
        {
            var bg = LabelBox(pm, half);
            canvas.DrawRect(bg, bgPaint);
            canvas.DrawRect(bg, bgStroke);

            float baselineY = pm.Y - (font.Metrics.Ascent + font.Metrics.Descent) / 2f;
            canvas.DrawText(text, pm.X, baselineY, SKTextAlign.Center, font, labelPaint);
        }

        /// <summary>
        /// The pure arithmetic half of <see cref="DrawIsoLineLabel"/>: walks <paramref name="pts"/> in
        /// world-unit arc length and returns the world-coordinate anchor for every label this polyline
        /// gets, staggered per <paramref name="ringIndex"/> exactly as the original inline walk did.
        /// Kept separate from the Skia draw so it is testable without a canvas
        /// (<c>ContourIsoLabelPlacementTests</c>).
        ///
        /// <para><b>R8A §4.2(b)</b> — a <paramref name="spacingWorld"/> wider than the polyline's own
        /// total arc length returns exactly ONE anchor (at <c>startFrac × totalArc</c>) rather than
        /// none: a spacing larger than the path can never silently produce zero labels. A user who sets
        /// a large spacing is asking for FEWER labels, never NONE — and "none" is indistinguishable from
        /// "labels are broken", which is exactly the report that motivated this (§4.2: the Γ-plane
        /// default of 30.0 world units on a ≤2π unit-disc polyline meant the walk never reached its
        /// first target and drew nothing, for every contour on every Smith plot).</para>
        /// </summary>
        internal static IReadOnlyList<(double X, double Y)> ComputeLabelAnchors(
            IReadOnlyList<(double X, double Y)> pts, double spacingWorld, int ringIndex)
        {
            if (pts.Count < 2) return Array.Empty<(double, double)>();

            double spacingW = Math.Max(spacingWorld, 1e-6);

            double totalArcW = 0.0;
            for (int i = 1; i < pts.Count; i++)
            {
                double dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y;
                totalArcW += Math.Sqrt(dx * dx + dy * dy);
            }
            if (totalArcW <= 0.0) return Array.Empty<(double, double)>();

            double startFrac = 0.5 + 0.18 * ((ringIndex % 3) - 1);
            startFrac = Math.Max(0.15, Math.Min(0.85, startFrac));

            (double X, double Y) PointAtArc(double targetW)
            {
                double arcSoFar = 0.0;
                for (int i = 1; i < pts.Count; i++)
                {
                    double dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y;
                    double segLen = Math.Sqrt(dx * dx + dy * dy);
                    double segEnd = arcSoFar + segLen;
                    if (targetW <= segEnd || i == pts.Count - 1)
                    {
                        double t = segLen > 0.0 ? Math.Clamp((targetW - arcSoFar) / segLen, 0.0, 1.0) : 0.0;
                        return (pts[i - 1].X + t * dx, pts[i - 1].Y + t * dy);
                    }
                    arcSoFar = segEnd;
                }
                return pts[^1];
            }

            if (spacingW > totalArcW) return [PointAtArc(startFrac * totalArcW)];

            var result = new List<(double X, double Y)>();
            for (double targetArcW = startFrac * spacingW; targetArcW <= totalArcW; targetArcW += spacingW)
                result.Add(PointAtArc(targetArcW));
            return result;
        }
    }
}

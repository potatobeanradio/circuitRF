// ================================================================
//  AxesRenderer.cs  —  Skia drawing for rectangular, polar, and Smith grids
//
//  Ported from splotRF/src/Renderers/AxesRenderer.cs — namespace
//  renamed to CircuitRF.Ui.DataDisplay; font seam retargeted from
//  SkiaFonts.Regular/Bold (DejaVu) to SkiaFonts.PlexRegular/PlexBold
//  (IBM Plex).
// ================================================================

using CircuitRF.Design.Smith;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using SkiaSharp;
using RfCore;

namespace CircuitRF.Render.DataDisplay
{
    public static class AxesRenderer
    {
        // ---- Tunable constants ------------------------------------------

        public const float DescriptionStripPad = 3f;

        // ================================================================
        //  Rectangular grid
        // ================================================================

        public static void DrawRectGrid(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Plot                 plot,
            TransformSet         tf,
            PlotDetail           detail,
            RenderTheme          theme,
            IReadOnlyList<string>? xCategories = null,
            double                 xCategoryFirst = 1)
        {
            var axes = plot.Axes;
            float lw = LineWidth(canvasSize);
            var (minorTicks, majorTicks, labels) = detail.Properties();

            var (textFont, textPaint) = MakeTextObjects(axes.FontSizeTicks, lw, theme);
            using var _tf = textFont;
            using var _tp = textPaint;

            DrawBorder(canvas, plot, tf, lw, theme);

            if (!majorTicks) return;

            SKColor? xInk = OwnInk(plot, AxisId.X, theme), yInk = OwnInk(plot, AxisId.Y, theme), y2Ink = OwnInk(plot, AxisId.Y2, theme);
            var ticks = axes.Ticks(minorTicks);

            using var majorGridPath  = new SKPath();
            using var majorTickPath  = new SKPath();

            // One SI prefix per AXIS, chosen from its own window, never per tick: picking per value
            // puts "900p" and "1n" on adjacent gridlines and reads as a jump in the data.
            //
            // ── AND THAT RULE HOLDS ON A LOG X AXIS TOO (brief LOGX, M2) ──────────────────────────
            //  The alternative was a prefix per DECADE, which a log axis can justify — its ticks ARE
            //  the decades, so the prefix would change exactly where the prefix changes and never
            //  mid-run. It was rejected for two reasons that the per-decade case does not answer:
            //  the tick numbers are read against ONE stated unit in the X label ("freq (GHz)"), and
            //  the Axes Limits flyout's Min and Max are TYPED in that same unit — a per-tick prefix
            //  makes the axis carry several units while the label and the entry boxes carry one. So
            //  a decade-spanning frequency axis reads 0.001 / 0.01 / 0.1 / 1 / 10 under "(GHz)",
            //  which is exact: a decade tick is a power of ten and the plain G-format prints it with
            //  no rounding artefact at all. There is no second spelling of this anywhere.
            int xGroup  = EngineeringFormat.GroupFor(
                EngineeringFormat.AxisMagnitude(axes.Window.Left, axes.Window.Right));
            int yGroup  = EngineeringFormat.GroupFor(
                EngineeringFormat.AxisMagnitude(axes.Window.Top, axes.Window.Bottom));
            int y2Group = EngineeringFormat.GroupFor(
                EngineeringFormat.AxisMagnitude(axes.WindowSecondary.Top, axes.WindowSecondary.Bottom));
            int xDigits  = axes.XScale == AxisScale.Log ? axes.NumDigitsXAxis : EngineeringFormat.DigitsToResolve(
                axes.Window.Left, axes.Window.Right, axes.XTick, xGroup, axes.NumDigitsXAxis);
            int yDigits  = axes.YScale == AxisScale.Log ? axes.NumDigitsLeftY : EngineeringFormat.DigitsToResolve(
                axes.Window.Top, axes.Window.Bottom, axes.YTick, yGroup, axes.NumDigitsLeftY);
            int y2Digits = EngineeringFormat.DigitsToResolve(
                axes.WindowSecondary.Top, axes.WindowSecondary.Bottom, axes.Y2Tick, y2Group, axes.NumDigitsRightY);

            textPaint.Color = xInk ?? theme.TextColor;
            foreach (var tx in ticks.MajorX)
            {
                var top = tf.PrimaryToCanvas(tx, axes.Window.Top);
                var bot = tf.PrimaryToCanvas(tx, axes.Window.Bottom);
                majorGridPath.MoveTo(top); majorGridPath.LineTo(bot);

                var tickBase = tf.PrimaryToCanvas(tx, axes.Window.Top);
                var tickTip  = tf.PrimaryToCanvas(tx, axes.YPlusTickLength(axes.Window.Top, 1.0));
                majorTickPath.MoveTo(tickBase); majorTickPath.LineTo(tickTip);

                if (labels && xCategories is null && !axes.XUnused)
                {
                    // SnapNearZero exists to stop accumulated tick arithmetic printing "-3.5E-17"
                    // where zero belongs, and it is measured against the LINEAR tick step. A log
                    // axis has no zero tick and its values are m·10ⁿ computed from integers, so
                    // there is nothing to snap — and the linear step it would be measured against is
                    // meaningless there: on a window reaching down to 1e-8 the epsilon swallows real
                    // decade ticks and prints them as "0".
                    double v     = axes.XScale == AxisScale.Log
                        ? tx : EngineeringFormat.SnapNearZero(tx, axes.XTick);
                    string label = EngineeringFormat.Tick(v, xGroup, xDigits);
                    float  tw    = textFont.MeasureText(label);
                    canvas.DrawText(label,
                        tickBase.X - tw / 2f,
                        tickBase.Y + textFont.Size * 1.4f,
                        SKTextAlign.Left, textFont, textPaint);
                }
            }

            // A CATEGORICAL X (brief-yield-9 R-ya9-5 — a contribution Pareto over contributor names; a chain's levels
            // over its nodes): the axis values are consecutive whole numbers from xCategoryFirst, and each is labelled
            // with its category's name rather than a number.
            if (labels && xCategories is not null)
                for (int k = 0; k < xCategories.Count; k++)
                {
                    double x = xCategoryFirst + k;
                    if (x < axes.Window.Left - 1e-9 || x > axes.Window.Right + 1e-9) continue;
                    var at = tf.PrimaryToCanvas(x, axes.Window.Top);
                    string label = xCategories[k];
                    float tw = textFont.MeasureText(label);
                    canvas.DrawText(label, at.X - tw / 2f, at.Y + textFont.Size * 1.4f, SKTextAlign.Left, textFont, textPaint);
                }

            using var majorGridPathY  = new SKPath();
            using var majorTickPathY  = new SKPath();
            using var majorGridPathY2 = new SKPath();
            using var majorTickPathY2 = new SKPath();

            foreach (var (yPrimary, ySecondary) in ticks.MajorY)
            {
                // The two lists pad each other with NaN when each side has its own spacing, so each side says for itself
                // whether this row has a tick.
                var tl0 = tf.PrimaryToCanvas(axes.Window.Left, yPrimary);
                if (double.IsFinite(yPrimary))
                {
                    majorGridPathY.MoveTo(tl0);
                    majorGridPathY.LineTo(tf.PrimaryToCanvas(axes.Window.Right, yPrimary));
                    majorTickPathY.MoveTo(tl0);
                    majorTickPathY.LineTo(tf.PrimaryToCanvas(axes.XPlusTickLength(axes.Window.Left, 1.0), yPrimary));
                }

                if (labels && !axes.YUnused && double.IsFinite(yPrimary))
                {
                    textPaint.Color = yInk ?? theme.TextColor;
                    double v     = axes.YScale == AxisScale.Log
                        ? yPrimary : EngineeringFormat.SnapNearZero(yPrimary, axes.YTick);
                    string label = EngineeringFormat.Tick(v, yGroup, yDigits);
                    float  tw    = textFont.MeasureText(label);
                    canvas.DrawText(label,
                        tl0.X - tw - lw * 4f,
                        tl0.Y + textFont.Size * 0.35f,
                        SKTextAlign.Left, textFont, textPaint);
                }

                if (axes.ShowSecondary)
                {
                    if (!axes.Y2OwnTicks)
                    {
                        var tr0 = tf.PrimaryToCanvas(axes.XPlusTickLength(axes.Window.Right, -1.0), yPrimary);
                        var tr1 = tf.PrimaryToCanvas(axes.Window.Right,                    yPrimary);
                        // With the left ticks, unless either side has a colour of its own.
                        var onRight = yInk is null && y2Ink is null ? majorTickPathY : majorTickPathY2;
                        onRight.MoveTo(tr0); onRight.LineTo(tr1);
                    }
                    else if (double.IsFinite(ySecondary))
                    {
                        var sr0 = tf.SecondaryToCanvas(axes.XPlusTickLength(axes.WindowSecondary.Right, -1.0), ySecondary);
                        var sr1 = tf.SecondaryToCanvas(axes.WindowSecondary.Right,                    ySecondary);
                        majorTickPathY2.MoveTo(sr0); majorTickPathY2.LineTo(sr1);

                        var sl = tf.SecondaryToCanvas(axes.WindowSecondary.Left,  ySecondary);
                        var sr = tf.SecondaryToCanvas(axes.WindowSecondary.Right, ySecondary);
                        majorGridPathY2.MoveTo(sl); majorGridPathY2.LineTo(sr);
                    }

                    if (labels && double.IsFinite(ySecondary))
                    {
                        textPaint.Color = y2Ink ?? theme.TextColor;
                        double v2     = EngineeringFormat.SnapNearZero(ySecondary, axes.Y2Tick);
                        string label2 = EngineeringFormat.Tick(v2, y2Group, y2Digits);
                        var    rPt    = tf.SecondaryToCanvas(axes.WindowSecondary.Right, ySecondary);
                        canvas.DrawText(label2,
                            rPt.X + lw * 4f,
                            rPt.Y + textFont.Size * 0.35f,
                            SKTextAlign.Left, textFont, textPaint);
                    }
                }
            }

            using var gridPaint = new SKPaint
            {
                Color       = RenderTheme.WithOpacity(theme.GridColor, axes.MinorTransparencyScale),
                StrokeWidth = (float)axes.GridThicknessFactor * lw,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = false
            };
            // Grid and tick STROKES are clipped to the plot box. The tick NUMBERS drawn in the
            // loops above are not — they live in the margin by design — and neither is DrawBorder,
            // whose frame is meant to straddle the edge at full thickness.
            //
            // Smith and Polar have always clipped their grids (see DrawPolarGrid/DrawSmithGrid);
            // Rect was the one that did not. A gridline landing exactly ON an edge — which happens
            // whenever a pan brings the window boundary onto the tick lattice — has half its
            // 1.25 px stroke outside the axes, so it painted a full-height line one pixel beyond
            // the axis (owner, 2026-08-21: "I even see some ticks leave the world space and render
            // outside the rect plot's box").
            var plotBox = PlotRenderer.ViewportClipRect(tf.Viewport, canvasSize);

            canvas.Save();
            canvas.ClipRect(plotBox);
            canvas.DrawPath(majorGridPath,  gridPaint);
            canvas.DrawPath(majorGridPathY, gridPaint);
            if (axes.ShowSecondary && !axes.SecondaryShareGrid)
                canvas.DrawPath(majorGridPathY2, gridPaint);

            using var tickPaint = StrokePaint(theme.TickColor, (float)axes.TickThicknessFactor * lw);
            void Ticks(SKPath path, SKPaint paint, SKColor? ink)
            {
                paint.Color = ink ?? theme.TickColor;
                canvas.DrawPath(path, paint);
            }
            Ticks(majorTickPath,  tickPaint, xInk);
            Ticks(majorTickPathY, tickPaint, yInk);
            if (axes.ShowSecondary) Ticks(majorTickPathY2, tickPaint, y2Ink);
            canvas.Restore();

            if (!minorTicks) return;

            using var minorGridPath  = new SKPath();
            using var minorTickPath  = new SKPath();
            using var minorGridPathY = new SKPath();
            using var minorTickPathY = new SKPath();

            foreach (var tx in ticks.MinorX)
            {
                minorGridPath.MoveTo(tf.PrimaryToCanvas(tx, axes.Window.Top));
                minorGridPath.LineTo(tf.PrimaryToCanvas(tx, axes.Window.Bottom));
                minorTickPath.MoveTo(tf.PrimaryToCanvas(tx, axes.Window.Top));
                minorTickPath.LineTo(tf.PrimaryToCanvas(tx, axes.YPlusTickLength(axes.Window.Top, 0.5)));
            }

            foreach (var ty in ticks.MinorY)
            {
                minorGridPathY.MoveTo(tf.PrimaryToCanvas(axes.Window.Left,  ty));
                minorGridPathY.LineTo(tf.PrimaryToCanvas(axes.Window.Right, ty));
                minorTickPathY.MoveTo(tf.PrimaryToCanvas(axes.Window.Left,                    ty));
                minorTickPathY.LineTo(tf.PrimaryToCanvas(axes.XPlusTickLength(axes.Window.Left, 0.5), ty));
            }

            using var mgPaint = new SKPaint
            {
                Color       = RenderTheme.WithOpacity(theme.MinorGridColor, axes.MinorTransparencyScale * 0.4),
                StrokeWidth = (float)axes.GridThicknessFactor * lw / 2f,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = false
            };
            canvas.Save();
            canvas.ClipRect(plotBox);
            canvas.DrawPath(minorGridPath,  mgPaint);
            canvas.DrawPath(minorGridPathY, mgPaint);

            using var mtPaint = StrokePaint(theme.TickColor, (float)axes.TickThicknessFactor * lw / 2f);
            Ticks(minorTickPath,  mtPaint, xInk);
            Ticks(minorTickPathY, mtPaint, yInk);
            // The right axis's are drawn when it asks for its own; the grid is the left axis's.
            if (axes.ShowSecondary && (axes.Look(AxisId.Y2).MinorTicks is not null || axes.Y2OwnTicks))
            {
                using var minorTickPathY2 = new SKPath();
                foreach (var ty in ticks.MinorY2)
                {
                    minorTickPathY2.MoveTo(tf.SecondaryToCanvas(axes.XPlusTickLength(axes.WindowSecondary.Right, -0.5), ty));
                    minorTickPathY2.LineTo(tf.SecondaryToCanvas(axes.WindowSecondary.Right, ty));
                }
                Ticks(minorTickPathY2, mtPaint, y2Ink);
            }
            canvas.Restore();
        }

        // ================================================================
        //  Polar grid
        // ================================================================

        /// <summary>
        /// The polar grid: the two diameters, the ring lattice, the minor tick marks along the
        /// axes, and the radius numbers.
        ///
        /// <para><b>The rings are computed here from the framed radius, not taken from
        /// <see cref="Axes.Ticks"/>, and that is the whole fix for a non-unity scale.</b> The tick
        /// set is built for a RECTANGULAR axis: <c>MinorX</c> is the lattice with every major
        /// multiple REMOVED, which is exactly right when the majors are drawn as their own darker
        /// gridlines and exactly wrong as a set of radii — the rings then had a hole in them
        /// wherever a major tick fell. It only ever looked acceptable at unity because the numbers
        /// happen to come out even there (0.2, 0.6, 1.0). Off unity it fell apart in three
        /// different ways at once: a window of ±2 drew eight rings with a gap where 1.0 should be,
        /// ±3 drew nothing but half-integers (0.5, 1.5, 2.5), and ±1.2 drew the unit-circle lattice
        /// with no ring at the boundary at all — so the plot had no frame and nothing said what its
        /// outer radius was.</para>
        ///
        /// <para>What is drawn instead is a lattice chosen for a RADIUS: a nice step
        /// (<see cref="PolarRings"/>) giving about five rings, every multiple of it present, and
        /// the boundary ring at exactly the window's own radius always drawn and always labelled.
        /// The number of rings is therefore the same at every scale, which is the property that was
        /// missing — a polar plot of tens of ohms now reads exactly like the unit-circle one.</para>
        ///
        /// <para>The radius numbers carry the axis's SI prefix through the same
        /// <see cref="EngineeringFormat"/> path the rectangular ticks use (one group for the whole
        /// axis, never one per ring), and are dropped from the inside outwards wherever the next
        /// one out has already taken the space — so a tight lattice thins its labels rather than
        /// overprinting them.</para>
        /// </summary>
        /// <param name="pattern">
        /// <b>ANT-7 §2 — the dB RADIAL MODE, and it is the only thing on this plot that changes.</b>
        /// Non-null turns the 1/2/5 lattice below into a decibel one: the outer ring is the scale's
        /// reference at world radius 1, the centre is its floor, and the rings fall at
        /// <see cref="PolarPatternScale.RingsDb"/> and are labelled in dB. Null is every polar plot
        /// that existed before, unchanged.
        /// </param>
        /// <param name="bearings">
        /// <b>Draw the 30&#176; spokes and print the angle outside the boundary ring</b>
        /// (<see cref="Plot.ShowPolarAngleLabels"/>). Requires the caller to have reserved
        /// <see cref="PlotRenderer.ComplexAngleLabelMargin"/> in the viewport; nothing here checks,
        /// because the same predicate drives both and a plot with one and not the other is not a
        /// state this code can be in.
        /// </param>
        public static void DrawPolarGrid(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Axes                 axes,
            TransformSet         tf,
            RenderTheme          theme,
            PolarPatternScale?   pattern = null,
            bool                 bearings = false)
        {
            float lw     = LineWidth(canvasSize);
            float gridSw = lw * (float)axes.GridThicknessFactor;

            // The exact plot box for everything except the boundary ring, which is drawn at the end
            // under a box one stroke wider. The ring's radius is at the window's own edge, so it is
            // tangent to the box at four points and the OUTER half of its stroke falls outside —
            // an exact clip takes that half away and the outline reads thinner at top, bottom, left
            // and right than on the diagonals (owner, 2026-09-08). Only the ring gets the slack:
            // widening the clip for the whole grid would let the diameters' square end caps poke a
            // pixel past the frame, which is the same defect one step smaller.
            var exactClip = PlotRenderer.ViewportClipRect(tf.Viewport, canvasSize);

            canvas.Save();
            canvas.ClipRect(exactClip);

            using var axisPaint = StrokePaint(theme.GridColor, gridSw);
            using var ringPaint = StrokePaint(
                RenderTheme.WithOpacity(theme.GridColor, axes.MinorTransparencyScale), gridSw);
            using var tickPaint = StrokePaint(
                theme.TickColor, lw * (float)axes.TickThicknessFactor);

            using var cross = new SKPath();
            cross.MoveTo(tf.PrimaryToCanvas(axes.Window.Left,  0.0));
            cross.LineTo(tf.PrimaryToCanvas(axes.Window.Right, 0.0));
            cross.MoveTo(tf.PrimaryToCanvas(0.0, axes.Window.Top));
            cross.LineTo(tf.PrimaryToCanvas(0.0, axes.Window.Bottom));
            canvas.DrawPath(cross, axisPaint);

            // A complex plot's window is a square centred on the origin — Plot.Autoscale and the
            // axis-limits flyout both go through Plot.SquareCentredOnOrigin — so half its width IS
            // the framed radius. Taken from the X edges because the rings are drawn in X pixels.
            double rMax = Math.Max(Math.Abs(axes.Window.Left), Math.Abs(axes.Window.Right));
            var    ctr  = tf.PrimaryToCanvas(0.0, 0.0);
            var    edge = tf.PrimaryToCanvas(rMax, 0.0);
            float  pxMax = Math.Abs(edge.X - ctr.X);

            if (!(rMax > 0) || !(pxMax > 0) || !float.IsFinite(pxMax))
            {
                canvas.Restore();
                return;
            }

            float  pxPerWorld  = pxMax / (float)rMax;
            var    (step, sub) = PolarRings(rMax);

            // A multiple landing close to the boundary is dropped rather than drawn beside it: the
            // boundary ring is always present, and two circles a fraction of a step apart read as
            // a rendering fault rather than as a lattice. Two fifths of a step is what a radius of
            // 12.5 needs — its lattice runs 2, 4, … 12, and the last of those is half a step from
            // the edge.
            double lastMultiple = rMax - step * 0.4;

            var rings  = new List<double>();
            var labels = new List<string>();

            if (pattern is { } pat)
            {
                // A dB lattice, innermost first so the shared drawing loop below (which treats the
                // LAST entry as the boundary) needs no second form. The boundary is at world radius
                // 1 by construction — not at rMax — so panning or zooming a pattern plot moves the
                // whole disc without ever moving the outer ring off its own reference.
                var dbRings = pat.RingsDb;
                for (int k = dbRings.Count - 1; k >= 0; k--)
                {
                    rings.Add(pat.Radius(dbRings[k]));
                    labels.Add(pat.RingLabel(dbRings[k], withUnit: k == 0));
                }
                if (rings.Count == 0) { rings.Add(1.0); labels.Add(pat.RingLabel(pat.ReferenceDb, true)); }
                // Five dB marks on a ten dB lattice, the same "a minor tick lands on a number worth
                // reading" rule the linear branch applies to its own mantissa.
                sub = 2;
            }
            else
            {
                for (int n = 1; n * step <= lastMultiple; n++) rings.Add(n * step);
                rings.Add(rMax);
            }

            float boundaryPx = pattern is null ? pxMax : (float)rings[^1] * pxPerWorld;

            for (int i = 0; i < rings.Count - 1; i++)
                canvas.DrawCircle(ctr.X, ctr.Y, (float)rings[i] * pxPerWorld, ringPaint);

            // ── The bearing SPOKES (owner request, 2026-09-11) ─────────────────────────────────
            //
            // Drawn at the same weight as the rings, and only where the two diameters have not
            // already drawn one — the 0/90/180/270 spokes ARE the cross above, at axis weight, and
            // a second line over them reads as a thicker one of a different colour.
            if (bearings)
            {
                float rPx = pattern is null ? pxMax : (float)rings[^1] * pxPerWorld;
                using var spokes = new SKPath();
                for (int a = 0; a < 360; a += BearingStepDeg)
                {
                    if (a % 90 == 0) continue;
                    var (ux, uy) = BearingUnit(a, pattern is not null);
                    spokes.MoveTo(ctr.X, ctr.Y);
                    spokes.LineTo(ctr.X + (float)ux * rPx, ctr.Y + (float)uy * rPx);
                }
                canvas.DrawPath(spokes, ringPaint);
            }

            // Minor radii are marked as short ticks ACROSS the two diameters rather than as rings
            // of their own. Five subdivisions of five rings is twenty-five circles, which stops
            // reading as a grid and starts reading as shading; on the axes they give the same fine
            // reading at a fifth of the ink, and they are the polar counterpart of the minor ticks
            // DrawRectGrid puts on its own two edges.
            double minorStep = step / sub;
            var    minorRadii = new List<double>();
            if (pattern is { } patM)
            {
                // Halfway between each pair of dB rings, in dB — which is NOT halfway in radius,
                // because the radius is linear in decibels and the rings are evenly spaced in them.
                // (It is, here; the arithmetic is written as a dB step regardless so a non-uniform
                // lattice would still land right.)
                var db = patM.RingsDb;
                for (int k = 0; k + 1 < db.Count; k++)
                    minorRadii.Add(patM.Radius(0.5 * (db[k] + db[k + 1])));
                if (db.Count > 0)
                {
                    double last = db[^1] - patM.RingStepDb * 0.5;
                    if (last > patM.FloorDb) minorRadii.Add(patM.Radius(last));
                }
                minorStep = minorRadii.Count > 1
                    ? Math.Abs(minorRadii[0] - minorRadii[1])
                    : (minorRadii.Count == 1 ? minorRadii[0] : 0.0);
            }
            else
            {
                for (int n = 1; n * minorStep <= lastMultiple; n++)
                    if (n % sub != 0) minorRadii.Add(n * minorStep);     // a major radius: its ring is drawn
            }

            if (sub > 1 && minorStep * pxPerWorld >= MinMinorTickSpacingPx)
            {
                float  halfX     = (float)(axes.TickLengthX / 2);
                float  halfY     = (float)(axes.TickLengthY / 2);

                using var minorTicks = new SKPath();
                foreach (double rm in minorRadii)
                {
                    foreach (double s in new[] { rm, -rm })
                    {
                        minorTicks.MoveTo(tf.PrimaryToCanvas(s, -halfY));
                        minorTicks.LineTo(tf.PrimaryToCanvas(s,  halfY));
                        minorTicks.MoveTo(tf.PrimaryToCanvas(-halfX, s));
                        minorTicks.LineTo(tf.PrimaryToCanvas( halfX, s));
                    }
                }
                canvas.DrawPath(minorTicks, tickPaint);
            }

            // The boundary ring, and only the boundary ring, under the widened box.
            canvas.Restore();
            canvas.Save();
            canvas.ClipRect(SKRect.Inflate(exactClip, gridSw, gridSw));
            canvas.DrawCircle(ctr.X, ctr.Y, boundaryPx, axisPaint);

            canvas.Restore();

            // The bearings themselves, in the margin PlotRenderer.ComputeViewport reserved for
            // them — so they are drawn UNCLIPPED by the viewport box, and never over the disc.
            // Without that reserved margin this would clip to nothing rather than overprint, which
            // is why the two are written as one feature.
            if (bearings)
                DrawPolarBearings(canvas, axes, theme, lw, ctr, boundaryPx, pattern is not null);

            canvas.Save();
            canvas.ClipRect(exactClip);

            // The radius numbers, whatever the radius is. This used to be gated on
            // `axes.Window.Width < 8` as well, which was safe only while a Polar plot could never
            // frame anything much bigger than the unit circle: once autoscale is allowed off that
            // floor (Plot.UnityMinimumApplies), a locus of tens of ohms drew a grid of unlabelled
            // rings and there was nothing on the plot to say what scale it was at.
            // At every size: the text scales with the canvas (lw), so a plot made small — or a Data Display zoomed far
            // out — keeps its numbers in proportion rather than losing them under a fixed pixel width.
            {
                var (lblFont, lblPaint) = MakeTextObjects(axes.FontSizeTicks * 0.85, lw, theme);
                using var _lf1 = lblFont;
                using var _lp1 = lblPaint;
                lblPaint.Color = RenderTheme.WithOpacity(lblPaint.Color, axes.MinorTransparencyScale);

                int   group = EngineeringFormat.GroupFor(EngineeringFormat.AxisMagnitude(rMax));
                float gap   = lw * 2.5f;
                float baseY = ctr.Y - (float)(axes.TickLengthY / 2) * pxPerWorld - gap;

                // Outwards-in, so the boundary number — the one that says what scale the plot is
                // at — is the one that survives a lattice too tight to label completely.
                float takenLeft = float.MaxValue;
                for (int i = rings.Count - 1; i >= 0; i--)
                {
                    // A dB lattice labels itself: its numbers are already round and its outer ring
                    // carries the unit, so the SI-prefix grouping the linear branch needs would turn
                    // "-20 dB" into "-20" with a stray prefix on the axis.
                    string text  = pattern is not null && i < labels.Count
                        ? labels[i]
                        : EngineeringFormat.Tick(rings[i], group, axes.NumDigitsXAxis);
                    float  right = ctr.X + (float)rings[i] * pxPerWorld - gap;
                    float  left  = right - lblFont.MeasureText(text);
                    if (right > takenLeft - gap) continue;

                    canvas.DrawText(text, left, baseY, SKTextAlign.Left, lblFont, lblPaint);
                    takenLeft = left;
                }
            }

            canvas.Restore();
        }

        /// <summary>
        /// The ring lattice for a polar plot framed at <paramref name="rMax"/>: the radial step and
        /// the number of subdivisions of it that carry a minor tick.
        ///
        /// <para>The step is the nearest 1/2/5 decade to <c>rMax / 5</c>, so the plot carries
        /// roughly five rings whatever its scale, and the numbers on them are the ones a reader
        /// would have chosen — a unit-circle plot gets 0.2 &#8230; 1.0 (the companion to a Smith
        /// chart's own radial grid), ±2 gets 0.5 &#8230; 2.0, ±50 gets 10 &#8230; 50.</para>
        ///
        /// <para>Subdivisions follow the step's own mantissa rather than a constant, so a minor
        /// tick always lands on a number worth reading: a step of 1 or 5 divides by five, a step of
        /// 2 divides by four (giving halves, not fifths of a two).</para>
        /// </summary>
        /// <summary>Spacing of the bearing spokes and their labels, in degrees. 30 is what an
        /// antenna-range plot is read on, and it divides 360 into twelve legible marks.</summary>
        internal const int BearingStepDeg = 30;

        /// <summary>
        /// The unit vector for a bearing, in CANVAS axes (y DOWN), under the plot's own angular
        /// convention.
        ///
        /// <para><paramref name="compass"/> true is the PATTERN convention —
        /// 0&#176; at the top, increasing clockwise — and it is
        /// <see cref="PolarPatternAngle.Point"/>'s, restated here in canvas axes rather than called,
        /// because that one returns WORLD coordinates on the unit disc and this has only a pixel
        /// centre and a pixel radius to work from. False is the complex plane's: 0&#176; at the
        /// right, increasing counter-clockwise, which is the angle a locus plot's own points carry.</para>
        /// </summary>
        internal static (double X, double Y) BearingUnit(double deg, bool compass)
        {
            double rad = (compass ? 90.0 - deg : deg) * Math.PI / 180.0;
            return (Math.Cos(rad), -Math.Sin(rad));
        }

        /// <summary>
        /// <b>How far below the boundary ring the bearing at 180&#176; reaches</b>, in pixels — zero
        /// when the plot is not printing bearings.
        ///
        /// <para>It exists because two things are drawn under a pattern plot and neither knew about
        /// the other: the bearings, which live in the margin the VIEWPORT reserved for them, and the
        /// angle-axis line, which is placed from the viewport's own bottom edge. With "Angles" on,
        /// the "180" sat exactly where the caption was written (owner, 2026-09-11) — one printed
        /// over the other.</para>
        ///
        /// <para>The arithmetic is <see cref="DrawPolarBearings"/>'s own, for the one bearing that
        /// matters here: its anchor is <c>gap + 2 · halfH</c> below the ring and the glyph descends
        /// a little past that baseline, so the caption starts clear of the whole number.</para>
        /// </summary>
        internal static float PolarBearingDropPx(Plot plot, float lw)
        {
            if (plot is null || plot.PlotType != PlotType.Polar || !plot.ShowPolarAngleLabels)
                return 0f;

            float size = (float)(plot.Axes.FontSizeTicks * 0.85 * lw);
            return lw * 3f + size * 1.1f;      // gap + 2·halfH (0.72) + descent, with headroom
        }

        /// <summary>
        /// The bearing numbers, printed just outside the boundary ring in the margin
        /// <see cref="PlotRenderer.ComplexAngleLabelMargin"/> reserved. Each is centred on its own
        /// spoke, which is what puts "0" over the top of a pattern plot and "90" off its right
        /// shoulder without a per-quadrant alignment table.
        /// </summary>
        private static void DrawPolarBearings(SKCanvas canvas, Axes axes, RenderTheme theme,
                                              float lw, SKPoint ctr, float boundaryPx, bool compass)
        {
            var (font, paint) = MakeTextObjects(axes.FontSizeTicks * 0.85, lw, theme);
            using var _f = font;
            using var _p = paint;

            float gap = lw * 3f;
            for (int a = 0; a < 360; a += BearingStepDeg)
            {
                var (ux, uy) = BearingUnit(a, compass);
                string text = a.ToString(CultureInfo.InvariantCulture);

                // Centred ON the spoke: the anchor is pushed out by the text's own half-extent in
                // the spoke's direction, so the label clears the ring by `gap` whatever bearing it
                // is at. The vertical half-extent uses the cap height rather than the full line, so
                // a label at the top and one at the bottom sit the same distance off the ring.
                float halfW = font.MeasureText(text) / 2f;
                float halfH = font.Size * 0.36f;
                float rx    = boundaryPx + gap + halfW;
                float ry    = boundaryPx + gap + halfH;

                float x = ctr.X + (float)ux * rx;
                float y = ctr.Y + (float)uy * ry + halfH;
                canvas.DrawText(text, x, y, SKTextAlign.Center, font, paint);
            }
        }

        internal static (double Step, int Subdivisions) PolarRings(double rMax)
        {
            if (!(rMax > 0) || !double.IsFinite(rMax)) return (0, 0);

            double raw = rMax / PolarRingTarget;
            double mag = Math.Pow(10.0, Math.Floor(Math.Log10(raw)));
            double m   = raw / mag;

            // The thresholds are nudged inwards by a tolerance because the mantissa is a QUOTIENT
            // and a decade boundary does not survive one: rMax = 1.5 gives m = 2.9999999999999996
            // and rMax = 0.75 gives m = 1.4999999999999998, so a bare `m < 3` and `m < 1.5` both
            // take the finer branch and the plot comes back with seven rings and a tick comb twice
            // the density of its neighbours — for a radius one digit long.
            const double tol = 1e-9;
            double nice = m < 1.5 - tol ? 1.0
                        : m < 3.0 - tol ? 2.0
                        : m < 7.0 - tol ? 5.0
                        :                 10.0;
            return (nice * mag, nice == 2.0 ? 4 : 5);
        }

        /// <summary>Rings a polar plot aims to carry, at any scale — what <see cref="PolarRings"/>
        /// searches its step for.</summary>
        private const int PolarRingTarget = 5;

        /// <summary>How far the Smith chart's grid numbers are allowed to shrink with the disc
        /// before they stop shrinking and start being dropped instead. A face much under half the
        /// tick size stops being read and starts being texture, and a chart that small has more to
        /// gain from three legible numbers than from ten unreadable ones.</summary>
        private const double SmithLabelMinScale = 0.45;

        /// <summary>Font sizes of disc RADIUS below which the Smith grid carries no numbers at all.
        /// At the floor scale a number is about two font sizes wide, so a disc under this is one a
        /// single label would very nearly span — there is no chart left in there to annotate.
        /// </summary>
        private const double SmithLabelMinDiscFaces = 4.0;

        /// <summary>Canvas pixels below which the polar minor ticks stop being drawn. Absolute
        /// rather than a multiple of the line width on purpose: this is a question about what the
        /// eye can still separate, and a comb finer than a few pixels reads as a grey band on the
        /// axis however thin its strokes are.</summary>
        private const float MinMinorTickSpacingPx = 4f;

        // ================================================================
        //  Smith chart grid
        // ================================================================

        // THE ADMITTANCE GRID'S COLOUR is a faded red (owner instruction, 2026-09-19): the impedance family
        // is the chart, and the admittance family is a second reading laid over it, legible because it is
        // a different colour from everything else on the plot. Both are theme roles now —
        // RenderTheme.SmithImpedanceGridColor / SmithAdmittanceGridColor — whose built-in values are the
        // grid grey and this red, so an unrecoloured chart is the one drawn before. The admittance family
        // is stroked at the impedance arcs' transparency, in one path and one draw, for the reason
        // recorded below: two 50% strokes crossing read 75% and the grid goes dark where it is busiest.

        public static void DrawSmithGrid(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Axes                 axes,
            TransformSet         tf,
            RenderTheme          theme,
            bool                 admittance = false,
            SmithChartLook?      look       = null)
        {
            float lw     = LineWidth(canvasSize);
            float gridSw = lw * (float)axes.GridThicknessFactor;

            // THE LOOK (docs/design/smith-chart.md §5.4a). A caller that passes none gets the chart this
            // method always drew, with the older flag's admittance grid. Which families are drawn, and
            // how dense, is all that changes below; the NORMAL density is this method's own grid,
            // untouched, and every other one is SmithChartPaper's.
            look ??= SmithChartLook.Default.WithAdmittanceGrid(admittance);
            bool impedance = look.Grid != SmithGridFamily.Y;
            admittance     = look.Grid != SmithGridFamily.Z;

            // The OUTLINE is separated from the grid it bounds, rather than the clip being widened
            // to fit it. Both are needed and they want opposite things: the constant-R and
            // constant-X arcs must be cut off exactly at |Γ| = 1, and the outline — the r = 0
            // circle, which IS that boundary — must not be, since a clip cut to its own radius
            // takes the outer half of its stroke away all the way round. That is why the outline
            // read thinner than the arcs inside it.
            //
            // Widening the disc clip by a stroke fixed the outline and let the reactance arcs run
            // past the boundary by their own thickness (owner, 2026-09-08). Arcs meet the boundary
            // at a shallow angle, so a stroke's width of radial slack shows up as a much longer
            // tail along the edge — an arc leaves the disc visibly where a circle concentric with
            // it would not. So the arcs keep the exact clip they always had, and the outline is
            // drawn afterwards, outside it.
            var   unitCtr = tf.PrimaryToCanvas(0.0, 0.0);
            var   unitEdge = tf.PrimaryToCanvas(1.0, 0.0);
            float unitPxR = Math.Abs(unitEdge.X - unitCtr.X);

            var exactClip = PlotRenderer.ViewportClipRect(tf.Viewport, canvasSize);

            canvas.Save();
            canvas.ClipRect(exactClip);

            bool clipToUnit = axes.Window.Width == 2
                           && axes.Window.X     == -1
                           && axes.Window.Y     == -1;
            if (clipToUnit)
            {
                using var unitPath = new SKPath();
                unitPath.AddCircle(unitCtr.X, unitCtr.Y, unitPxR);
                canvas.ClipPath(unitPath, SKClipOperation.Intersect, antialias: true);
            }

            // A COMPRESSED chart framed on its own rim is clipped to that rim, as the ordinary chart is
            // to the unit circle: what is outside |Γ| = OuterGamma is not part of the chart.
            double rim      = look.OuterGamma;
            bool   clipToRim = !clipToUnit && rim > 1.0
                            && Math.Abs(axes.Window.Width - 2 * rim) < 1e-9 * rim
                            && Math.Abs(axes.Window.X + rim) < 1e-9 * rim
                            && Math.Abs(axes.Window.Y + rim) < 1e-9 * rim;
            if (clipToRim)
            {
                using var rimPath = new SKPath();
                rimPath.AddCircle(unitCtr.X, unitCtr.Y, (float)(unitPxR * rim));
                canvas.ClipPath(rimPath, SKClipOperation.Intersect, antialias: true);
            }

            var density = SmithChartPaper.Resolve(look.Density, unitPxR);

            using var smithPaint = StrokePaint(theme.GridColor, gridSw);

            // WHAT THE WHOLE FAMILY IS PAINTED WITH, in ONE stroked draw: the grid colour at the
            // transparency each arc used to carry individually. Painting each arc separately at
            // MinorTransparencyScale composited every crossing — two 50% strokes over each other
            // read 75%, three read 87.5%, so the grid was darkest exactly where it is busiest and
            // the chart looked stippled rather than ruled (owner, 2026-09-08). One draw of one
            // path is one coverage mask however much that path overlaps itself, so a crossing is
            // the same tone as a single stroke. See the note above `family` below.
            // BUTT caps, not the square ones `StrokePaint` gives: a trimmed arc's end is a cut, and
            // a square cap would push it half a stroke past the circle it was cut at.
            using var arcPaint = new SKPaint
            {
                Color       = theme.SmithImpedanceGridColor.WithAlpha(
                    (byte)Math.Clamp(axes.MinorTransparencyScale * 255.0, 0, 255)),
                StrokeWidth = gridSw,
                Style       = SKPaintStyle.Stroke,
                StrokeCap   = SKStrokeCap.Butt,
                IsAntialias = true,
            };

            using var realAxis = new SKPath();
            realAxis.MoveTo(tf.PrimaryToCanvas(axes.Window.Left,  0.0));
            realAxis.LineTo(tf.PrimaryToCanvas(axes.Window.Right, 0.0));
            if (!clipToUnit)
            {
                realAxis.MoveTo(tf.PrimaryToCanvas(1.0, axes.Window.Top));
                realAxis.LineTo(tf.PrimaryToCanvas(1.0, axes.Window.Bottom));
            }

            double[] constantRValues = { 0, 0.5, 1, 2, 5, 10, -0.5, -0.8, -1.2, -1.5, -2, -2.5, -3, -4, -7, -12 };
            double[] constantXValues = { 0.2, 0.5, 1, 2, 5, 10 };

            // The circles that carry a NUMBER, in the order the numbers are PLACED — which is a
            // priority, because a label landing on one already placed is dropped (see below). The
            // unit circle goes first: r = 1 is the chart's own centre and x = ±1 its cardinal arcs,
            // and a zoomed-out chart with no 1 on it says nothing at all. The rest run outwards-in
            // from the roomy r = 0 side, so what is lost is what piles into r → ∞ at the right.
            //
            // Resistance is the positive family only: r = 0 is the outline and the negative values
            // are the extended chart outside |Γ| = 1, and neither has ever been labelled. Reactance
            // is `constantXValues` reordered — that array is INDEXED by the arc mask tables above
            // and must keep its own order.
            double[] constantRLabelValues = { 1, 0.5, 2, 5, 10 };
            double[] constantXLabelValues = { 1, 0.2, 0.5, 2, 5, 10 };

            // THE ADMITTANCE FAMILY IS THE IMPEDANCE FAMILY REFLECTED THROUGH Γ = 0, and that is
            // the whole of it (owner instruction, 2026-09-19). Constant-g circles and constant-b
            // arcs are what constant-r and constant-x become under y = 1/z, which in the reflection
            // coefficient plane is Γ → −Γ; so the same two tables, the same masking, the same
            // one-path-one-draw accumulation produce both, with `s` the only difference. Deriving
            // the g/b circles independently would be a second set of formulas for one picture, and
            // the two would disagree the first time either was touched.
            //
            // The real axis and the unit circle are their OWN reflections, so they are drawn once.
            (float cx, float cy, float r, double rVal)[] RCircles(double s)
            {
                var result = new (float cx, float cy, float r, double rVal)[constantRValues.Length];
                for (int i = 0; i < constantRValues.Length; i++)
                {
                    double rv      = constantRValues[i];
                    double radius  = 1.0 / (1.0 + rv);
                    double centreX = s * (1.0 - radius);
                    var    cPx     = tf.PrimaryToCanvas(centreX, 0.0);
                    var    ePx     = tf.PrimaryToCanvas(centreX + radius, 0.0);
                    float  pxR     = Math.Abs(ePx.X - cPx.X);
                    result[i]      = (cPx.X, cPx.Y, pxR, rv);
                }
                return result;
            }

            (float cx, float cy, float r, double xVal)[] XCircles(double s)
            {
                var result = new (float cx, float cy, float r, double xVal)[constantXValues.Length];
                for (int i = 0; i < constantXValues.Length; i++)
                {
                    double xv     = constantXValues[i];
                    double radius = 1.0 / xv;
                    var    cPx    = tf.PrimaryToCanvas(s * 1.0, s * -radius);
                    var    ePx    = tf.PrimaryToCanvas(s * 1.0 + radius, s * -radius);
                    float  pxR    = Math.Abs(ePx.X - cPx.X);
                    result[i]     = (cPx.X, cPx.Y, pxR, xv);
                }
                return result;
            }

            var rCircles = RCircles(+1.0);
            var xCircles = XCircles(+1.0);

            var rMaskTable = new System.Collections.Generic.Dictionary<int, int[]>
            {
                [1]  = new[] { 2 },
                [2]  = new[] { 4 },
                [3]  = new[] { 4 },
                [4]  = new[] { 5 },
                [11] = new[] { 2 },
                [12] = new[] { 4 },
                [13] = new[] { 4 },
                [14] = new[] { 5 },
            };

            var xMaskTable = new System.Collections.Generic.Dictionary<int, int[]>
            {
                [0] = new[] {  3, 13 },
                [1] = new[] {  2, 13 },
                [2] = new[] {  4, 14 },
                [3] = new[] {  4, 14 },
                [4] = new[] {  4, 14 },
            };

            // ── ONE PATH, ONE STROKED DRAW, AND WHY THE TRIM IS ANGULAR ───────────────────
            //
            // The family has to reach the canvas in ONE draw: N draws composite N times and the
            // grid goes dark wherever it is busiest (the stippling recorded in
            // src/Render/RESOLVED.md). It may not do that with a `SaveLayer`, because Skia's SVG
            // device DROPS a layer's contents entirely and every exported chart then carries its
            // outline and its numbers over a blank disc.
            //
            // So the arcs are accumulated into one path and stroked once. **One `DrawPath` is one
            // coverage mask however much the path overlaps itself**, so a crossing reads a single
            // stroke's tone — measured on two crossing circles at 50% black: one path reads 127 at
            // the crossing, two draws read 63 (`VectorExportClipAndLayerTests`).
            //
            // WHAT IS ACCUMULATED IS THE CENTRELINE, NOT THE STROKED OUTLINE, and that is the
            // whole of the 2026-09-14 fix. Accumulating each arc's own `GetFillPath` outline and
            // FILLING the result looks equivalent and is not: the trimmed arcs come back from
            // `SKPath.Op` with pathops' own contour orientation, which is not the orientation
            // `AddCircle` + the stroker produce and is not even the same from one call to the
            // next. Under a winding fill two pieces of opposite orientation CANCEL where they
            // overlap, so every crossing between such a pair was punched out — a white rhombus the
            // size of the two stroke widths, which at the default hairline was a 1 px pinhole and
            // at a heavier grid was unmistakable (owner: "gaps where the grid lines overlap, looks
            // almost like an XOR"). A stroke has no such failure mode: Skia strokes the whole path
            // in one pass and its own output is consistently oriented.
            //
            // A masked arc is therefore trimmed in ANGLE rather than by a region op —
            // `AccumulateArc` below removes the spans that fall inside the masking circles. That is
            // exact for circles, needs no pathops at all, and is what lets every arc share the one
            // draw. The masking circles are pairwise TANGENT here (an x-arc and its conjugate meet
            // only at Γ = 1, as do two r-circles), so removing the union of their spans says
            // exactly what the even-odd exclusion region used to say.
            using var family = new SKPath();

            // The angular spans of the circle (cx, cy, pxR) that lie inside `masks`, removed; what
            // is left is added to `family` as open arcs. Skia measures angles from +x towards +y,
            // which in canvas coordinates is the same convention `Math.Atan2(dy, dx)` gives here.
            void AccumulateArc(SKPath path, float cx, float cy, float pxR,
                               IEnumerable<(float cx, float cy, float r)>? masks)
            {
                if (pxR <= 0 || !float.IsFinite(pxR)) return;

                var cuts = new List<(double Lo, double Hi)>();
                if (masks is not null)
                {
                    foreach (var (mx, my, mr) in masks)
                    {
                        if (!(mr > 0) || !float.IsFinite(mr)) continue;

                        double dx = mx - cx, dy = my - cy;
                        double d  = Math.Sqrt(dx * dx + dy * dy);

                        if (d + pxR <= mr) return;               // the whole circle is inside the mask
                        if (d >= pxR + mr || d + mr <= pxR) continue;  // disjoint, or the mask is inside it

                        double half = Math.Acos(Math.Clamp((d * d + pxR * pxR - mr * mr) / (2 * d * pxR), -1.0, 1.0))
                                    * 180.0 / Math.PI;
                        double mid  = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                        cuts.Add((mid - half, mid + half));
                    }
                }

                var oval = new SKRect(cx - pxR, cy - pxR, cx + pxR, cy + pxR);

                if (cuts.Count == 0)
                {
                    // Closed, so there is no butt-capped seam where the sweep would have met itself.
                    path.AddCircle(cx, cy, pxR);
                    return;
                }

                // Normalise each cut to [0, 360) and split the one that wraps, then walk the gaps
                // between them in order — what survives is everything no cut covers.
                var spans = new List<(double Lo, double Hi)>();
                foreach (var (lo, hi) in cuts)
                {
                    double a = ((lo % 360.0) + 360.0) % 360.0;
                    double b = a + (hi - lo);
                    if (b <= 360.0) spans.Add((a, b));
                    else { spans.Add((a, 360.0)); spans.Add((0.0, b - 360.0)); }
                }
                spans.Sort((u, v) => u.Lo.CompareTo(v.Lo));

                // A sweep of a few thousandths of a degree is a tangency, not an arc; it would
                // reach an SVG export as a bare `M` with nothing after it.
                const double MinSweepDeg = 0.01;

                double at = 0.0;
                foreach (var (lo, hi) in spans)
                {
                    if (lo - at > MinSweepDeg) path.AddArc(oval, (float)at, (float)(lo - at));
                    at = Math.Max(at, hi);
                }
                if (360.0 - at > MinSweepDeg) path.AddArc(oval, (float)at, (float)(360.0 - at));
            }

            float realAxisY = tf.PrimaryToCanvas(0.0, 0.0).Y;

            // ONE family, accumulated into one path. Called twice when the admittance grid is on —
            // the second time with the reflected circles, which is what makes the two pictures the
            // same picture.
            void AccumulateFamily(SKPath path,
                                  (float cx, float cy, float r, double rVal)[] rC,
                                  (float cx, float cy, float r, double xVal)[] xC)
            {
                for (int i = 0; i < rC.Length; i++)
                {
                    var (cx, cy, pxR, rVal) = rC[i];

                    // r = 0 IS the unit circle — the chart's outline. It is drawn after the family,
                    // at full strength like the real axis, and never inside it: it is not one of the
                    // arcs the transparency is for. It is also its own reflection, so the admittance
                    // pass skips it for the same reason and draws nothing extra.
                    if (rVal == 0) continue;

                    if (rMaskTable.TryGetValue(i, out int[]? xMaskIndices))
                    {
                        var maskedCircles = xMaskIndices
                            .SelectMany(xi =>
                            {
                                var (xcx, xcy, xr, _) = xC[xi];
                                return new[] { (xcx, xcy, xr), (xcx, 2f * realAxisY - xcy, xr) };
                            });

                        AccumulateArc(path, cx, cy, pxR, maskedCircles);
                    }
                    else
                    {
                        AccumulateArc(path, cx, cy, pxR, null);
                    }
                }

                for (int i = 0; i < xC.Length; i++)
                {
                    var (cx, cy, pxR, _) = xC[i];
                    float conjCy = 2f * realAxisY - cy;

                    if (xMaskTable.TryGetValue(i, out int[]? rMaskIndices))
                    {
                        var maskCircles = rMaskIndices
                            .Select(ri => { var (rcx, rcy, rr, _) = rC[ri]; return (rcx, rcy, rr); })
                            .ToArray();

                        AccumulateArc(path, cx, cy,     pxR, maskCircles);
                        AccumulateArc(path, cx, conjCy, pxR, maskCircles);
                    }
                    else
                    {
                        AccumulateArc(path, cx, cy,     pxR, null);
                        AccumulateArc(path, cx, conjCy, pxR, null);
                    }
                }
            }

            if (density == SmithGridDensity.Normal)
            {
            AccumulateFamily(family, rCircles, xCircles);

            // THE ADMITTANCE FAMILY GOES DOWN FIRST, under the impedance one: it is the reference
            // grid the work is read against, and the chart's own arcs are what the reader is
            // following. Same stroke, same transparency, its own colour.
            if (admittance)
            {
                using var yFamily = new SKPath();
                AccumulateFamily(yFamily, RCircles(-1.0), XCircles(-1.0));

                using var yPaint = new SKPaint
                {
                    Color       = theme.SmithAdmittanceGridColor.WithAlpha(
                        (byte)Math.Clamp(axes.MinorTransparencyScale * 255.0, 0, 255)),
                    StrokeWidth = gridSw,
                    Style       = SKPaintStyle.Stroke,
                    StrokeCap   = SKStrokeCap.Butt,
                    IsAntialias = true,
                };
                canvas.DrawPath(yFamily, yPaint);
            }

            if (impedance) canvas.DrawPath(family, arcPaint);
            }
            else
            {
                SmithChartPaper.DrawGrid(canvas, tf, density, impedance, admittance,
                                         theme.SmithImpedanceGridColor, theme.SmithAdmittanceGridColor,
                                         gridSw, axes.MinorTransparencyScale, outside: !clipToUnit);
            }

            canvas.DrawPath(realAxis, smithPaint);

            // Out of the disc clip: the outline, and only the outline. It and the real axis stay at
            // full strength — they are the chart's frame and its reference, not grid. The rect clip
            // is widened by one stroke for the outline alone, because the disc is tangent to the
            // plot box at four points and an exact box clip halves the stroke there exactly as the
            // disc clip halved it everywhere.
            canvas.Restore();
            canvas.Save();
            canvas.ClipRect(clipToUnit || clipToRim ? SKRect.Inflate(exactClip, gridSw, gridSw) : exactClip);
            if (unitPxR > 0 && float.IsFinite(unitPxR))
                canvas.DrawCircle(unitCtr.X, unitCtr.Y, unitPxR, smithPaint);
            if (rim > 1.0 && unitPxR > 0 && float.IsFinite(unitPxR))
                canvas.DrawCircle(unitCtr.X, unitCtr.Y, (float)(unitPxR * rim), smithPaint);

            // ---- The grid numbers ----------------------------------------------------------
            //
            // A Smith chart's grid is FIXED in the Γ plane — its arcs ARE the unit disc's — so
            // unlike a polar plot's rings it cannot be re-latticed for a wider window. Zoom out and
            // the whole chart is simply a smaller object in a bigger box, and its numbers have to
            // travel with it. They did not: the size came from the CANVAS (`FontSizeTicks * lw`),
            // so as the window widened the anchors closed on each other at constant text size and
            // the numbers printed over one another — crowded at ±2, a blob by ±5, a smudge at ±10
            // (owner, 2026-09-08).
            //
            // Two things are done about it and BOTH are needed. The text scales with the disc, so
            // the chart stays self-similar as far down as text can still be read; and what will not
            // fit even then is DROPPED rather than overprinted, because past the scale floor there
            // is no size that makes room. Scaling alone ends in two-pixel mush; thinning alone
            // throws away numbers a smaller face would have fitted.
            // At every canvas size, as the Polar grid's numbers are: the face scales with the canvas (lw).
            if (unitPxR > 0 && float.IsFinite(unitPxR))
            {
                // The disc's radius runs as 1/(half-window), so this IS the chart's own zoom, and
                // it is exactly 1 at the unit window — where nothing about the picture changes. It
                // comes from the window's WIDTH rather than from unitPxR so that panning, which
                // moves the disc without resizing it, cannot change the size of a number.
                double zoom  = axes.Window.Width > 2.0 ? 2.0 / axes.Window.Width : 1.0;
                double scale = Math.Max(SmithLabelMinScale, zoom);

                var (lblFont, lblPaint) = MakeTextObjects(axes.FontSizeTicks * 0.85 * scale, lw, theme);
                using var _lf2 = lblFont;
                using var _lp2 = lblPaint;
                lblPaint.Color = RenderTheme.WithOpacity(lblPaint.Color, axes.MinorTransparencyScale);

                lblFont.GetFontMetrics(out var metrics);

                // Below this the chart is a glyph rather than a chart: a number is about as wide as
                // the disc it would annotate, and thinning would leave one arbitrary survivor
                // sitting on a smudge. Nothing is the better answer there than something.
                bool numbered = unitPxR >= lblFont.Size * SmithLabelMinDiscFaces;

                // What has already been placed. A Smith chart's numbers crowd in TWO dimensions —
                // the reactance arcs' labels come down the outside of the disc towards the same
                // r → ∞ point the resistance numbers run into — so this is a rect overlap
                // test, not the one-dimensional "taken so far" edge DrawPolarGrid gets away with.
                var   placed = new List<SKRect>();
                float pad    = lblFont.Size * 0.30f;

                void Place(string text, float left, float baselineY)
                {
                    var box = new SKRect(left, baselineY + metrics.Ascent,
                                         left + lblFont.MeasureText(text), baselineY + metrics.Descent);
                    var probe = SKRect.Inflate(box, pad, pad);
                    foreach (var taken in placed)
                        if (taken.IntersectsWith(probe)) return;

                    placed.Add(box);
                    canvas.DrawText(text, left, baselineY, SKTextAlign.Left, lblFont, lblPaint);
                }

                if (numbered)
                {
                    // The other densities number more of their own lines (SmithChartPaper.LabelValues).
                    // A Y-ONLY chart numbers its own family: the same values at the reflected anchors
                    // (Γ → −Γ), hung the other way so they still fall inside the disc.
                    IReadOnlyList<double> rLabels = density == SmithGridDensity.Normal
                        ? constantRLabelValues : SmithChartPaper.LabelValues(density);
                    IReadOnlyList<double> xLabels = density == SmithGridDensity.Normal
                        ? constantXLabelValues : SmithChartPaper.LabelValues(density);

                    foreach (double rVal in rLabels)
                    {
                        var g  = RfHelpers.Z2G(new Complex(rVal, 0));
                        if (!impedance) g = -g;
                        var pt = tf.PrimaryToCanvas(g.Real, g.Imaginary);
                        string text = impedance ? " " + rVal.ToString("G4") : rVal.ToString("G4") + " ";
                        Place(text, impedance ? pt.X : pt.X - lblFont.MeasureText(text), pt.Y - metrics.Ascent);
                    }

                    foreach (double xVal in xLabels)
                    {
                        var g   = RfHelpers.Z2G(new Complex(0, xVal));
                        if (!impedance) g = -g;
                        var ptU = tf.PrimaryToCanvas( g.Real,  g.Imaginary);
                        var ptD = tf.PrimaryToCanvas( g.Real, -g.Imaginary);

                        string textU = " "  + xVal.ToString("G4");
                        string textD = " -" + xVal.ToString("G4");

                        // Past x = 1 the label would run off the right of the disc, so it hangs
                        // from the anchor's left instead. Unchanged from before the thinning.
                        bool  hangRight = (xVal <= 1.0) == impedance;
                        float leftU = hangRight ? ptU.X : ptU.X - lblFont.MeasureText(textU);
                        float leftD = hangRight ? ptD.X : ptD.X - lblFont.MeasureText(textD);

                        Place(textU, leftU, impedance ? ptU.Y - metrics.Ascent  : ptU.Y - metrics.Descent);
                        Place(textD, leftD, impedance ? ptD.Y - metrics.Descent : ptD.Y - metrics.Ascent);
                    }
                }
            }

            canvas.Restore();
        }

        // ================================================================
        //  Title, X-label, and global Y-label rendering
        // ================================================================

        public struct LabelHitRects
        {
            public SKRect Title;
            public SKRect XLabel;
            public SKRect YLabel;
            public SKRect Y2Label;
            public SKRect Y3Label;
            public SKRect Y4Label;
            public SKRect X2Label;
        }

        // ================================================================
        //  The Y axes side by side, and the axes beyond X, Y and Y2
        // ================================================================

        /// <summary>
        /// Where one Y axis of a rectangular plot stands: its line, the innermost edge of its label columns, and how far
        /// out it reaches. <see cref="Axis"/> is null for Y and Y2, whose line is the plot box's own edge.
        /// </summary>
        public readonly record struct YAxisLayout(
            YAxisId Id, bool Right, ExtraAxis? Axis, float Spine, float Anchor, float Outer, int Columns, float ColumnWidth)
        {
            public float ColumnCentre(int column) => Right ? Anchor + ColumnWidth * (column + 0.5f) : Anchor - ColumnWidth * (column + 0.5f);
        }

        /// <summary>
        /// Every Y axis shown, innermost first on each side: Y then Y3 leftward, Y2 then Y4 rightward. The one arrangement
        /// the drawing, the hit tests and the card's width all read.
        /// </summary>
        public static IReadOnlyList<YAxisLayout> LayoutYAxes(Plot plot, float vpLeft, float vpRight, float lw)
        {
            var axes = plot.Axes;
            using var tickFont = new SKFont(SkiaFonts.PlexRegular, (float)(axes.FontSizeTicks * lw));
            float sw = (float)(axes.FontSizeTicks * 0.9f * lw) * 1.5f, pad = DescriptionStripPad * lw;
            var (leftAnchor, rightAnchor) = ComputeYLabelAnchors(tickFont, axes, vpLeft, vpRight, lw);
            var all = new List<YAxisLayout>(4);

            float Add(YAxisId id, bool right, ExtraAxis? axis, float spine, float anchor)
            {
                int   columns = plot.LabelColumns(id);
                float outer   = right ? (columns > 0 ? anchor + sw * columns : anchor - pad)
                                      : (columns > 0 ? anchor - sw * columns : anchor + pad);
                all.Add(new YAxisLayout(id, right, axis, spine, anchor, outer, columns, sw));
                return outer;
            }

            float left = Add(YAxisId.Y, false, null, vpLeft, leftAnchor);
            if (axes.Y3.Show)
            {
                float spine = left - OuterAxisGap * lw;
                Add(YAxisId.Y3, false, axes.Y3, spine, spine - lw * 4f - ExtraTickWidth(tickFont, axes, axes.Y3) - pad);
            }
            float right = axes.ShowSecondary ? Add(YAxisId.Y2, true, null, vpRight, rightAnchor) : vpRight;
            if (axes.Y4.Show)
            {
                float spine = right + OuterAxisGap * lw;
                Add(YAxisId.Y4, true, axes.Y4, spine, spine + lw * 4f + ExtraTickWidth(tickFont, axes, axes.Y4) + pad);
            }
            return all;
        }

        /// <summary>The space between an axis's labels and the outer axis's line, in line widths; its ticks point into it.</summary>
        private const float OuterAxisGap = 6f;

        /// <summary>What an axis's line, numbers and typed label are drawn in: its own colour, else the plot's text.</summary>
        private static SKColor AxisInk(Plot plot, AxisId id, RenderTheme theme) => OwnInk(plot, id, theme) ?? theme.TextColor;

        /// <summary>The colour of an axis that is not in the plot's own (<see cref="Plot.AxisColor"/>), as this theme draws
        /// it.</summary>
        private static SKColor? OwnInk(Plot plot, AxisId id, RenderTheme theme)
            => plot.AxisColor(id) is { } c ? theme.ToSKColor(c) : null;

        private static AxisId IdOf(YAxisId id) => Enum.Parse<AxisId>(id.ToString());

        private static List<(double At, string Text)> ExtraNumbers(Axes axes, ExtraAxis axis)
        {
            var (ticks, step) = axes.ExtraTicks(axis);
            int group  = EngineeringFormat.GroupFor(EngineeringFormat.AxisMagnitude(axis.Min, axis.Max));
            int digits = step > 0 ? EngineeringFormat.DigitsToResolve(axis.Min, axis.Max, step, group, axes.NumDigitsXAxis)
                                  : axes.NumDigitsXAxis;
            return ticks.Select(t => (t, EngineeringFormat.Tick(step > 0 ? EngineeringFormat.SnapNearZero(t, step) : t, group, digits)))
                        .ToList();
        }

        private static float ExtraTickWidth(SKFont font, Axes axes, ExtraAxis axis)
            => ExtraNumbers(axes, axis).Select(n => font.MeasureText(n.Text)).DefaultIfEmpty(0f).Max();

        /// <summary>The bottom of what X's own numbers and label have under the plot box: above X2 when it is there, and
        /// above a legend that is below the plot.</summary>
        private static float XLabelFloor(Plot plot, (double W, double H) canvasSize)
            => (float)(canvasSize.H * (1 - plot.BottomAxisBand) - LegendRenderer.BelowBandPx(plot, canvasSize));

        /// <summary>Where X2's line is: the plot box's top edge, or under X's label. With nothing on X there is no label to
        /// be under, and it is the box's bottom edge.</summary>
        private static float X2Spine(Plot plot, (double W, double H) canvasSize, float vpTop, float vpBottom, float lw)
            => !plot.Axes.X2AtBottom ? vpTop
             : plot.Axes.XUnused     ? vpBottom
                                     : XLabelFloor(plot, canvasSize) - 2f * lw;

        /// <summary>Where X2's label starts: centred on X2's part of the box, and kept on the canvas.</summary>
        private static float X2LabelLeft(TransformSet tf, float width, float canvasWidth)
            => Math.Max(0f, Math.Min(tf.ClipFor(new AxisSlot(YAxisId.Y, X2: true)).MidX - width / 2f, canvasWidth - width));

        /// <summary>The baseline of X2's label, outside its numbers.</summary>
        private static float X2LabelBaseline(Plot plot, (double W, double H) canvasSize, float vpTop, float vpBottom, float lw)
        {
            float spine = X2Spine(plot, canvasSize, vpTop, vpBottom, lw), size = (float)plot.Axes.FontSizeTicks * lw;
            return plot.Axes.X2AtBottom ? spine + size * 2.75f : spine - lw * 3f - size * 1.3f;
        }

        /// <summary>
        /// Y3, Y4 and X2: each one's line, ticks and numbers. No grid lines — the grid is the plot's own axes'. Their labels
        /// are drawn with the others (<see cref="DrawTitleAndLabels"/>).
        /// </summary>
        public static void DrawExtraAxes(SKCanvas canvas, (double W, double H) canvasSize, Plot plot, TransformSet tf,
                                         PlotDetail detail, RenderTheme theme)
        {
            var axes = plot.Axes;
            if (!axes.Y3.Show && !axes.Y4.Show && !axes.X2.Show) return;
            var (minorTicks, majorTicks, labels) = detail.Properties();

            float lw  = LineWidth(canvasSize);
            var   box = PlotRenderer.ViewportClipRect(tf.Viewport, canvasSize);
            var (font, paint) = MakeTextObjects(axes.FontSizeTicks, lw, theme);
            using var _f = font;
            using var _p = paint;

            foreach (var side in LayoutYAxes(plot, box.Left, box.Right, lw))
            {
                if (side.Axis is not { } axis) continue;
                paint.Color = AxisInk(plot, IdOf(side.Id), theme);
                using var line = StrokePaint(paint.Color, 2f * (float)axes.GridThicknessFactor * lw);
                using var tick = StrokePaint(paint.Color, (float)axes.TickThicknessFactor * lw);
                canvas.DrawLine(side.Spine, box.Top, side.Spine, box.Bottom, line);
                if (!majorTicks) continue;
                using var minor = StrokePaint(paint.Color, (float)axes.TickThicknessFactor * lw / 2f);
                if (minorTicks)
                    foreach (double at in axes.ExtraMinorTicks(axis))
                    {
                        float y = tf.ToCanvas(0, at, new AxisSlot(side.Id)).Y;
                        canvas.DrawLine(side.Spine, y, side.Spine + (side.Right ? -1.5f : 1.5f) * lw, y, minor);
                    }
                foreach (var (at, text) in ExtraNumbers(axes, axis))
                {
                    float y = tf.ToCanvas(0, at, new AxisSlot(side.Id)).Y;
                    canvas.DrawLine(side.Spine, y, side.Spine + (side.Right ? -3f : 3f) * lw, y, tick);
                    if (!labels) continue;
                    float x = side.Right ? side.Spine + lw * 4f : side.Spine - lw * 4f - font.MeasureText(text);
                    canvas.DrawText(text, x, y + font.Size * 0.35f, SKTextAlign.Left, font, paint);
                }
            }

            if (!axes.X2.Show) return;
            paint.Color = AxisInk(plot, AxisId.X2, theme);
            using var spine     = StrokePaint(paint.Color, 2f * (float)axes.GridThicknessFactor * lw);
            using var majorTick = StrokePaint(paint.Color, (float)axes.TickThicknessFactor * lw);
            using var minorTick = StrokePaint(paint.Color, (float)axes.TickThicknessFactor * lw / 2f);
            float at0 = X2Spine(plot, canvasSize, box.Top, box.Bottom, lw);
            var part = tf.ClipFor(new AxisSlot(YAxisId.Y, X2: true));
            canvas.DrawLine(part.Left, at0, part.Right, at0, spine);
            if (!majorTicks) return;
            // Into the plot box from the top; from under X, up toward it.
            float length  = axes.X2AtBottom ? -3f * lw : (float)axes.Ticksize * box.Height;
            float number  = axes.X2AtBottom ? at0 + font.Size * 1.4f : at0 - lw * 3f;
            float clearOf = float.NegativeInfinity;
            if (minorTicks)
                foreach (double at in axes.ExtraMinorTicks(axes.X2))
                {
                    float x = tf.ToCanvas(at, axes.Window.Top, new AxisSlot(YAxisId.Y, X2: true)).X;
                    canvas.DrawLine(x, at0, x, at0 + length / 2f, minorTick);
                }
            foreach (var (at, text) in ExtraNumbers(axes, axes.X2))
            {
                float x = tf.ToCanvas(at, axes.Window.Top, new AxisSlot(YAxisId.Y, X2: true)).X;
                canvas.DrawLine(x, at0, x, at0 + length, majorTick);
                float w = font.MeasureText(text);
                if (!labels || x - w / 2f < clearOf) continue;
                canvas.DrawText(text, x - w / 2f, number, SKTextAlign.Left, font, paint);
                clearOf = x + w / 2f + lw * 2f;
            }
        }

        /// <summary>
        /// The extra axis whose numbers a canvas point is over: what a drag or the wheel there moves by itself. Null over
        /// the plot box and the other axes.
        /// </summary>
        public static ExtraAxis? HitTestExtraAxis(Plot plot, TransformSet tf, float x, float y)
        {
            var axes = plot.Axes;
            if (plot.PlotType != PlotType.Rect || !axes.Y3.Show && !axes.Y4.Show && !axes.X2.Show) return null;
            float lw  = LineWidth(tf.CanvasSize);
            var   box = PlotRenderer.ViewportClipRect(tf.Viewport, tf.CanvasSize);
            if (y >= box.Top && y <= box.Bottom)
                foreach (var side in LayoutYAxes(plot, box.Left, box.Right, lw))
                    if (side.Axis is { } axis && x >= Math.Min(side.Spine, side.Outer) - lw && x <= Math.Max(side.Spine, side.Outer) + lw)
                        return axis;
            var part = tf.ClipFor(new AxisSlot(YAxisId.Y, X2: true));
            if (!axes.X2.Show || x < part.Left || x > part.Right) return null;
            float spine = X2Spine(plot, tf.CanvasSize, box.Top, box.Bottom, lw), band = (float)(0.10 * tf.CanvasSize.H);
            return axes.X2AtBottom ? y > spine - 3f * lw && y < spine + band ? axes.X2 : null
                                   : y < spine && y > spine - band ? axes.X2 : null;
        }

        /// <summary>Where X2's grips are: the ends of its line, and its middle when there is room to move it. Null without
        /// an X2.</summary>
        public static (SKPoint Left, SKPoint? Move, SKPoint Right)? X2Grips(Plot plot, TransformSet tf)
        {
            if (plot.PlotType != PlotType.Rect || !plot.Axes.X2.Show) return null;
            var   box  = PlotRenderer.ViewportClipRect(tf.Viewport, tf.CanvasSize);
            var   part = tf.ClipFor(new AxisSlot(YAxisId.Y, X2: true));
            float y    = X2Spine(plot, tf.CanvasSize, box.Top, box.Bottom, LineWidth(tf.CanvasSize));
            return (new SKPoint(part.Left, y), tf.X2Part is null ? null : new SKPoint(part.MidX, y), new SKPoint(part.Right, y));
        }

        /// <summary>The grip of X2 under a canvas point.</summary>
        public static X2Grip HitTestX2Grip(Plot plot, TransformSet tf, float x, float y, float reach = 9f)
        {
            if (X2Grips(plot, tf) is not { } g || Math.Abs(y - g.Left.Y) > reach) return X2Grip.None;
            float left = Math.Abs(x - g.Left.X), right = Math.Abs(x - g.Right.X);
            if (Math.Min(left, right) <= reach) return left <= right ? X2Grip.Left : X2Grip.Right;
            return g.Move is { } m && Math.Abs(x - m.X) <= 1.5f * reach ? X2Grip.Move : X2Grip.None;
        }

        /// <summary>The margin a title is centred in: everything above the axes but a reserved band (Plot.TopBandPx), which
        /// sits between the title and the axes.</summary>
        private static float TitleMargin(Plot plot, float vpTop, (double W, double H) canvasSize) =>
            plot.PlotType == PlotType.Rect ? Math.Max(0f, vpTop - (float)(plot.TopBandPx + plot.TopAxisBand * canvasSize.H))
            // A Smith chart's rim rings sit above the disc; the title is centred above them (zero without rings).
          : vpTop - (float)(SmithChartPaper.RingMargin(plot) * Math.Min(canvasSize.W, canvasSize.H));

        /// <summary>True when <paramref name="plot"/>'s title is the first row of its top band (Plot.TitleInTopBand).</summary>
        private static bool TitleInBand(Plot plot) => plot.TitleInTopBand && plot.PlotType == PlotType.Rect && plot.TopBandPx > 0;

        /// <summary>The canvas pixels a title in the top band takes (Plot.TitleInTopBand), its padding included; zero
        /// otherwise. The band's owner places its own content below this row.</summary>
        public static float TitleRowPx(Plot plot, (double W, double H) canvasSize) =>
            TitleInBand(plot) ? (float)(plot.TitleFontSize * LineWidth(canvasSize) * 1.6) : 0f;

        /// <summary>The X label rows as drawn: one, or one per trace when their X quantities differ, with what a log axis
        /// cannot place said on the last.</summary>
        private static List<string> BottomLabelRows(Plot plot)
        {
            var rows = plot.XLabelsDiffer ? plot.XLabelTraces.Select(plot.XLabelFor).ToList() : [plot.XLabel];
            // A log left Y's dropped points are said on the same row: no other row fits (discussion #52).
            if (rows.Count > 0) rows[^1] = JoinRow(rows[^1], plot.LogXHiddenPointNote, plot.LogYHiddenPointNote);
            return rows;
        }

        private static string X2LabelRow(Plot plot) => JoinRow(plot.X2Label, plot.LogX2HiddenPointNote);

        private static string JoinRow(params string?[] parts) => string.Join("   ", parts.Where(p => !string.IsNullOrEmpty(p)));

        public static LabelHitRects DrawTitleAndAxisLabels(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Plot                 plot,
            TransformSet         tf,
            RenderTheme          theme,
            Func<Trace, string?>? aliasFor = null,
            bool? alwaysShowSource = null)
        {
            float lw = LineWidth(canvasSize);
            var (font, paint) = MakeTextObjects(plot.TitleFontSize, lw, theme);
            using var _f = font;
            using var _p = paint;
            if (plot.CustomTitleBold) font.Typeface = SkiaFonts.PlexBold;

            // Per-glyph DejaVu fallback, for the same reason the markers and the Table already have
            // one: IBM Plex does not cover every code point circuitRF's own strings are built from,
            // and Skia draws a missing glyph as a NOTDEF box rather than substituting anything.
            // The one that reached a plot was the group separator U+25B8 "▸" — a probe pair is
            // named "WSProbe GATE→DRAIN ▸ block", and dropped into a Y-axis label it rendered as a
            // rectangle (owner, 2026-09-08). Measured rather than assumed: of the characters these
            // labels can carry, Plex lacks U+25B8, U+2220 and U+2225 and has U+2192, so the arrow
            // was never the problem and the triangle beside it always was.
            using var titleFallback = new SKFont(
                plot.CustomTitleBold ? SkiaFonts.DejaVuBold : SkiaFonts.DejaVuRegular, font.Size);

            float w  = (float)canvasSize.W;
            float h  = (float)canvasSize.H;

            float vpLeft    = (float)(tf.Viewport.X                        * w);
            float vpTop     = (float)(tf.Viewport.Y                        * h);
            float vpRight   = (float)((tf.Viewport.X + tf.Viewport.Width)  * w);
            float vpBottom  = (float)((tf.Viewport.Y + tf.Viewport.Height) * h);
            float vpCenterX = (vpLeft + vpRight) / 2f;
            float vpCenterY = (vpTop  + vpBottom) / 2f;
            // The X label is centred in the margin ABOVE a Below legend's band (R-dfr26-6-2).
            float xh        = XLabelFloor(plot, canvasSize);

            var rects = new LabelHitRects();

            string title = plot.Title;
            if (!string.IsNullOrEmpty(title))
            {
                // Shrink-to-fit: a long title (e.g. "Pout (dBm) at Constant Eff=…") can be wider
                // than the control. Since the PlotControl now clips to its bounds, scale the title
                // font down so the full text fits within the canvas width instead of being clipped.
                // Centred over the axes, which sit right of the canvas's centre by the Y labels' margin, the title
                // has the room on its NARROWER side twice over; sizing it to the whole canvas ran its tail off the
                // right edge. (A title drawn in the top band starts at the axes' left edge instead.)
                float side    = 2f * lw;                     // small side margin
                float avail   = TitleInBand(plot)
                    ? w - side - vpLeft
                    : 2f * Math.Min(vpCenterX - side, w - side - vpCenterX);
                float titleW  = RendererText.MeasureTextWithFallback(title, font, titleFallback);
                float titleSz = font.Size;
                if (titleW > avail && titleW > 0f)
                {
                    titleSz = Math.Max(font.Size * (avail / titleW), font.Size * 0.5f);
                    font.Size = titleSz;
                    titleFallback.Size = titleSz;      // the two must stay the same size to measure as one
                }
                float tw = RendererText.MeasureTextWithFallback(title, font, titleFallback);
                float tx = vpCenterX - tw / 2f;
                float ty = TitleMargin(plot, vpTop, canvasSize) / 2f + font.Size * 0.35f;
                if (TitleInBand(plot))
                {
                    // The band's first row, over the axes' left edge (the band is above the axes by its own height).
                    float row = TitleRowPx(plot, canvasSize);
                    float bandTop = vpTop - (float)(plot.TopBandPx + plot.TopAxisBand * canvasSize.H) - row;
                    tx = vpLeft;
                    ty = Math.Max(0f, bandTop) + row / 2f + font.Size * 0.35f;
                }
                // Only a title still too wide at the shrink's half-size floor reaches here off the canvas; it is kept
                // on it rather than centred.
                tx = Math.Clamp(tx, side, Math.Max(side, w - side - tw));
                RendererText.DrawLeftTextWithFallback(canvas, title, tx, ty, font, titleFallback, paint);
                rects.Title = new SKRect(tx, ty - font.Size, tx + tw, ty + font.Size * 0.5f);
            }

            // X label(s). One centred label when every trace shares an X quantity (the case that
            // has always existed); ONE ROW PER TRACE, in the trace's own colour, when they do not —
            // the mirror of how the Y labels have always been drawn, and what makes a "plot versus"
            // plot readable when two traces have different X quantities.
            using (var xFont = new SKFont(SkiaFonts.PlexRegular,
                       (float)(plot.Axes.FontSizeTicks * 0.9f * lw)))
            using (var xFallback = new SKFont(SkiaFonts.DejaVuRegular, xFont.Size))
            {
                float rowH = xFont.Size * 1.25f;

                // A log X axis cannot place a point at or below zero, and a DC point is legal and
                // ordinary — so the count of what it dropped is drawn ON THE SAME ROW as the X
                // label. Its own row was measured and does not fit: at the default 792×612 page the
                // bottom margin is 43 pt and the label's baseline already sits 27 pt into it, so a
                // second row lands off the page. The same line is also the right PLACE for it — the
                // note is about the axis the label names.
                var xRows = BottomLabelRows(plot);

                if (plot.XLabelsDiffer)
                {
                    var xTraces = plot.XLabelTraces;
                    float top = vpBottom + (xh - vpBottom) / 2f
                              - rowH * (xTraces.Count - 1) / 2f + xFont.Size * 0.35f;
                    for (int i = 0; i < xTraces.Count; i++)
                    {
                        string lbl = xRows[i];
                        if (string.IsNullOrEmpty(lbl)) continue;
                        float tw = RendererText.MeasureTextWithFallback(lbl, xFont, xFallback);
                        float tx = vpCenterX - tw / 2f;
                        float ty = top + rowH * i;
                        paint.Color = theme.ToSKColor(xTraces[i].Properties.LineColor);
                        RendererText.DrawLeftTextWithFallback(canvas, lbl, tx, ty, xFont, xFallback, paint);
                        if (i == 0)
                            rects.XLabel = new SKRect(tx, ty - xFont.Size, tx + tw,
                                                      ty + rowH * (xTraces.Count - 1) + xFont.Size * 0.5f);
                    }
                    paint.Color = theme.TextColor;
                }
                else
                {
                    string xLabel = xRows[0];
                    if (!string.IsNullOrEmpty(xLabel))
                    {
                        float tw = RendererText.MeasureTextWithFallback(xLabel, xFont, xFallback);
                        float tx = vpCenterX - tw / 2f;
                        float ty = vpBottom + (xh - vpBottom) / 2f + xFont.Size * 0.35f;
                        paint.Color = AxisInk(plot, AxisId.X, theme);
                        RendererText.DrawLeftTextWithFallback(canvas, xLabel, tx, ty, xFont, xFallback, paint);
                        rects.XLabel = new SKRect(tx, ty - xFont.Size, tx + tw, ty + xFont.Size * 0.5f);
                    }
                }
            }

            {
                using var yFont     = new SKFont(SkiaFonts.PlexRegular, (float)(plot.Axes.FontSizeTicks * 0.9f * lw));
                using var yFallback = new SKFont(SkiaFonts.DejaVuRegular, yFont.Size);
                using var yPaint = new SKPaint { IsAntialias = true };
                float sw     = yFont.Size * 1.5f;
                float maxLen = h - 12f;

                void DrawAt(string text, SKColor color, float cx, bool rotRight)
                {
                    if (cx < 0f || cx > w) return;
                    string s = text;
                    while (s.Length > 1 && RendererText.MeasureTextWithFallback(s, yFont, yFallback) > maxLen)
                        s = s[..^1];
                    if (s.Length < text.Length) s = "…" + s.TrimStart();
                    yPaint.Color = color;
                    float tw = RendererText.MeasureTextWithFallback(s, yFont, yFallback);
                    canvas.Save();
                    canvas.Translate(cx, vpCenterY);
                    canvas.RotateDegrees(rotRight ? 90f : -90f);
                    RendererText.DrawLeftTextWithFallback(
                        canvas, s, -tw / 2f, yFont.Size * 0.35f, yFont, yFallback, yPaint);
                    canvas.Restore();
                }

                var (leftAnchor, rightAnchor) =
                    ComputeYLabelAnchors(plot.Axes, vpLeft, vpRight, lw);

                // Compute per-plot minimal labels (same policy as the label-strip controls, and now
                // the same alias resolver too — this Rect Y-axis margin label used to fall back to
                // the raw file-stem heuristic regardless of any alias the user set, since no
                // resolver was ever threaded down to this renderer).
                // Supplied by the caller, which is the layer that can see the LIBRARY (this
                // renderer cannot). Falls back to the setting alone only when no caller supplied
                // it — reading just the setting here is what dropped the "multiple sources
                // loaded" half of the convention for the Rect Y-axis labels.
                bool alwaysSource = alwaysShowSource
                                    ?? AppSettings.Current.AlwaysDisplayDataSourcePrefix;
                var  allLabels    = TraceLabeler.ComputeMinimalLabels(plot.Traces, alwaysSource, aliasFor);
                var  labelLookup  = new Dictionary<Trace, string>();
                for (int i = 0; i < plot.Traces.Count; i++)
                    labelLookup[plot.Traces[i]] = allLabels[i];

                // Reference X-axis = the cube X-axis of the first trace on the same X axis. Cube traces whose X-axis
                // name differs are softly flagged "dimension mismatch" but still attempt to render.
                // A synthesised drive-up compares as the drive axis it stands for (brief-ddl-3): beside a measured read of
                // the same loadpull it is the same X, not a mismatch.
                string? RefX(bool second) => plot.Traces.FirstOrDefault(t => t.OnX2 == second) is { IsCubeBound: true } first
                    ? first.ComparableXAxisName
                    : null;
                string? refX = RefX(false), refX2 = RefX(true);

                string LabelFor(Trace t)
                {
                    string networkFallback = labelLookup.GetValueOrDefault(t, t.ShortDescription);
                    // Suppressed when the plot draws a per-trace X label row: the rows already state
                    // each trace's X quantity, so repeating "dimension mismatch" on every Y label is
                    // noise on exactly the plots ("Gain vs Pout" beside "Gain vs Pin") where the
                    // difference is deliberate.
                    string? refCubeXAxis = t.OnX2 ? refX2 : refX;
                    bool mismatch = t.IsCubeBound
                                    && refCubeXAxis != null
                                    && !plot.XLabelsDiffer
                                    && !string.Equals(t.ComparableXAxisName, refCubeXAxis, StringComparison.Ordinal);
                    // A trace hidden by a control keeps its label, said to be hidden, as its legend row does (brief-ddl-6).
                    string label = t.RectYLabel(networkFallback, mismatch);
                    return t.IsHidden ? label + " (hidden)" : label;
                }

                string yLabel = plot.YLabel;
                if (!string.IsNullOrEmpty(yLabel))
                {
                    float cx = leftAnchor - sw * 0.5f;
                    DrawAt(yLabel, AxisInk(plot, AxisId.Y, theme), cx, false);
                    rects.YLabel = new SKRect(cx - sw * 0.5f, vpTop, leftAnchor, vpBottom);
                }
                else if (!plot.CustomYLabelOn)
                {
                    var leftTraces = plot.LeftAxisTraces;
                    int col = 0;
                    for (int i = 0; i < leftTraces.Count; i++)
                    {
                        if (leftTraces[i].IsContourTrace) continue;
                        float cx = leftAnchor - sw * (col + 0.5f);
                        DrawAt(LabelFor(leftTraces[i]),
                               theme.ToSKColor(leftTraces[i].Properties.LineColor),
                               cx, false);
                        col++;
                    }
                }

                string y2Label = plot.Y2Label;
                if (!string.IsNullOrEmpty(y2Label) && plot.Axes.ShowSecondary)
                {
                    float cx = rightAnchor + sw * 0.5f;
                    DrawAt(y2Label, AxisInk(plot, AxisId.Y2, theme), cx, true);
                    rects.Y2Label = new SKRect(rightAnchor, vpTop, cx + sw * 0.5f, vpBottom);
                }
                else if (plot.Axes.ShowSecondary && !plot.CustomY2LabelOn)
                {
                    var rightTraces = plot.RightAxisTraces;
                    int col2 = 0;
                    for (int i = 0; i < rightTraces.Count; i++)
                    {
                        if (rightTraces[i].IsContourTrace) continue;
                        float cx = rightAnchor + sw * (col2 + 0.5f);
                        DrawAt(LabelFor(rightTraces[i]),
                               theme.ToSKColor(rightTraces[i].Properties.LineColor),
                               cx, true);
                        col2++;
                    }
                }

                foreach (var side in LayoutYAxes(plot, vpLeft, vpRight, lw))
                {
                    if (side.Axis is not { } axis) continue;
                    var hit = new SKRect(Math.Min(side.Anchor, side.Outer), vpTop, Math.Max(side.Anchor, side.Outer), vpBottom);
                    if (!string.IsNullOrEmpty(axis.CustomLabel))
                    {
                        DrawAt(axis.CustomLabel, AxisInk(plot, IdOf(side.Id), theme), side.ColumnCentre(0), side.Right);
                        if (side.Right) rects.Y4Label = hit; else rects.Y3Label = hit;
                    }
                    else if (!axis.LabelOn)
                    {
                        int c = 0;
                        foreach (var t in plot.TracesOn(side.Id))
                            if (!t.IsContourTrace)
                                DrawAt(LabelFor(t), theme.ToSKColor(t.Properties.LineColor), side.ColumnCentre(c++), side.Right);
                    }
                }

                string x2Label = X2LabelRow(plot);
                if (plot.Axes.X2.Show && x2Label.Length > 0)
                {
                    using var x2Paint = new SKPaint { IsAntialias = true, Color = AxisInk(plot, AxisId.X2, theme) };
                    float tw = RendererText.MeasureTextWithFallback(x2Label, yFont, yFallback);
                    float ty = X2LabelBaseline(plot, canvasSize, vpTop, vpBottom, lw);
                    float tx = X2LabelLeft(tf, tw, w);
                    RendererText.DrawLeftTextWithFallback(canvas, x2Label, tx, ty, yFont, yFallback, x2Paint);
                    rects.X2Label = new SKRect(tx, ty - yFont.Size, tx + tw, ty + yFont.Size * 0.5f);
                }
            }

            return rects;
        }

        public static void DrawComplexXLabels(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Plot                 plot,
            TransformSet         tf,
            RenderTheme          theme)
        {
            float lw = LineWidth(canvasSize);
            float w  = (float)canvasSize.W;
            float h  = (float)canvasSize.H;

            float vpTop     = (float)(tf.Viewport.Y * h);
            float vpBottom  = (float)((tf.Viewport.Y + tf.Viewport.Height) * h);
            float vpCenterX = (float)((tf.Viewport.X + tf.Viewport.Width / 2.0) * w);

            string title = plot.Title;
            float titleRoom = TitleMargin(plot, vpTop, canvasSize);   // above a Smith chart's rings, if any
            if (!string.IsNullOrEmpty(title) && titleRoom > 4f)
            {
                float titleSz = (float)(plot.TitleFontSize * lw);
                using var tf2 = new SKFont(SkiaFonts.PlexRegular, titleSz);
                using var tp2 = new SKPaint { Color = theme.TextColor, IsAntialias = true };
                // Shrink-to-fit so a long contour title ("X at Constant Y=…") fits the control
                // width rather than being clipped at the now-bounded edges.
                float availT = w - 4f * lw;
                float measT  = tf2.MeasureText(title);
                if (measT > availT && measT > 0f)
                    tf2.Size = Math.Max(titleSz * (availT / measT), titleSz * 0.5f);
                float tw2 = tf2.MeasureText(title);
                canvas.DrawText(title, vpCenterX - tw2 / 2f,
                    titleRoom / 2f + tf2.Size * 0.35f, SKTextAlign.Left, tf2, tp2);
            }

            // ── ANT-7 §4 — a pattern plot states what it is, and the freq row is not what it is ──
            //
            //  The per-trace row below reads Min/MaxFreq, which for a CUBE-bound trace is simply the
            //  first and last value of its X axis — on a pattern that is the θ range, so the row read
            //  "freq (0 to 90 GHz)". These lines replace it: whether the radius is normalised or
            //  absolute and what its reference is, and what the θ span means. The cut, the port and
            //  the frequency are the trace's own pinned axes and are already in its label strip.
            //
            // THE BRANCH IS TAKEN ON THE PLOT, NOT ON THERE BEING A LINE. Since 2026-09-11 the only
            // line is the angle axis, and a trace that resolved no angle (a dB-radial polar plot
            // whose X is a frequency — the trace refuses to draw) produces none. Falling through
            // would then reach the per-trace row this branch exists to replace, and print exactly
            // the "freq (0 to 90 GHz)" the note above is about.
            if (plot.IsPolarPattern)
            {
                var captions = PatternCaption.Lines(plot);
                float capSize = (float)(plot.Axes.FontSizeLabel * lw);
                if (capSize < 4f) return;
                float capLineH = capSize * 1.2f;

                using var capFont  = new SKFont(SkiaFonts.PlexRegular, capSize);
                using var capPaint = new SKPaint { Color = theme.TextColor, IsAntialias = true };

                // Below the BEARINGS, not merely below the ring — see PolarBearingDropPx.
                float capTop = vpBottom + PolarBearingDropPx(plot, lw);

                for (int i = 0; i < captions.Count; i++)
                {
                    float cy = capTop + capLineH * (i + 0.8f) + 2f * lw;
                    if (cy > h) break;

                    // Shrink-to-fit rather than clip — a label cut in half is worse than a small one.
                    capFont.Size = capSize;
                    float avail  = w - 4f * lw;
                    float meas   = capFont.MeasureText(captions[i]);
                    if (meas > avail && meas > 0f)
                        capFont.Size = Math.Max(capSize * (avail / meas), capSize * 0.5f);

                    float cw = capFont.MeasureText(captions[i]);
                    canvas.DrawText(captions[i], vpCenterX - cw / 2f, cy, SKTextAlign.Left, capFont, capPaint);
                }
                return;
            }

            var traces = plot.Traces;
            if (traces.Count == 0) return;

            bool hasCustomX = plot.CustomXLabelOn && !string.IsNullOrEmpty(plot.CustomXLabel);

            // Contour traces never emit freq X-labels, and neither does a trace its plot's HOST
            // derived (Trace.ExcludeFromAxisLabels — the Smith Chart tool's dozen). The same filter
            // is in PlotCanvasGeometry.BottomLabelExtraLogical, which sizes the canvas for these
            // rows; the two must agree or the chart carries a band of empty space under it.
            var nonContourTraces = traces.Where(t => !t.IsContourTrace && !t.ExcludeFromAxisLabels && t.HasFrequencyX)
                                         .ToList();
            if (!hasCustomX && nonContourTraces.Count == 0) return;

            bool multiTrace = nonContourTraces.Count > 1;
            int  drawCount  = hasCustomX ? 1 : nonContourTraces.Count;

            float fontSizePx = (float)(plot.Axes.FontSizeLabel * lw);
            if (fontSizePx < 4f) return;

            float lineH = fontSizePx * 1.2f;

            using var font  = new SKFont(SkiaFonts.PlexRegular, fontSizePx);
            using var paint = new SKPaint { IsAntialias = true };

            for (int i = 0; i < drawCount; i++)
            {
                string label;
                if (hasCustomX)
                {
                    label       = plot.CustomXLabel;
                    paint.Color = theme.TextColor;
                }
                else
                {
                    var    t   = nonContourTraces[i];
                    double min = t.MinFreq;
                    double max = t.MaxFreq;
                    if (!double.IsFinite(min) || !double.IsFinite(max)) continue;

                    double scale = plot.FreqUnits.Scale();
                    string sMin  = (scale * min).ToString("G4");
                    string sMax  = (scale * max).ToString("G4");
                    label       = Plot.FreqSpanLabel(sMin, sMax, plot.FreqUnits.Description());
                    paint.Color = multiTrace
                        ? theme.ToSKColor(nonContourTraces[i].Properties.LineColor)
                        : theme.TextColor;
                }

                // Below a Smith chart's rings and rulers (SmithChartPaper.BottomDropPx; zero without them).
                float ty = vpBottom + SmithChartPaper.BottomDropPx(plot, lw) + lineH * (i + 0.8f) + 2f * lw;
                if (ty > h) break;

                float tw = font.MeasureText(label);
                canvas.DrawText(label, vpCenterX - tw / 2f, ty,
                    SKTextAlign.Left, font, paint);
            }
        }

        public static LabelHitRects ComputeLabelHitRects(
            Plot plot, (double W, double H) canvasSize)
        {
            if (!plot.PlotType.IsRect()) return default;

            var tf = PlotRenderer.BuildTransforms(plot, canvasSize);
            float lw = LineWidth(canvasSize);

            float titleSzPx  = (float)(plot.TitleFontSize * lw);
            float xLabelSzPx = (float)(plot.Axes.FontSizeTicks  * 0.9 * lw);

            float w  = (float)canvasSize.W;
            float h  = (float)canvasSize.H;

            float vpLeft    = (float)(tf.Viewport.X                     * w);
            float vpTop     = (float)(tf.Viewport.Y                     * h);
            float vpRight   = (float)((tf.Viewport.X + tf.Viewport.Width)  * w);
            float vpBottom  = (float)((tf.Viewport.Y + tf.Viewport.Height) * h);
            float vpCenterX = (vpLeft + vpRight) / 2f;
            float vpCenterY = (vpTop  + vpBottom) / 2f;
            // The X label is centred in the margin ABOVE a Below legend's band (R-dfr26-6-2).
            float xh        = XLabelFloor(plot, canvasSize);

            var rects = new LabelHitRects();

            float ApproxWidth(string s, float sz) => s.Length * sz * 0.55f;

            if (!string.IsNullOrEmpty(plot.Title))
            {
                float tw = ApproxWidth(plot.Title, titleSzPx);
                float tx = vpCenterX - tw / 2f;
                float ty = TitleMargin(plot, vpTop, canvasSize) / 2f + titleSzPx * 0.35f;
                rects.Title = new SKRect(tx, ty - titleSzPx * 1.2f, tx + tw, ty + titleSzPx * 0.5f);
            }

            if (!string.IsNullOrEmpty(plot.XLabel))
            {
                float tw = ApproxWidth(plot.XLabel, xLabelSzPx);
                float tx = vpCenterX - tw / 2f;
                float ty = vpBottom + (xh - vpBottom) / 2f + xLabelSzPx * 0.35f;
                rects.XLabel = new SKRect(tx, ty - xLabelSzPx * 1.2f, tx + tw, ty + xLabelSzPx * 0.5f);
            }

            float yFontSz = (float)(plot.Axes.FontSizeTicks * 0.9f * lw);
            float ySw     = yFontSz * 1.5f;

            var (leftAnchorH, rightAnchorH) =
                ComputeYLabelAnchors(plot.Axes, vpLeft, vpRight, lw);

            if (!string.IsNullOrEmpty(plot.YLabel))
                rects.YLabel = new SKRect(leftAnchorH - ySw, vpTop, leftAnchorH, vpBottom);

            if (!string.IsNullOrEmpty(plot.Y2Label) && plot.Axes.ShowSecondary)
                rects.Y2Label = new SKRect(rightAnchorH, vpTop, rightAnchorH + ySw, vpBottom);

            foreach (var side in LayoutYAxes(plot, vpLeft, vpRight, lw))
            {
                if (side.Axis is not { CustomLabel.Length: > 0 }) continue;
                var r = new SKRect(Math.Min(side.Anchor, side.Outer), vpTop, Math.Max(side.Anchor, side.Outer), vpBottom);
                if (side.Right) rects.Y4Label = r; else rects.Y3Label = r;
            }
            if (plot.Axes.X2.Show && plot.X2Label is { Length: > 0 } x2)
            {
                float tw = ApproxWidth(x2, xLabelSzPx), ty = X2LabelBaseline(plot, canvasSize, vpTop, vpBottom, lw), tx = X2LabelLeft(tf, tw, w);
                rects.X2Label = new SKRect(tx, ty - xLabelSzPx * 1.2f, tx + tw, ty + xLabelSzPx * 0.5f);
            }

            return rects;
        }

        // ================================================================
        //  Private helpers
        // ================================================================

        private static void DrawBorder(
            SKCanvas canvas, Plot plot, TransformSet tf, float lw, RenderTheme theme)
        {
            var axes = plot.Axes;
            using var path = new SKPath();
            var bl = tf.PrimaryToCanvas(axes.Window.Left,  axes.Window.Top);
            var tl = tf.PrimaryToCanvas(axes.Window.Left,  axes.Window.Bottom);
            var tr = tf.PrimaryToCanvas(axes.Window.Right, axes.Window.Bottom);
            var br = tf.PrimaryToCanvas(axes.Window.Right, axes.Window.Top);

            path.MoveTo(bl); path.LineTo(tl);
            path.MoveTo(bl); path.LineTo(br);

            if (axes.ShowSecondary)
            {
                path.MoveTo(tl); path.LineTo(tr);
                path.MoveTo(tr); path.LineTo(br);
            }

            using var p = StrokePaint(theme.BorderColor, 2f * (float)axes.GridThicknessFactor * lw);
            canvas.DrawPath(path, p);

            void Side(AxisId id, SKPoint a, SKPoint b)
            {
                if (OwnInk(plot, id, theme) is not { } ink) return;
                p.Color = ink;
                canvas.DrawLine(a, b, p);
            }
            Side(AxisId.X, bl, br);
            Side(AxisId.Y, bl, tl);
            if (axes.ShowSecondary) Side(AxisId.Y2, br, tr);
        }

        public static float LineWidth((double W, double H) canvas) =>
            (float)(Math.Min(canvas.W, canvas.H) / 200.0);

        private static SKPaint StrokePaint(SKColor color, float width) =>
            new SKPaint
            {
                Color       = color,
                StrokeWidth = width,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeCap   = SKStrokeCap.Square
            };

        private static (SKFont Font, SKPaint Paint) MakeTextObjects(
            double fontSizeFactor, float lw, RenderTheme theme)
        {
            var font  = new SKFont(SkiaFonts.PlexRegular, (float)(fontSizeFactor * lw));
            var paint = new SKPaint { Color = theme.TextColor, IsAntialias = true };
            return (font, paint);
        }

        /// <summary>
        /// Width of the widest tick number ACTUALLY DRAWN on one Y axis — measured by walking the
        /// same tick set, applying the same format string, and applying the same near-zero
        /// normalisation that <see cref="DrawRectGrid"/>'s own tick-label loop uses, so the two can
        /// never disagree about how wide the number column is.
        ///
        /// **Measuring only the window endpoints (Top/Bottom) is NOT equivalent and was the bug**:
        /// tick labels are drawn at every major gridline, and an intermediate tick can format wider
        /// than both endpoints — e.g. an axis spanning -10…10 draws "-10" and "10" at its ends but
        /// also "-7.5" in between, which is wider than either. The anchor derived from it then sat
        /// too close to the axis and the rotated per-trace Y label overlapped the tick numbers.
        /// This affects BOTH axes symmetrically (left labels are right-aligned ending at the left
        /// anchor; right labels start at the right anchor), so both are computed the same way here.
        ///
        /// Falls back to the endpoint measurement only when the tick set yields nothing finite
        /// (degenerate axis), so the label can never end up flush against the axis.
        /// </summary>
        internal static float MaxYTickLabelWidth(SKFont font, Axes axes, bool secondary)
        {
            if (!secondary && axes.YUnused) return 0f;

            // MajorY is identical for minorTicks true/false (minor ticks populate separate lists),
            // so the cheaper call is safe and matches what the draw path lays out.
            var ticks  = axes.Ticks(minorTicks: false);
            int digits = secondary ? axes.NumDigitsRightY : axes.NumDigitsLeftY;

            // The SAME group, tick step and snap the draw loop uses. An SI prefix is a whole
            // character wide, so measuring without it puts the rotated axis label on top of the
            // numbers — which is the failure this method's own remarks were written about.
            var    window   = secondary ? axes.WindowSecondary : axes.Window;
            double tickStep = secondary ? axes.Y2Tick : axes.YTick;
            int    group    = EngineeringFormat.GroupFor(
                EngineeringFormat.AxisMagnitude(window.Top, window.Bottom));
            if (secondary || axes.YScale != AxisScale.Log)
                digits = EngineeringFormat.DigitsToResolve(window.Top, window.Bottom, tickStep, group, digits);

            float max = 0f;
            foreach (var (primary, secondaryValue) in ticks.MajorY)
            {
                // The padding NaNs Axes.Ticks appends to equalise the two lists' lengths are not drawn, each side guarding
                // its own.
                double raw = secondary ? secondaryValue : primary;
                if (!double.IsFinite(raw)) continue;

                double v = EngineeringFormat.SnapNearZero(raw, tickStep);
                max = Math.Max(max, font.MeasureText(EngineeringFormat.Tick(v, group, digits)));
            }
            if (max > 0f) return max;

            return Math.Max(font.MeasureText(EngineeringFormat.Tick(window.Top,    group, digits)),
                            font.MeasureText(EngineeringFormat.Tick(window.Bottom, group, digits)));
        }

        /// <summary>
        /// X anchors for the rotated per-trace Y-label columns: just outside the widest actual tick
        /// number on each side, plus <see cref="DescriptionStripPad"/>. Shared by the draw path and
        /// the hit-rect path — these were two hand-maintained copies of the same expression, which
        /// is exactly how a label and its own clickable region drift apart.
        /// </summary>
        /// <remarks>
        /// The <paramref name="tickFont"/> overload is the real implementation; the convenience
        /// overload below just supplies the tick font the renderer draws with. Taking the font as a
        /// parameter is also what makes this headlessly testable — <c>SkiaFonts.PlexRegular</c>
        /// cannot load without a live Avalonia platform (see src/Ui/CLAUDE.md), so a test passes
        /// <c>SKTypeface.Default</c> instead and still exercises the real geometry.
        /// </remarks>
        internal static (float Left, float Right) ComputeYLabelAnchors(
            SKFont tickFont, Axes axes, float vpLeft, float vpRight, float lw)
        {
            float leftTickW  = MaxYTickLabelWidth(tickFont, axes, secondary: false);
            float rightTickW = MaxYTickLabelWidth(tickFont, axes, secondary: true);
            return (vpLeft  - lw * 4f - leftTickW  - DescriptionStripPad * lw,
                    vpRight + lw * 4f + rightTickW + DescriptionStripPad * lw);
        }

        /// <summary>
        /// The horizontal reach of what a rectangular plot draws, in canvas pixels: from its outermost left Y label (or
        /// its tick numbers, with none) to its outermost right one — or, with no secondary axis, to the box's right edge —
        /// widened for the first and last X tick numbers, which are centred on their ticks, and for a title wider than
        /// that. What a carded plot's card and its selection outline wrap: the canvas keeps a fixed margin for labels
        /// that are often far narrower.
        /// </summary>
        public static (float Left, float Right) RectContentSpan(Plot plot, (double W, double H) canvasSize)
        {
            float w = (float)canvasSize.W, h = (float)canvasSize.H;
            if (w <= 0 || h <= 0) return (0, w);
            var tf    = PlotRenderer.BuildTransforms(plot, canvasSize);
            var axes  = plot.Axes;
            float lw  = LineWidth(canvasSize);
            float vpLeft  = (float)(tf.Viewport.X * w);
            float vpRight = (float)((tf.Viewport.X + tf.Viewport.Width) * w);

            using var tickFont = new SKFont(SkiaFonts.PlexRegular, (float)(axes.FontSizeTicks * lw));
            var   sides = LayoutYAxes(plot, vpLeft, vpRight, lw);
            float left  = sides.Where(a => !a.Right).Min(a => a.Outer);
            float right = sides.Where(a =>  a.Right).Select(a => a.Outer).DefaultIfEmpty(vpRight).Max();

            // The X tick numbers, centred on their ticks: the first and last reach past the box's edges.
            int xGroup  = EngineeringFormat.GroupFor(EngineeringFormat.AxisMagnitude(axes.Window.Left, axes.Window.Right));
            int xDigits = axes.XScale == AxisScale.Log ? axes.NumDigitsXAxis : EngineeringFormat.DigitsToResolve(
                axes.Window.Left, axes.Window.Right, axes.XTick, xGroup, axes.NumDigitsXAxis);
            foreach (var tx in axes.Ticks(minorTicks: false).MajorX)
            {
                if (axes.XUnused || !double.IsFinite(tx)) continue;
                double v = axes.XScale == AxisScale.Log ? tx : EngineeringFormat.SnapNearZero(tx, axes.XTick);
                float half = tickFont.MeasureText(EngineeringFormat.Tick(v, xGroup, xDigits)) / 2f;
                float at = tf.PrimaryToCanvas(tx, axes.Window.Top).X;
                left  = Math.Min(left, at - half);
                right = Math.Max(right, at + half);
            }

            if (axes.X2.Show)
                foreach (var (at2, text) in ExtraNumbers(axes, axes.X2))
                {
                    float half = tickFont.MeasureText(text) / 2f;
                    float at   = tf.ToCanvas(at2, axes.Window.Top, new AxisSlot(YAxisId.Y, X2: true)).X;
                    left  = Math.Min(left, at - half);
                    right = Math.Max(right, at + half);
                }

            // An X label wider than all of that, centred over the box.
            using var xFont     = new SKFont(SkiaFonts.PlexRegular, (float)(axes.FontSizeTicks * 0.9f * lw));
            using var xFallback = new SKFont(SkiaFonts.DejaVuRegular, xFont.Size);
            var rows = BottomLabelRows(plot);
            if (axes.X2.Show)
            {
                float width = RendererText.MeasureTextWithFallback(X2LabelRow(plot), xFont, xFallback);
                float start = X2LabelLeft(tf, width, (float)tf.CanvasSize.W);
                left  = Math.Min(left, start);
                right = Math.Max(right, start + width);
            }
            foreach (var row in rows.Where(t => !string.IsNullOrEmpty(t)))
            {
                float half = RendererText.MeasureTextWithFallback(row, xFont, xFallback) / 2f, centre = (vpLeft + vpRight) / 2f;
                left  = Math.Min(left, centre - half);
                right = Math.Max(right, centre + half);
            }

            // A title wider than all of that, centred over the box as it is drawn (it shrinks to the canvas first).
            if (!string.IsNullOrEmpty(plot.Title))
            {
                var hit = ComputeLabelHitRects(plot, canvasSize).Title;
                if (hit.Width > 0)
                {
                    left  = Math.Min(left, hit.Left);
                    right = Math.Max(right, hit.Right);
                }
            }
            return (Math.Max(0, left), Math.Min(w, right));
        }

        private static (float Left, float Right) ComputeYLabelAnchors(
            Axes axes, float vpLeft, float vpRight, float lw)
        {
            using var tickFont = new SKFont(SkiaFonts.PlexRegular, (float)(axes.FontSizeTicks * lw));
            return ComputeYLabelAnchors(tickFont, axes, vpLeft, vpRight, lw);
        }
    }
}

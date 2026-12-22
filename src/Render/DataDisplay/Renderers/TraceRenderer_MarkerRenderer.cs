// ================================================================
//  TraceRenderer.cs  —  Skia drawing for Trace objects
//
//  Ported from splotRF/src/Renderers/TraceRenderer_MarkerRenderer.cs —
//  namespace renamed to CircuitRF.Ui.DataDisplay; font seam retargeted
//  from SkiaFonts.Regular/Bold (DejaVu) to SkiaFonts.PlexRegular/PlexBold
//  (IBM Plex).
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay
{
    public static class TraceRenderer
    {
        public static void Draw(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Trace                trace,
            TransformSet         tf,
            RenderTheme          theme,
            bool                 stemMode = false)
        {
            float lw    = (float)(Math.Min(canvasSize.W, canvasSize.H) / 200.0);
            var   props = trace.Properties;

            // ---- Family trace (Phase 7.3b) ----
            // Every curve in the family shares the trace's single line color (no per-curve
            // stepping, no legend) — the family reads as one trace drawn N times — unless it is a pattern cut over
            // a sweep (Trace.LabelsFamilyCurves), whose curves a reader has to tell apart. Its point markers
            // are drawn on every curve too: a markers-only family is a scatter per sweep point (an
            // envelope run's memory cloud at each drive level, brief ENV-MEAS-3 §5).
            if (trace.IsFamily)
            {
                if (props.MarkerEnabled && !props.LineEnabled && !stemMode)
                {
                    foreach (var curve in trace.FamilyCurves) DrawPointMarkers(canvas, curve.Points, props, tf, trace.UseSecondaryAxis, lw, theme);
                    return;
                }
                if (!props.LineEnabled) return;
                float strokeW   = lw * (float)props.LineWidth;
                bool  useSecond = trace.UseSecondaryAxis;

                if (stemMode)
                {
                    using var stemPaint = BuildStemPaint(props, lw, strokeW, theme);
                    using var headPaint = BuildHeadPaint(props, theme);
                    foreach (var curve in trace.FamilyCurves)
                        foreach (var pt in curve.Points)
                        {
                            if (!tf.XIsPlottable(pt.X)) continue;
                            DrawStem(canvas, tf, pt.X, pt.Y, useSecond, lw, strokeW, stemPaint, headPaint);
                        }
                    return;
                }

                using var paint = new SKPaint
                {
                    Color       = theme.ToSKColor(props.LineColor, props.LineOpacity),
                    StrokeWidth = strokeW,
                    Style       = SKPaintStyle.Stroke,
                    IsAntialias = true,
                    StrokeCap   = SKStrokeCap.Round,
                    StrokeJoin  = SKStrokeJoin.Round
                };
                paint.PathEffect = LinePathEffect(trace.DrawnLineType, strokeW);
                bool coloured = trace.LabelsFamilyCurves;
                for (int k = 0; k < trace.FamilyCurves.Count; k++)
                {
                    var curve = trace.FamilyCurves[k];
                    if (coloured) paint.Color = theme.ToSKColor(trace.FamilyCurveColor(k), props.LineOpacity);
                    using var p = new SKPath();
                    if (curve.Points.Count > LargeTracePoints)
                    {
                        AppendLargePolyline(p, curve.Points, tf, useSecond);
                        canvas.DrawPath(p, paint);
                        continue;
                    }
                    var line = new ClippedPolyline(p, canvasSize);
                    foreach (var pt in curve.Points)
                    {
                        // A log X axis has no canvas position for X ≤ 0. The point is SKIPPED and
                        // the polyline BREAKS rather than being bridged, so the curve never claims a
                        // segment between a point that is drawn and one that is not; the count is
                        // reported on the X-axis label (Plot.LogXHiddenPointNote).
                        if (!tf.IsPlottable(pt.X, pt.Y, useSecond)) { line.Break(); continue; }
                        line.Add(tf.ToCanvas(pt.X, pt.Y, useSecond));
                    }
                    canvas.DrawPath(p, paint);
                }
                if (props.MarkerEnabled && !trace.IsStabilityCircle)
                    foreach (var curve in trace.FamilyCurves) DrawPointMarkers(canvas, curve.Points, props, tf, useSecond, lw, theme);
                return;
            }

            // ---- Stem plot (harmonic-index X-axis) ----
            if (stemMode && props.LineEnabled)
            {
                float     strokeW   = lw * (float)props.LineWidth;
                bool      useSecond = trace.UseSecondaryAxis;
                using var stemPaint = BuildStemPaint(props, lw, strokeW, theme);
                using var headPaint = BuildHeadPaint(props, theme);
                foreach (var pt in trace.Points)
                {
                    if (!tf.XIsPlottable(pt.X)) continue;
                    DrawStem(canvas, tf, pt.X, pt.Y, useSecond, lw, strokeW, stemPaint, headPaint);
                }
                // fall through to draw point markers as well if enabled
            }
            else if (props.LineEnabled)
            {
                // ---- Line / curve ----
                float strokeW = lw * (float)props.LineWidth;

                using var path  = BuildPath(trace, tf);
                using var paint = new SKPaint
                {
                    Color       = theme.ToSKColor(props.LineColor, props.LineOpacity),
                    StrokeWidth = strokeW,
                    Style       = SKPaintStyle.Stroke,
                    IsAntialias = true,
                    StrokeCap   = SKStrokeCap.Round,
                    StrokeJoin  = SKStrokeJoin.Round
                };

                paint.PathEffect = LinePathEffect(trace.DrawnLineType, strokeW);

                canvas.DrawPath(path, paint);

                // A line through ONE point is a MoveTo with nothing after it and draws nothing, so
                // a one-point trace (a single-carrier ACLR, a one-row sweep) vanished. Draw it as a
                // dot in the line's colour unless the trace already draws its own marker.
                if (!props.MarkerEnabled && !trace.IsStabilityCircle)
                {
                    int drawable = 0; SKPoint only = default;
                    foreach (var pt in trace.Points)
                    {
                        if (!tf.XIsPlottable(pt.X) || !float.IsFinite(pt.Y)) continue;
                        if (++drawable > 1) break;
                        only = tf.ToCanvas(pt.X, pt.Y, trace.UseSecondaryAxis);
                    }
                    if (drawable == 1)
                    {
                        // its own plain fill paint: a dash effect must never reach a bare primitive
                        using var dot = new SKPaint { Color = paint.Color, Style = SKPaintStyle.Fill, IsAntialias = true };
                        canvas.DrawCircle(only, Math.Max(strokeW * 2f, 3f * lw), dot);
                    }
                }
            }

            // ---- Point markers ----
            if (props.MarkerEnabled && !trace.IsStabilityCircle)
                DrawPointMarkers(canvas, trace.Points, props, tf, trace.UseSecondaryAxis, lw, theme);
        }

        /// <summary>The fill opacity of a stability circle's unstable side: enough to read, light enough to see the
        /// circles drawn over it.</summary>
        public const float UnstableShadeOpacity = 0.14f;

        /// <summary>The trace's line colour at <see cref="UnstableShadeOpacity"/>. Pure black is nudged one bit: an SVG canvas
        /// writes a black fill without its opacity, which would leave a solid black area.</summary>
        private static SKColor ShadeColor(Trace trace, RenderTheme theme)
        {
            var c = theme.ToSKColor(trace.Properties.LineColor, UnstableShadeOpacity);
            return c is { Red: 0, Green: 0, Blue: 0 } ? new SKColor(1, 1, 1, c.Alpha) : c;
        }

        /// <summary>
        /// Shades the unstable side of a stability circle on a Smith chart (brief NZ-2): the trace's closed loop of points,
        /// inside it when <see cref="Trace.StableSide"/> is −1 and the rest of the unit circle when it is 1, in the line's
        /// colour at <see cref="UnstableShadeOpacity"/>, clipped to |Γ| ≤ 1. Nothing when a point is not finite.
        /// </summary>
        /// <param name="inside">Shade the inside of the loop whatever its side: a noise circle's (<see cref="Trace.ShadeRegion"/>).</param>
        public static void ShadeUnstableSide(SKCanvas canvas, Trace trace, TransformSet tf, RenderTheme theme, bool inside = false)
        {
            if (trace.Points.Count < 3) return;
            using var loop = new SKPath();
            foreach (var pt in trace.Points)
            {
                if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y)) return;
                var c = tf.ToCanvasPrecise(pt.X, pt.Y, trace.UseSecondaryAxis);
                if (loop.PointCount == 0) loop.MoveTo((float)c.X, (float)c.Y); else loop.LineTo((float)c.X, (float)c.Y);
            }
            loop.Close();

            var o = tf.ToCanvasPrecise(0, 0, trace.UseSecondaryAxis);
            var e = tf.ToCanvasPrecise(1, 0, trace.UseSecondaryAxis);
            float r = (float)Math.Abs(e.X - o.X);
            using var disk = new SKPath();
            disk.AddCircle((float)o.X, (float)o.Y, r);

            using var region = new SKPath { FillType = SKPathFillType.EvenOdd };
            if (!inside && trace.StableSide > 0) region.AddPath(disk);   // stable inside: the disk outside the loop is unstable
            region.AddPath(loop);

            using var paint = new SKPaint
            {
                Color = ShadeColor(trace, theme),
                Style = SKPaintStyle.Fill,
                IsAntialias = true,
            };
            canvas.Save();
            canvas.ClipPath(disk, antialias: true);
            canvas.DrawPath(region, paint);
            canvas.Restore();
        }

        /// <summary>Above this radius (in units of Γ) a stability circle is shaded as its straight-line limit: the half-plane
        /// past the tangent nearest its centre. Within the chart the two differ by under 0.1 % of its radius.</summary>
        internal const double ShadeLineRadius = 1e3;

        /// <summary>
        /// Shades the unstable side of a derived stability-circle trace (<see cref="Trace.ShadeRegion"/>), clipped to
        /// |Γ| ≤ 1. The frequencies' regions are joined into one path, filled once at <see cref="UnstableShadeOpacity"/>, so
        /// where they overlap the shade is their union, not a darker stack: Γ that is unstable at any frequency drawn. One
        /// path rather than a translucent layer, because an SVG canvas draws nothing for a layer.
        /// The side comes from <see cref="Trace.StabilityCircleStableInside"/>. A circle with no radius (the exact
        /// straight-line case) shades nothing, as its line draws nothing.
        /// </summary>
        public static void ShadeUnstableCircles(SKCanvas canvas, Trace trace, TransformSet tf, RenderTheme theme)
        {
            bool sec = trace.UseSecondaryAxis;
            var o = tf.ToCanvasPrecise(0, 0, sec);
            double px = Math.Abs(tf.ToCanvasPrecise(1, 0, sec).X - o.X);   // pixels per unit of Γ
            using var disk = new SKPath();
            disk.AddCircle((float)o.X, (float)o.Y, (float)px);
            using var paint = new SKPaint { Color = ShadeColor(trace, theme), Style = SKPaintStyle.Fill, IsAntialias = true };
            var shade = new SKPath();
            for (int i = 0; i < trace.StabilityCircleCentres.Count && i < trace.StabilityCircleStableInside.Count; i++)
            {
                var c = trace.StabilityCircleCentres[i];
                double r = trace.StabilityCircleRadii[i];
                if (!float.IsFinite(c.X) || !float.IsFinite(c.Y) || !double.IsFinite(r)) continue;
                bool unstableInside = !trace.StabilityCircleStableInside[i];
                using var region = new SKPath { FillType = SKPathFillType.EvenOdd };
                if (r <= ShadeLineRadius)
                {
                    var cp = tf.ToCanvasPrecise(c.X, c.Y, sec);
                    region.AddCircle((float)cp.X, (float)cp.Y, (float)(r * px));
                    if (!unstableInside) region.AddPath(disk);   // the disk with the circle taken out
                }
                else
                {
                    // The half-plane {Γ·n ≥ |C| − r} the circle tends to, n towards its centre, or its complement.
                    double len = Math.Sqrt((double)c.X * c.X + (double)c.Y * c.Y);
                    double nx = len > 0 ? c.X / len : 1, ny = len > 0 ? c.Y / len : 0, d = len - r, far = 4;
                    double a0 = unstableInside ? d : d - far, a1 = unstableInside ? d + far : d;
                    foreach (var (a, t) in new[] { (a0, -far), (a1, -far), (a1, far), (a0, far) })
                    {
                        var p = tf.ToCanvasPrecise(a * nx - t * ny, a * ny + t * nx, sec);
                        if (region.PointCount == 0) region.MoveTo((float)p.X, (float)p.Y); else region.LineTo((float)p.X, (float)p.Y);
                    }
                    region.Close();
                }
                using var within = region.Op(disk, SKPathOp.Intersect);
                if (within is null || shade.Op(within, SKPathOp.Union) is not { } joined) continue;
                shade.Dispose();
                shade = joined;
            }
            canvas.DrawPath(shade, paint);
            shade.Dispose();
        }

        /// <summary>One trace's (or one family curve's) point markers, in its marker colour.</summary>
        private static void DrawPointMarkers(SKCanvas canvas, IReadOnlyList<Vector2> points, TraceProperties props, TransformSet tf,
                                             bool useSecondary, float lw, RenderTheme theme)
        {
            float ms           = lw * (float)props.MarkerSize;

            using var fillPaint = new SKPaint
            {
                Color       = theme.ToSKColor(props.MarkerColor, props.MarkerOpacity),
                Style       = SKPaintStyle.Fill,
                IsAntialias = true
            };
            using var strokePaint = new SKPaint
            {
                Color       = new SKColor(0, 0, 0, 200),
                StrokeWidth = MarkerGlyph.OutlineWidth(lw, ms),
                Style       = SKPaintStyle.Stroke,
                IsAntialias = true
            };

            // ── EVERY PUBLISHED POINT GETS THE SAME GLYPH (owner, 2026-09-14) ───────────
            //
            //  There was an attempt to say something here about WHICH points an adaptively
            //  sampled run actually solved — first by withholding the glyph on a modelled
            //  point, then by drawing it open. Both were wrong for the same reason: a
            //  published point is data. The Table view lists it, the line runs through it, and
            //  the `.sNp` beside it would carry it into a circuit simulation — so it is a
            //  sample of this trace and it is drawn in this trace's colour, like every other.
            //
            //  Trace.PointIsSolved still reports the run's own mask and is still the truth
            //  about the result; it is just not something the plot draws. Anything that needs
            //  to report it does so in words.

            //  Circle and Square keep their own draw calls: they are the two shapes that
            //  existed before the rest, and a saved `.cdd` must come back pixel-identical.
            //  Every other glyph is ONE closed path from MarkerGlyph, built at this size once
            //  and translated per point — the outline does not change between points, and
            //  rebuilding it for each of a few thousand samples is measurable.
            var shape = props.MarkerType;

            //  A scatter of thousands of circles (an envelope run's memory cloud: up to 20,000 per probe, one
            //  cloud per drive level) is one DrawPoints call of round dots in the fill colour, with no outline.
            //  Drawn one oval and one outline at a time, five clouds of 16,000 took 260 ms a frame; at that
            //  density the outlines merge into a dark blob anyway (src/Ui/RESOLVED.md, ENV-MEAS-3).
            if (shape == MarkerType.Circle && points.Count > LargeScatterPoints)
            {
                var dots = new List<SKPoint>(points.Count);
                foreach (var pt in points)
                    if (tf.XIsPlottable(pt.X) && float.IsFinite(pt.Y)) dots.Add(tf.ToCanvas(pt.X, pt.Y, useSecondary));
                using var dotPaint = new SKPaint
                {
                    Color = fillPaint.Color, Style = SKPaintStyle.Stroke, StrokeWidth = 2 * ms,
                    StrokeCap = SKStrokeCap.Round, IsAntialias = true,
                };
                canvas.DrawPoints(SKPointMode.Points, [.. dots], dotPaint);
                return;
            }

            using SKPath? glyph = shape is MarkerType.Circle or MarkerType.Square
                ? null
                : MarkerGlyph.BuildPath(shape, ms);

            for (int k = 0; k < points.Count; k++)
            {
                var pt   = points[k];
                if (!tf.XIsPlottable(pt.X)) continue;
                var px   = tf.ToCanvas(pt.X, pt.Y, useSecondary);

                if (glyph != null)
                {
                    canvas.Save();
                    canvas.Translate(px.X, px.Y);
                    canvas.DrawPath(glyph, fillPaint);
                    canvas.DrawPath(glyph, strokePaint);
                    canvas.Restore();
                    continue;
                }

                var rect = new SKRect(px.X - ms, px.Y - ms, px.X + ms, px.Y + ms);

                if (shape == MarkerType.Square)
                {
                    canvas.DrawRect(rect, fillPaint);
                    canvas.DrawRect(rect, strokePaint);
                }
                else
                {
                    canvas.DrawOval(rect, fillPaint);
                    canvas.DrawOval(rect, strokePaint);
                }
            }
        }

        // ---- Stem rendering helpers ------------------------------------

        private static SKPaint BuildStemPaint(TraceProperties props, float lw, float strokeW, RenderTheme theme)
            => new SKPaint
            {
                Color       = theme.ToSKColor(props.LineColor, props.LineOpacity),
                StrokeWidth = strokeW,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeCap   = SKStrokeCap.Round,
                PathEffect  = LinePathEffect(props.LineType, strokeW)
            };

        /// <summary>
        /// The stroke pattern for a line type, or null for a solid line. A DOT is a near-zero dash
        /// under the paint's round cap — the cap is what draws it — spaced at 2.5 stroke widths.
        /// </summary>
        private static SKPathEffect? LinePathEffect(LineType type, float strokeW) => type switch
        {
            LineType.Dashed => SKPathEffect.CreateDash(new[] { strokeW * 3f, strokeW * 2f }, 0),
            LineType.Dotted => SKPathEffect.CreateDash(new[] { strokeW * 0.01f, strokeW * 2.5f }, 0),
            _               => null,
        };

        private static SKPaint BuildHeadPaint(TraceProperties props, RenderTheme theme)
            => new SKPaint
            {
                Color       = theme.ToSKColor(props.LineColor, props.LineOpacity),
                Style       = SKPaintStyle.Fill,
                IsAntialias = true
            };

        private static void DrawStem(
            SKCanvas     canvas,
            TransformSet tf,
            double       worldX,
            double       worldY,
            bool         useSecondary,
            float        lw,
            float        strokeW,
            SKPaint      stemPaint,
            SKPaint      headPaint)
        {
            var basePx = tf.ToCanvas(worldX, 0,      useSecondary);
            var tipPx  = tf.ToCanvas(worldX, worldY, useSecondary);

            float stemLenPx = Math.Abs(basePx.Y - tipPx.Y);

            // dir > 0 when tip is above baseline in canvas space (positive world value)
            float dir = Math.Sign(basePx.Y - tipPx.Y);
            if (dir == 0) dir = 1;

            // Arrowhead height keyed on strokeW so it scales with LineWidth.
            // Floor at 2× strokeW guarantees the rounded cap (radius = strokeW/2) is
            // always inside the triangle; cap at stemLen/3 so short stems stay clean.
            float ah = Math.Max(strokeW * 2f, Math.Min(strokeW * 4f, stemLenPx * 0.33f));

            // Terminate the stem at the arrowhead base so the filled triangle covers
            // the line cap — prevents cap bleed above the apex.
            canvas.DrawLine(basePx.X, basePx.Y, tipPx.X, tipPx.Y + dir * ah, stemPaint);

            using var head = new SKPath();
            head.MoveTo(tipPx.X,             tipPx.Y);
            head.LineTo(tipPx.X - ah * 0.5f, tipPx.Y + dir * ah);
            head.LineTo(tipPx.X + ah * 0.5f, tipPx.Y + dir * ah);
            head.Close();
            canvas.DrawPath(head, headPaint);
        }

        // ---- Path building ----------------------------------------------

        /// <summary>
        /// A polyline built segment by segment, each segment CLIPPED to a box a few canvas sizes wide before it reaches
        /// the path. Skia drops a whole path when one coordinate is far enough out — an unconverged sweep point whose
        /// efficiency read −9.9e11 erased its trace's line while every marker, drawn one at a time, still showed. A
        /// segment clipped to the box keeps its direction, so the part inside the plot is drawn exactly; a non-finite
        /// point breaks the line, as an unplottable X does.
        /// </summary>
        internal struct ClippedPolyline
        {
            private readonly SKPath _path;
            private readonly double _x0, _y0, _x1, _y1;
            private SKPoint _prev, _end;
            private bool _hasPrev, _penDown;

            public ClippedPolyline(SKPath path, (double W, double H) canvas)
            {
                _path = path;
                double m = 4 * Math.Max(Math.Max(canvas.W, canvas.H), 1);
                (_x0, _y0, _x1, _y1) = (-m, -m, canvas.W + m, canvas.H + m);
                _prev = _end = default;
                _hasPrev = _penDown = false;
            }

            public void Break() { _hasPrev = false; _penDown = false; }

            public void Add(SKPoint p)
            {
                if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) { Break(); return; }
                if (!_hasPrev)
                {
                    _prev = p;
                    _hasPrev = true;
                    // A lone point inside the box still starts the line, so a one-point trace builds the path it always did.
                    if (Inside(p)) { _path.MoveTo(p); _end = p; _penDown = true; }
                    return;
                }
                if (Clip(_prev, p, out var a, out var b))
                {
                    if (!_penDown || a != _end) _path.MoveTo(a);
                    _path.LineTo(b);
                    _end = b;
                    _penDown = true;
                }
                else _penDown = false;
                _prev = p;
            }

            private readonly bool Inside(SKPoint p) => p.X >= _x0 && p.X <= _x1 && p.Y >= _y0 && p.Y <= _y1;

            /// <summary>Liang–Barsky: the part of a→b inside the box, in double precision; an end already inside is returned unchanged.</summary>
            private readonly bool Clip(SKPoint pa, SKPoint pb, out SKPoint a, out SKPoint b)
            {
                double ax = pa.X, ay = pa.Y, dx = (double)pb.X - ax, dy = (double)pb.Y - ay;
                double t0 = 0, t1 = 1;
                bool ok = Edge(-dx, ax - _x0, ref t0, ref t1) && Edge(dx, _x1 - ax, ref t0, ref t1)
                       && Edge(-dy, ay - _y0, ref t0, ref t1) && Edge(dy, _y1 - ay, ref t0, ref t1);
                a = t0 == 0 ? pa : new SKPoint((float)(ax + t0 * dx), (float)(ay + t0 * dy));
                b = t1 == 1 ? pb : new SKPoint((float)(ax + t1 * dx), (float)(ay + t1 * dy));
                return ok;
            }

            private static bool Edge(double p, double q, ref double t0, ref double t1)
            {
                if (p == 0) return q >= 0;
                double r = q / p;
                if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                else { if (r < t0) return false; if (r < t1) t1 = r; }
                return true;
            }
        }

        /// <summary>
        /// A circle, kept to the same box <see cref="ClippedPolyline"/> keeps a line to. A stability circle
        /// near the singular point is nearly a straight line with a radius of thousands in Γ: at 1600 px it is
        /// a million pixels, and every circle of a sweep goes into ONE path. Skia drew that path correctly at
        /// 400 px and dropped or bent its circles at 1600, so the same data changed shape with the zoom. A
        /// circle that fits the box is still <c>AddCircle</c>; a larger one contributes only its arcs inside
        /// the box, sampled in double precision so the chord never strays more than 0.05 px from the circle.
        /// </summary>
        internal static void AppendClippedCircle(SKPath path, double cx, double cy, double r, (double W, double H) canvas)
        {
            if (!double.IsFinite(cx) || !double.IsFinite(cy) || !double.IsFinite(r) || r <= 0) return;
            double m  = 4 * Math.Max(Math.Max(canvas.W, canvas.H), 1);
            double x0 = -m, y0 = -m, x1 = canvas.W + m, y1 = canvas.H + m;

            if (cx - r >= x0 && cx + r <= x1 && cy - r >= y0 && cy + r <= y1)
            {
                path.AddCircle((float)cx, (float)cy, (float)r);
                return;
            }

            // The angles at which the circle crosses the box's edge lines split it into arcs that are wholly
            // inside or wholly outside; the midpoint of each says which.
            var cuts = new List<double>(8);
            void CrossX(double x) { double d = x - cx; if (Math.Abs(d) < r) { double h = Math.Sqrt(r * r - d * d); cuts.Add(Math.Atan2(h, d)); cuts.Add(Math.Atan2(-h, d)); } }
            void CrossY(double y) { double d = y - cy; if (Math.Abs(d) < r) { double h = Math.Sqrt(r * r - d * d); cuts.Add(Math.Atan2(d, h)); cuts.Add(Math.Atan2(d, -h)); } }
            CrossX(x0); CrossX(x1); CrossY(y0); CrossY(y1);
            if (cuts.Count == 0) return;   // it does not fit the box and never crosses it: it encloses it, or misses it
            cuts.Sort();

            double step = 2 * Math.Sqrt(2 * 0.05 / r);   // the angle whose chord sags 0.05 px from the arc
            for (int k = 0; k < cuts.Count; k++)
            {
                double a = cuts[k], b = k + 1 < cuts.Count ? cuts[k + 1] : cuts[0] + 2 * Math.PI;
                if (b - a <= 0) continue;
                double mid = 0.5 * (a + b), mx = cx + r * Math.Cos(mid), my = cy + r * Math.Sin(mid);
                if (mx < x0 || mx > x1 || my < y0 || my > y1) continue;
                int n = Math.Max(1, (int)Math.Ceiling((b - a) / step));
                for (int j = 0; j <= n; j++)
                {
                    double t = a + (b - a) * j / n;
                    var p = new SKPoint((float)(cx + r * Math.Cos(t)), (float)(cy + r * Math.Sin(t)));
                    if (j == 0) path.MoveTo(p); else path.LineTo(p);
                }
            }
        }

        /// <summary>Above this many circle markers a trace's points are drawn as one batch of round dots with no
        /// outline. Below it every marker keeps its own outlined glyph, as a saved display has always drawn it.</summary>
        internal const int LargeScatterPoints = 5_000;

        /// <summary>Above this many points a line is drawn through <see cref="AppendLargePolyline"/>.
        /// Below it the original per-point path is used unchanged.</summary>
        internal const int LargeTracePoints = 20_000;

        /// <summary>Above this many points ON the canvas the per-column collapse engages as well. Below it a
        /// large trace is only culled, which is pixel-exact; the collapse can move an anti-aliased steep edge
        /// by up to a pixel, so it is kept for the case where the full path would stall a redraw.</summary>
        internal const int CollapseVisiblePoints = 200_000;

        /// <summary>
        /// The same picture as a LineTo per point, for a trace far denser than the screen. An envelope
        /// run keeps every step - 786,000 points per probe for 100 us at 0.127 ns - and a plot of 50 ns
        /// of it stroked all of them on every redraw (0.7 s a frame, which froze the window). Two steps:
        /// <list type="number">
        /// <item>Off-canvas points are dropped, except the last one before and the first one after each
        /// visible stretch, so a segment that crosses the edge is still drawn up to it. Pixel-exact (a 50 ns
        /// window of that record renders identically, 0 of 484,704 pixels different, in 0.05 s, not 0.7 s).</item>
        /// <item>Only when more than <see cref="CollapseVisiblePoints"/> remain on the canvas (a whole record
        /// zoomed out): consecutive points in one pixel column collapse to the first, the lowest, the highest
        /// and the last of that column, in their original order - the usual min/max decimation, which can
        /// shift an anti-aliased steep edge by up to a pixel.</item>
        /// </list>
        /// Neither step assumes X is sorted. An unplottable X (log axis) still breaks the line.
        /// </summary>
        internal static void AppendLargePolyline(SKPath path, IReadOnlyList<Vector2> pts, TransformSet tf, bool useSecondary)
        {
            float w = (float)tf.CanvasSize.W;
            int n = pts.Count;
            var cx = new SKPoint[n];
            var side = new sbyte[n];          // -1 left of the canvas, +1 right of it, 0 on it; 2 = unplottable
            for (int i = 0; i < n; i++)
            {
                var pt = pts[i];
                if (!tf.IsPlottable(pt.X, pt.Y, useSecondary) || !float.IsFinite(pt.Y)) { side[i] = 2; continue; }
                var c = tf.ToCanvas(pt.X, pt.Y, useSecondary);
                cx[i] = c;
                side[i] = c.X < -2 ? (sbyte)-1 : c.X > w + 2 ? (sbyte)1 : (sbyte)0;
            }

            int visible = 0;
            for (int i = 0; i < n; i++) if (side[i] == 0) visible++;
            bool collapse = visible > CollapseVisiblePoints;

            bool open = false;                 // a sub-path is in progress
            int col = int.MinValue;            // pixel column of the current run
            int runFirst = -1, runLo = -1, runHi = -1, runLast = -1;

            void Emit(int i)
            {
                if (!open) { path.MoveTo(cx[i]); open = true; }
                else path.LineTo(cx[i]);
            }
            void Flush()
            {
                if (runFirst < 0) return;
                // the run's vertices in their original order, each once
                Span<int> idx = stackalloc int[4] { runFirst, runLo, runHi, runLast };
                idx.Sort();
                int prev = -1;
                foreach (int i in idx) { if (i != prev) Emit(i); prev = i; }
                runFirst = runLo = runHi = runLast = -1;
            }

            for (int i = 0; i < n; i++)
            {
                if (side[i] == 2) { Flush(); open = false; col = int.MinValue; continue; }
                if (side[i] != 0)
                {
                    bool keep = (i > 0 && side[i - 1] != side[i]) || (i + 1 < n && side[i + 1] != side[i]);
                    if (!keep) continue;
                    Flush(); col = int.MinValue;
                    Emit(i);
                    continue;
                }
                if (!collapse) { Emit(i); continue; }
                int c = (int)MathF.Floor(cx[i].X);
                if (c != col) { Flush(); col = c; runFirst = runLo = runHi = i; }
                if (cx[i].Y < cx[runLo].Y) runLo = i;
                if (cx[i].Y > cx[runHi].Y) runHi = i;
                runLast = i;
            }
            Flush();
        }

        private static SKPath BuildPath(Trace trace, TransformSet tf)
        {
            var  path         = new SKPath();
            bool useSecondary = trace.UseSecondaryAxis;

            if (trace.IsStabilityCircle)
            {
                for (int i = 0; i < trace.StabilityCircleCentres.Count; i++)
                {
                    var c   = trace.StabilityCircleCentres[i];
                    var cPx = tf.ToCanvasPrecise(c.X, c.Y, useSecondary);
                    var ePx = tf.ToCanvasPrecise(c.X + trace.StabilityCircleRadii[i], c.Y, useSecondary);
                    AppendClippedCircle(path, cPx.X, cPx.Y, Math.Abs(ePx.X - cPx.X), tf.CanvasSize);
                }
            }
            else if (trace.Points.Count > LargeTracePoints)
            {
                AppendLargePolyline(path, trace.Points, tf, useSecondary);
            }
            else
            {
                var line = new ClippedPolyline(path, tf.CanvasSize);
                foreach (var pt in trace.Points)
                {
                    // See the family-curve loop above: an unplottable X breaks the polyline rather
                    // than being bridged across.
                    if (!tf.IsPlottable(pt.X, pt.Y, useSecondary)) { line.Break(); continue; }
                    line.Add(tf.ToCanvas(pt.X, pt.Y, useSecondary));
                }
            }

            return path;
        }
    }
}


// ================================================================
//  MarkerRenderer.cs  —  Skia drawing for Marker objects
//
//  Two separate rendering contexts:
//    DrawSymbol   — called by PlotRenderer, inside the plot's own Skia
//                   canvas (clipped to the plot area).  Font scales with
//                   canvas height so the glyph stays proportional.
//    DrawInfoBox  — called by MarkerInfoBoxView's ICustomDrawOperation.
//                   Renders at (0,0) within the control's own canvas.
//                   Uses a fixed logical font size so the box is always
//                   readable at the same scale regardless of plot size.
//    MeasureInfoBox — call this to determine the Width/Height that should
//                   be set on the MarkerInfoBoxView before drawing.
//
//  Skia text API: SKFont for size/embolden, SKPaint for color.
// ================================================================

namespace CircuitRF.Render.DataDisplay
{
    public static class MarkerRenderer
    {

        // ---- Symbol: triangle + name at data location -------------------
        //  Rendered inside the plot's shared Skia canvas.
        //
        //  selectionColor must be resolved on the UI thread by the caller
        //  (PlotControl.Render) and passed in — never call GetTransparentAccent
        //  from inside a ICustomDrawOperation.Render which runs on the compositor thread.

        /// <summary>
        /// The clip a marker's glyph is drawn in: the plot box, raised at the top by the triangle and the name above
        /// it when the marker's own data point is INSIDE the box. A marker on a trace that runs along the top edge
        /// otherwise lost its whole glyph to the clip, though its point was in view; a marker panned out of view is
        /// still cut by the box, which is what the clip is for.
        /// </summary>
        public static SKRect GlyphClip(SKRect viewportClip, Marker marker, Trace trace, TransformSet tf,
                                       (double W, double H) canvasSize)
        {
            var dl = trace.GetMarkerDataLocation(marker);
            if (!tf.XIsPlottable(dl.X)) return viewportClip;
            var px = tf.ToCanvas(dl.X, dl.Y, trace.UseSecondaryAxis);
            if (px.X < viewportClip.Left || px.X > viewportClip.Right || px.Y < viewportClip.Top || px.Y > viewportClip.Bottom)
                return viewportClip;
            float ts = SymbolTextSize(marker, canvasSize);
            var raised = viewportClip;
            raised.Top -= 2 * ts + 6f;
            return raised;
        }

        public static void DrawSymbol(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Marker               marker,
            Trace                trace,
            TransformSet         tf,
            RenderTheme          theme,
            bool                 isSelected     = false,
            SKColor              selectionColor = default,
            bool                 isHovered      = false)
        {
            bool   useSecondary = trace.UseSecondaryAxis;
            var    dl           = trace.GetMarkerDataLocation(marker);
            // A marker sitting on a point a log X axis cannot place (a DC sample) has no position to
            // draw at; it is counted in Plot.LogXHiddenPointNote with the data point it names.
            if (!tf.XIsPlottable(dl.X)) return;
            var    dataPx       = tf.ToCanvas(dl.X, dl.Y, useSecondary);

            // brief-dd-loadpull-contour-ux-round8 §1: a contour marker in Mode 1 (interpolated —
            // MarkerKind.Contour && !ContourSnapped) is sized/lettered like harmonicaRF's termination
            // marker (canvas-proportional radius, not derived from SymbolTextSize). Mode 2
            // (ContourSnapped) and every non-contour marker keep the original triangle glyph/sizing.
            //
            // A FLOATING MARKER TAKES THE SAME RING (owner instruction, 2026-09-19). A free marker
            // that is not sitting on anything is exactly the contour marker's own case — a reading
            // at a POSITION rather than a sample of a swept curve — so it reads as the same glyph
            // rather than as a second invention. Shift-dragging it onto a curve sets
            // Marker.SnappedToCurve and it becomes the ordinary triangle, which is what every
            // marker that IS a reading of a trace looks like; anything that takes it off the curve
            // again clears the flag and the ring comes back. See Marker.SnappedToCurve.
            bool isRingGlyph = (marker.MarkerKind == MarkerKind.Contour && !marker.ContourSnapped)
                            || (marker.FreePosition && !marker.SnappedToCurve);

            // The contour marker's NAME is the MXP/MXE letter size, for the same reason its disc is
            // their radius — see ContourMarkerRadius. It was radius × 1.15, which tracked the floored
            // radius and so drifted with it.
            float ts = isRingGlyph
                ? ContourRenderer.OptimumMarkerFontSize(canvasSize)
                : SymbolTextSize(marker, canvasSize);

            using var glyphPath = new SKPath();
            if (isRingGlyph)
            {
                // Ringed circle: filled disc + thin black stroked ring (design §9) —
                // signals the reading is a 2-D interpolant, not a measured/grid value.
                float r = ContourMarkerRadius(canvasSize);
                glyphPath.AddCircle(dataPx.X, dataPx.Y, r);

                using var discPaint = new SKPaint
                {
                    Color       = ResolveContourMarkerFill(),
                    Style       = SKPaintStyle.Fill,
                    IsAntialias = true,
                };
                canvas.DrawPath(glyphPath, discPaint);

                using var ringPaint = new SKPaint
                {
                    Color       = SKColors.Black,
                    StrokeWidth = ContourRenderer.OptimumMarkerRingWidth(canvasSize),
                    Style       = SKPaintStyle.Stroke,
                    IsAntialias = true,
                };
                canvas.DrawPath(glyphPath, ringPaint);

                if (marker.Name.Length <= 2)
                {
                    // Short name: centred inside the disc, harmonicaRF's metrics — always black,
                    // since the disc fill is deliberately light enough to keep it legible. The size
                    // is shrunk only as far as the name needs to clear the ring (FitNameInsideDisc).
                    float     nts       = FitNameInsideDisc(marker.Name, ts, r,
                                              ContourRenderer.OptimumMarkerRingWidth(canvasSize));
                    using var nameFont  = new SKFont(SkiaFonts.PlexBold, nts);
                    float     tw        = nameFont.MeasureText(marker.Name);
                    using var namePaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
                    canvas.DrawText(
                        marker.Name,
                        dataPx.X - tw / 2f,
                        dataPx.Y + nts * 0.36f,
                        SKTextAlign.Left, nameFont, namePaint);
                }
                else
                {
                    using var nameFont = new SKFont(SkiaFonts.PlexBold, ts);
                    float     tw       = nameFont.MeasureText(marker.Name);
                    // Longer name: keep today's behavior — centred above the glyph.
                    using var namePaint = new SKPaint { Color = theme.TextColor, IsAntialias = true };
                    canvas.DrawText(
                        marker.Name,
                        dataPx.X - tw / 2f,
                        dataPx.Y - ts - 4f,
                        SKTextAlign.Left, nameFont, namePaint);
                }
            }
            else
            {
                using var font  = new SKFont(SkiaFonts.PlexBold, ts);
                using var paint = new SKPaint { Color = theme.TextColor, IsAntialias = true };

                // Name label centred above the triangle apex
                float tw = font.MeasureText(marker.Name);
                canvas.DrawText(
                    marker.Name,
                    dataPx.X - tw / 2f,
                    dataPx.Y - ts - 4f,
                    SKTextAlign.Left, font, paint);

                // Downward-pointing filled triangle (unchanged from prior behavior).
                glyphPath.MoveTo(dataPx.X,           dataPx.Y);
                glyphPath.LineTo(dataPx.X - ts / 2f, dataPx.Y - ts);
                glyphPath.LineTo(dataPx.X + ts / 2f, dataPx.Y - ts);
                glyphPath.Close();

                using var triPaint = new SKPaint
                {
                    Color       = theme.TextColor,
                    Style       = SKPaintStyle.Fill,
                    IsAntialias = true,
                };
                canvas.DrawPath(glyphPath, triPaint);
            }

            // Selection highlight of marker glyph; note to AI tools:  never change this selection algorithm
            if (isHovered && !isSelected)
            {
                float radius = isRingGlyph ? ContourMarkerRadius(canvasSize) + 4 : ts * 1.1f;
                using var hoverPaint = new SKPaint
                {
                    Color = RenderTheme.SelectionColorFallback.WithAlpha(220),
                    StrokeWidth = 2,
                    Style = SKPaintStyle.Stroke,
                    IsAntialias = true,
                };
                canvas.DrawCircle(dataPx.X, dataPx.Y, radius, hoverPaint);
            }
            if (isSelected)
            {
                using var hlPaint = new SKPaint
                {
                    Color       = selectionColor,
                    StrokeWidth = 2f,
                    Style       = SKPaintStyle.Stroke,
                    IsAntialias = true,
                };
                canvas.DrawPath(glyphPath, hlPaint);
            }
        }

        /// <summary>
        /// Hit radius in canvas pixels for marker symbol drag detection.
        /// 1.5× the contour Mode-1 disc radius for an interpolated contour marker (§1,
        /// brief-dd-loadpull-contour-ux-round8); 1.5× the symbol triangle height otherwise.
        /// </summary>
        public static float SymbolHitRadius(Marker marker, (double W, double H) canvasSize)
        {
            bool isRingGlyph = (marker.MarkerKind == MarkerKind.Contour && !marker.ContourSnapped)
                            || (marker.FreePosition && !marker.SnappedToCurve);
            return isRingGlyph
                ? ContourMarkerRadius(canvasSize) * 1.5f
                : SymbolTextSize(marker, canvasSize) * 1.5f;
        }

        /// <summary>
        /// Canvas-proportional radius for a Mode-1 contour marker disc — <b>the MXP/MXE glyph's own
        /// radius</b> (<see cref="ContourRenderer.OptimumMarkerRadius"/>), so the three read as one
        /// family at every zoom level rather than only at one.
        ///
        /// <para><b>Revised 2026-08-18</b> (owner: <i>"reduce the marker render glyph size (and text)
        /// to match the same as the MXP and MXE glyphs and font size at any zoom level. Currently, the
        /// marker render size changes relative size to MXP/MXE glyphs depending on data display zoom
        /// level"</i>). It was <c>max(6f, min(W,H) × 0.020)</c>, transcribed from harmonicaRF's
        /// termination marker — 14 % larger than the MXP disc at a large plot, and the
        /// <c>max(6f, …)</c> floor meant that below about a 300 px plot it stopped shrinking while
        /// MXP/MXE kept going, reaching 1.71 × at 200 px. A floor is exactly what breaks
        /// proportionality, so there is none now.</para>
        ///
        /// <para>Canvas-proportional only — the canvas already encodes zoom, so never multiply by a
        /// zoom level here.</para>
        /// </summary>
        private static float ContourMarkerRadius((double W, double H) canvasSize)
            => ContourRenderer.OptimumMarkerRadius(canvasSize);

        /// <summary>
        /// Shrinks a 1-2 character marker NAME until it sits wholly inside the disc, clear of the
        /// black ring, and returns the font size to draw it at. Returns <paramref name="fontSize"/>
        /// unchanged whenever the name already fits, so a one-letter name still renders at exactly
        /// the MXP/MXE letter size and the three glyphs stay one family.
        ///
        /// <para><b>Why a fit and not a smaller constant.</b> The name's size is the MXP/MXE letter
        /// size, which is sized for ONE letter: at that size a two-character name is wider than the
        /// disc's clear interior, so its corners land in the ring stroke itself rather than beside
        /// it. The overflow is a property of the string, not of the canvas — it is identical at every
        /// zoom level, since name size, radius and ring width are all the same multiple of the line
        /// width — so the correction has to be measured from the text, and a fit is the only form
        /// that leaves a single letter alone.</para>
        ///
        /// <para>Measured on the text's INK bounds (not its advance width), from the glyph centre
        /// outward: the name is drawn centred in the disc, so what has to clear the ring is the
        /// half-diagonal of the ink box. The clear radius is the disc radius less half the ring
        /// stroke (the stroke straddles the circle), and <see cref="NameClearance"/> of that is left
        /// as visible margin. The disc, the ring and their sizes are untouched.</para>
        /// </summary>
        internal static float FitNameInsideDisc(string name, float fontSize, float radius, float ringWidth)
            => FitNameInsideDisc(NameHalfDiagonalPerEm(name), fontSize, radius, ringWidth);

        /// <summary>
        /// <see cref="FitNameInsideDisc(string,float,float,float)"/> with the text measurement passed
        /// in, so the geometry can be gated against the SHIPPED typeface's metrics. The headless test
        /// run substitutes a different face for <see cref="SkiaFonts.PlexBold"/> (it cannot load one
        /// through the asset system), and whether a name overflows is a property OF THE FACE — the
        /// substitute's "m1" happens to fit where IBM Plex Bold's does not, so a test measuring
        /// through the substitute would gate nothing.
        /// </summary>
        internal static float FitNameInsideDisc(
            float halfDiagonalPerEm, float fontSize, float radius, float ringWidth)
        {
            if (fontSize <= 0f || halfDiagonalPerEm <= 0f) return fontSize;

            float target = (radius - ringWidth / 2f) * (1f - NameClearance);
            if (target <= 0f) return fontSize;

            return Math.Min(fontSize, target / halfDiagonalPerEm);
        }

        /// <summary>
        /// Half-diagonal of a name's ink box, per em of font size, measured once at
        /// <see cref="NameMeasureSize"/> rather than at the size about to be drawn.
        ///
        /// <para><b>The reference size is the point, not an implementation detail.</b> Text metrics
        /// are NOT linear in font size at the sizes this glyph uses — the rasterizer rounds, so the
        /// same string measured at a 4.5 px draw size and at 45 px gives ink boxes whose per-em
        /// half-diagonals differ by more than a third (measured, not assumed: a fit taken at the draw
        /// size overshot at one canvas size and undershot at another, and the resulting marker stopped
        /// scaling with the canvas). Measuring once at a stable size makes the shrink a fixed ratio of
        /// the letter size, so the fitted name scales with the canvas exactly as the disc and the
        /// MXP/MXE glyphs do.</para>
        /// </summary>
        internal static float NameHalfDiagonalPerEm(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0f;

            using var probe = new SKFont(SkiaFonts.PlexBold, NameMeasureSize);
            probe.MeasureText(name, out SKRect ink);

            return MathF.Sqrt(ink.Width * ink.Width + ink.Height * ink.Height) / 2f / NameMeasureSize;
        }

        /// <summary>Font size the name's ink box is measured at — see <see cref="NameHalfDiagonalPerEm"/>.</summary>
        private const float NameMeasureSize = 100f;

        /// <summary>
        /// Fraction of the disc's clear radius left as margin between a fitted marker name and the
        /// ring. Small on purpose: the ask was a visible gap, not a smaller-looking marker.
        /// </summary>
        private const float NameClearance = 0.06f;

        /// <summary>
        /// <see cref="ContourMarkerRadius"/>, reachable from a test. The claim being gated is that the
        /// marker glyph and the MXP/MXE glyph are the same size at EVERY canvas size, and that cannot
        /// be asserted against a private method or inferred from a rendered pixel.
        /// </summary>
        internal static float ContourMarkerRadiusForTests((double W, double H) canvasSize)
            => ContourMarkerRadius(canvasSize);

        /// <summary>
        /// Fill color for a Mode-1 contour marker disc: a Bone-colormap sample lightened toward
        /// white until its luminance clears a floor, so the always-black marker name stays legible
        /// in both themes. Sample point (t=0.5) and floor (0.70) were picked by eye against a
        /// Bone-filled contour — light enough for black text, still visibly "Bone"-toned rather
        /// than plain white. Mirrors the luminance-*ceiling* helper round-7 §3 added for iso-line
        /// color (<c>ContourRenderer.ResolveBaseLineColor</c>), inverted for a light-background need.
        /// </summary>
        internal static SKColor ResolveContourMarkerFill()
        {
            const double SamplePoint = 0.5;
            const float  LumFloor    = 0.70f;

            var   c   = ContourColormaps.Sample(ContourColorMap.Bone, SamplePoint);
            float lum = (0.299f * c.Red + 0.587f * c.Green + 0.114f * c.Blue) / 255f;
            if (lum >= LumFloor) return c;

            float     t = (LumFloor - lum) / (1f - lum);
            byte L(byte ch) => (byte)Math.Clamp((int)Math.Round(ch + (255 - ch) * t), 0, 255);
            return new SKColor(L(c.Red), L(c.Green), L(c.Blue), c.Alpha);
        }

        // ---- VSWR locus overlay -------------------------------------------
        //  Draws a red, no-fill closed polyline through the constant-VSWR locus
        //  around a marker that has VswrEnabled. plane/z0Ref are resolved by the
        //  caller (PlotRenderer) from the host plot + trace.

        /// <summary>
        /// Draws the constant-VSWR locus (red stroke, no fill) around a marker that carries a Z/Γ value.
        /// plane/z0Ref are resolved by the caller (PlotRenderer) from the host plot + trace.
        /// Drawn inside the plot clip. No-op when the marker has no usable coordinate.
        /// </summary>
        public static void DrawVswrLocus(
            SKCanvas canvas, (double W, double H) canvasSize,
            Marker marker, Trace trace, TransformSet tf,
            RfCore.Loadpull.SurfacePlane plane, Complex z0Ref)
        {
            if (!marker.VswrEnabled) return;

            var dl     = trace.GetMarkerDataLocation(marker);
            var center = new Complex(dl.X, dl.Y);

            var pts = RfCore.Loadpull.LoadpullSurface.VswrLocus(
                center, marker.VswrValue, plane, z0Ref);
            if (pts is null || pts.Length < 2) return;

            float lw = (float)(Math.Min(canvasSize.W, canvasSize.H) / 200.0);
            using var paint = new SKPaint
            {
                Color       = SKColors.Red,
                StrokeWidth = lw * 1.1f,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = true,
                StrokeJoin  = SKStrokeJoin.Round,
            };

            using var path = new SKPath();
            var p0 = tf.ToCanvas(pts[0].Real, pts[0].Imaginary, trace.UseSecondaryAxis);
            path.MoveTo(p0);
            for (int i = 1; i < pts.Length; i++)
            {
                var p = tf.ToCanvas(pts[i].Real, pts[i].Imaginary, trace.UseSecondaryAxis);
                path.LineTo(p);
            }
            path.Close();
            canvas.DrawPath(path, paint);
        }

        // ---- Multi-marker vertical line ------------------------------------
        //  Drawn inside the viewport clip rect (caller's responsibility).
        //  A dashed vertical line at the marker's X position spanning the full
        //  viewport height indicates "all traces are sampled at this frequency."

        public static void DrawMultiMarkerLine(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Marker               marker,
            Trace                trace,
            TransformSet         tf,
            RenderTheme          theme)
        {
            var   dl  = trace.GetMarkerDataLocation(marker);
            if (!tf.XIsPlottable(dl.X)) return;
            float cx  = tf.PrimaryToCanvas(dl.X, 0f).X;
            float vpT = (float)(tf.Viewport.Y                         * canvasSize.H);
            float vpB = (float)((tf.Viewport.Y + tf.Viewport.Height)  * canvasSize.H);
            float lw  = (float)(Math.Min(canvasSize.W, canvasSize.H) / 200.0);

            using var paint = new SKPaint
            {
                Color       = theme.ToSKColor(trace.Properties.LineColor, 0.6f),
                StrokeWidth = lw * 0.8f,
                Style       = SKPaintStyle.Stroke,
                IsAntialias = true,
            };
            paint.PathEffect = SKPathEffect.CreateDash(new[] { lw * 4f, lw * 3f }, 0f);
            canvas.DrawLine(cx, vpT, cx, vpB, paint);
        }

        // ---- InfoBox: renders at (0,0) in its own UserControl canvas ----
        //  The control's Width/Height must be pre-set to MeasureInfoBox() dims.

        /// <summary>
        /// Returns the pixel dimensions the MarkerInfoBoxView should be sized to
        /// before calling DrawInfoBox.  Call this whenever the marker data changes.
        /// </summary>
        public static (float W, float H) MeasureInfoBox(
            Marker   marker,
            Trace    trace,
            FreqUnit freqUnit,
            bool     showFilePrefix = true,
            IReadOnlyList<Trace>? plotTraces = null)
        {
            float ts      = InfoBoxTextSize(marker);
            float padding = ts * 0.3f;

            var lines = trace.BuildMarkerBoxLines(marker, freqUnit, showFilePrefix, plotTraces);

            // Use fallback-aware measure so lines containing ∠ (U+2220) are sized correctly.
            // Each line MUST be measured with the same weight DrawInfoBox renders it in — the
            // first (name) line is bold and bold glyphs are wider, so measuring it with the
            // regular face undersizes the box whenever the name is the widest line (which depends
            // on the value string, hence the format-dependent width bug).
            using var probeReg    = new SKFont(SkiaFonts.PlexRegular,   ts);
            using var probeRegFb  = new SKFont(SkiaFonts.DejaVuRegular, ts);
            using var probeBold   = new SKFont(SkiaFonts.PlexBold,      ts);
            using var probeBoldFb = new SKFont(SkiaFonts.DejaVuBold,    ts);
            float maxW = 0f;
            foreach (var (text, bold) in lines)
            {
                var primary  = bold ? probeBold   : probeReg;
                var fallback = bold ? probeBoldFb : probeRegFb;
                maxW = Math.Max(maxW, RendererText.MeasureTextWithFallback(text, primary, fallback));
            }

            float boxW = maxW + padding * 2f;
            return (boxW, InfoBoxHeight(lines.Count, ts));
        }

        /// <summary>The height <see cref="MeasureInfoBox"/> gives a box of <paramref name="lines"/> rows at
        /// <paramref name="textSize"/> — for an owner reserving room for boxes before any exists.</summary>
        public static float InfoBoxHeight(int lines, float textSize = 12f)
        {
            float padding = textSize * 0.3f;
            return (textSize + padding) * lines + padding;
        }

        /// <summary>
        /// Draws the info box at (0,0) filling the control's bounds.
        /// controlSize is the (W, H) from MeasureInfoBox — pass Bounds.Size here.
        /// </summary>
        public static void DrawInfoBox(
            SKCanvas             canvas,
            (double W, double H) controlSize,
            Marker               marker,
            Trace                trace,
            FreqUnit             freqUnit,
            RenderTheme          theme,
            bool                 showFilePrefix        = true,
            bool                 transparentBackground = false,
            bool                 isSelected            = false,
            SKColor              selectionColor        = default,
            IReadOnlyList<Trace>? plotTraces           = null)
        {
            var lines = trace.BuildMarkerBoxLines(marker, freqUnit, showFilePrefix, plotTraces);

            // Derive font size from the actual control height so the text scales
            // correctly when the info box is zoomed (BoxHeight = logical * zoom).
            // Formula inverted from MeasureInfoBox: H = ts*(1.3*N + 0.3).
            float ts      = (float)(controlSize.H / (1.3 * lines.Count + 0.3));
            float padding = ts * 0.3f;

            var boxRect = new SKRect(0, 0, (float)controlSize.W, (float)controlSize.H);

            // The display's card (brief-ddl-5): the rounded panel display controls are drawn on, so a marker box and a
            // control read as one family. Opaque, so nothing under it — a trace, a carded plot's border — shows through
            // the text; border only when the user asked for transparent boxes.
            float radius = Math.Max(2.5f, ts * 0.4f);
            // The marker's own choice wins: its card, or the text alone. A marker that never chose keeps the
            // application's Marker Box setting.
            if (marker.InfoBoxCard ?? true)
                CardStyle.Draw(canvas, theme, boxRect, radius, fill: marker.InfoBoxCard == true || !transparentBackground);

            if (isSelected)
                CardStyle.DrawSelection(canvas, boxRect, radius, selectionColor, 3.1f);

            // Text lines — use per-glyph DejaVu fallback so ∠ (U+2220) renders correctly.
            for (int i = 0; i < lines.Count; i++)
            {
                var (text, bold) = lines[i];
                using var font   = new SKFont(bold ? SkiaFonts.PlexBold     : SkiaFonts.PlexRegular,   ts);
                using var fontFb = new SKFont(bold ? SkiaFonts.DejaVuBold   : SkiaFonts.DejaVuRegular, ts);
                using var paint  = new SKPaint { Color = theme.TextColor, IsAntialias = true };

                float y = padding + ts * (i + 0.85f) + i * padding;
                RendererText.DrawLeftTextWithFallback(canvas, text, padding, y, font, fontFb, paint);
            }
        }

        // ---- Text size helpers ------------------------------------------

        // Scales with canvas height so the symbol stays proportional to the plot.
        private static float SymbolTextSize(Marker marker, (double W, double H) canvasSize)
        {
            double normalised = 0.025 * marker.Style.FontScale();
            return (float)(normalised * canvasSize.H);
        }

        // Fixed logical size — InfoBox is always readable regardless of plot size.
        public static float InfoBoxTextSize(Marker marker)
            => 12f * (float)marker.Style.FontScale();
    }
}

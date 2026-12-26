// ================================================================
//  PlotRenderer.cs  —  Coordinate transforms and top-level draw
//
//  Ported from splotRF/src/Renderers/PlotRenderer.cs — namespace
//  renamed to CircuitRF.Ui.DataDisplay; watermark text changed to
//  "circuitRF"; font seam retargeted to IBM Plex (PlexBold).
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using RfCore.Loadpull;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay
{
    // ============================================================
    //  VswrReadout  —  transient drag-readout payload
    // ============================================================

    /// <summary>
    /// Transient readout shown next to the pointer while the user drags a VSWR locus.
    /// Not part of the persistent Plot model — built from drag state and discarded on release.
    /// </summary>
    public readonly record struct VswrReadout(string Text, SkiaSharp.SKPoint PointerPx);

    /// <summary>Transient nearest-trace preview shown while the pointer rests near a curve.</summary>
    public readonly record struct HoverReadout(IReadOnlyList<string> Lines, SkiaSharp.SKPoint PointerPx);

    // ============================================================
    //  TransformSet
    // ============================================================

    public struct TransformSet
    {
        /// <summary>Primary axis world→canvas map. On a log X axis <c>XScale</c> is px per DECADE
        /// and <c>XOffset</c> is measured against log10(x) — see <see cref="XLog"/>.</summary>
        public (double XScale, double YScale, double XOffset, double YOffset) Primary;

        /// <summary>Secondary axis world→canvas map, on the same terms.</summary>
        public (double XScale, double YScale, double XOffset, double YOffset) Secondary;

        /// <summary>The outer left and outer right Y axes' world→canvas maps, always linear.</summary>
        public (double Scale, double Offset) Y3, Y4;

        /// <summary>The top X axis's world→canvas map: per decade when <see cref="XLog"/>.</summary>
        public (double Scale, double Offset) X2;

        /// <summary>X2's part of the box's width (<see cref="Axes.X2Part"/>); null for all of it.</summary>
        public (double From, double To)? X2Part;

        /// <summary>Where a trace on <paramref name="slot"/> is drawn: the plot box, or X2's part of it.</summary>
        public readonly SKRect ClipFor(AxisSlot slot)
        {
            var box = PlotRenderer.ViewportClipRect(Viewport, CanvasSize);
            return !slot.X2 || X2Part is not { } p ? box
                 : new SKRect((float)(box.Left + p.From * box.Width), box.Top, (float)(box.Left + p.To * box.Width), box.Bottom);
        }

        /// <summary>False for a point of a trace on X2 that lies outside X2's part of the box, and so is not drawn.</summary>
        public readonly bool Draws(AxisSlot slot, float x)
        {
            if (!slot.X2 || X2Part is null) return true;
            var clip = ClipFor(slot);
            return x >= clip.Left - 0.5f && x <= clip.Right + 0.5f;
        }

        public (double W, double H) CanvasSize;

        /// <summary>
        /// Fractional viewport used to build this transform set.
        /// Always use this, not plot.Axes.Viewport, inside renderers.
        /// </summary>
        public PlotRect Viewport;

        /// <summary>
        /// True when the X axis maps base-10 logarithmically (<see cref="AxisScale.Log"/> on a Rect
        /// plot). <b>Every consumer of this transform follows automatically</b> — the grid, the
        /// ticks, the traces, the marker glyphs, the hit-test, the drag, the VSWR locus, the contour
        /// renderer and the `render` verb's composer all obtain their mapping here — which is why
        /// this feature is a change in the middle rather than in twenty places.
        ///
        /// <para>The PRIMARY Y axis can be logarithmic too (<see cref="YLog"/>); the secondary never is.</para>
        /// </summary>
        public bool XLog;

        /// <summary>True when the PRIMARY Y axis maps base-10 logarithmically (<see cref="Axes.YScale"/>):
        /// <c>Primary.YScale</c> is px per decade and <c>Primary.YOffset</c> is measured against log10(y).
        /// A non-positive y has no place on it and maps below the plot.</summary>
        public bool YLog;

        // ---- Mapping helpers --------------------------------------------

        /// <summary>
        /// World X → canvas X. The linear arm is the expression this type has always evaluated,
        /// character for character, so a linear plot's pixels cannot move.
        /// </summary>
        private double MapX(double wx, double scale, double offset) =>
            XLog ? Math.Log10(wx) * scale + offset
                 : wx * scale + offset;

        /// <summary>Canvas X → world X: the exact inverse of <see cref="MapX"/>. Marker placement
        /// and hit-testing both depend on the round trip, so both arms are written here rather than
        /// re-derived at the call sites.</summary>
        private double UnmapX(double cx, double scale, double offset) =>
            XLog ? Math.Pow(10.0, (cx - offset) / scale)
                 : (cx - offset) / scale;

        /// <summary>
        /// False for a world X a log axis has no answer for — zero, negative, or non-finite. A DC
        /// point is a legal circuitRF frequency and is in the `.sNp` by construction, so this is a
        /// case the display MEETS rather than one it can rule out; callers skip such a point and
        /// <see cref="Plot.LogXHiddenPointNote"/> says so on the picture.
        /// </summary>
        public bool XIsPlottable(double wx) => !XLog || (wx > 0 && double.IsFinite(wx));

        /// <summary><see cref="XIsPlottable"/>, and on a log left Y axis a positive finite y too (discussion #52): a trace
        /// breaks there rather than diving off the plot, and <see cref="Plot.LogYHiddenPointNote"/> says so. The
        /// secondary axis is never log.</summary>
        public bool IsPlottable(double wx, double wy, AxisSlot secondary)
            => XIsPlottable(wx) && (secondary.Y != YAxisId.Y || !YLog || (wy > 0 && double.IsFinite(wy)));

        private double MapYPrimary(double wy) =>
            YLog ? (wy > 0 ? Math.Log10(wy) * Primary.YScale + Primary.YOffset : CanvasSize.H * 4)
                 : wy * Primary.YScale + Primary.YOffset;

        public SKPoint PrimaryToCanvas(float wx, float wy) =>
            new SKPoint(
                (float)MapX(wx, Primary.XScale, Primary.XOffset),
                (float)MapYPrimary(wy));

        public SKPoint PrimaryToCanvas(double wx, double wy) =>
            PrimaryToCanvas((float)wx, (float)wy);

        public SKPoint SecondaryToCanvas(float wx, float wy) =>
            new SKPoint(
                (float)MapX(wx, Secondary.XScale, Secondary.XOffset),
                (float)(wy * Secondary.YScale + Secondary.YOffset));

        public SKPoint SecondaryToCanvas(double wx, double wy) =>
            SecondaryToCanvas((float)wx, (float)wy);

        /// <summary>World → canvas for a trace drawn against <paramref name="useSecondary"/> — a <see cref="Trace.Slot"/>,
        /// or the two-axis true/false.</summary>
        public SKPoint ToCanvas(double wx, double wy, AxisSlot useSecondary)
        {
            if (useSecondary == new AxisSlot(YAxisId.Y))  return PrimaryToCanvas(wx, wy);
            if (useSecondary == new AxisSlot(YAxisId.Y2)) return SecondaryToCanvas(wx, wy);
            var (x, y) = ToCanvasPrecise((float)wx, (float)wy, useSecondary);
            return new SKPoint((float)x, (float)y);
        }

        private (double Scale, double Offset) XMap(AxisSlot slot) =>
            slot.X2 ? X2
          : slot.Y == YAxisId.Y2 ? (Secondary.XScale, Secondary.XOffset)
          : (Primary.XScale, Primary.XOffset);

        /// <summary>The Y map of any axis but the left one, which alone can be logarithmic.</summary>
        private (double Scale, double Offset) LinearYMap(YAxisId y) => y switch
        {
            YAxisId.Y3 => Y3,
            YAxisId.Y4 => Y4,
            _          => (Secondary.YScale, Secondary.YOffset),
        };

        /// <summary>World → canvas with no float rounding on the way: <see cref="ToCanvas"/> rounds
        /// its inputs to float, which at a stability circle's centre a million pixels away moves the
        /// part that is on screen by a tenth of a pixel or more.</summary>
        public (double X, double Y) ToCanvasPrecise(double wx, double wy, AxisSlot useSecondary)
        {
            var x = XMap(useSecondary);
            double cx = MapX(wx, x.Scale, x.Offset);
            if (useSecondary.Y == YAxisId.Y) return (cx, MapYPrimary(wy));
            var y = LinearYMap(useSecondary.Y);
            return (cx, wy * y.Scale + y.Offset);
        }

        /// <summary>Canvas → world for a trace drawn against <paramref name="slot"/>: the inverse of <see cref="ToCanvas"/>.</summary>
        public (double Wx, double Wy) FromCanvas(float cx, float cy, AxisSlot slot)
        {
            var x = XMap(slot);
            double wx = UnmapX(cx, x.Scale, x.Offset);
            if (slot.Y == YAxisId.Y) return (wx, PrimaryFromCanvas(cx, cy).Wy);
            var y = LinearYMap(slot.Y);
            return (wx, (cy - y.Offset) / y.Scale);
        }

        public (double Wx, double Wy) PrimaryFromCanvas(float cx, float cy) =>
            (UnmapX(cx, Primary.XScale, Primary.XOffset),
             YLog ? Math.Pow(10.0, (cy - Primary.YOffset) / Primary.YScale)
                  : (cy - Primary.YOffset)   / Primary.YScale);

        public (double Wx, double Wy) SecondaryFromCanvas(float cx, float cy) =>
            (UnmapX(cx, Secondary.XScale, Secondary.XOffset),
             (cy - Secondary.YOffset) / Secondary.YScale);
    }

    // ============================================================
    //  PlotRenderer
    // ============================================================

    public static class PlotRenderer
    {
        /// <summary>The layer a stale trace is drawn through (brief-tuneopt-10 R-to10-7): ~40 % opacity.</summary>
        private static readonly SKPaint DimPaint = new() { Color = new SKColor(0, 0, 0, 100) };

        // ---- Complex-plot viewport margin constants ---------------------

        /// <summary>Fractional side (left + right) margin around the chart circle.</summary>
        public const double ComplexSideMargin = 0.01;

        /// <summary>Fractional bottom margin below the chart circle.</summary>
        public const double ComplexBottomMargin = 0.01;

        /// <summary>Fractional top margin above the chart circle.</summary>
        public const double ComplexTopMarginBase = 0.01;

        /// <summary>
        /// <b>Extra fractional margin on every side when a polar plot prints its bearings</b>
        /// (<see cref="Plot.ShowPolarAngleLabels"/>). The disc SHRINKS to make room rather than the
        /// numbers being drawn over the outermost ring: on a pattern plot the outer ring is the
        /// reference and a trace sits ON it at the peak, so an overprinted "90" would land on the
        /// one sample the reader is looking for. 0.055 is what a three-digit bearing needs at the
        /// tick font's own size, measured at the 420-point default box.
        /// </summary>
        public const double ComplexAngleLabelMargin = 0.055;

        // ---- WorldToCanvasParams ----------------------------------------

        /// <param name="xLog">When true the X half is built in log10 space: <c>XScale</c> becomes
        /// px per decade and <c>XOffset</c> is measured against <c>log10(window.Left)</c>. The Y half
        /// is unchanged either way — there is no log Y axis.</param>
        public static (double XScale, double YScale, double XOffset, double YOffset)
            WorldToCanvasParams(PlotRect window, PlotRect viewport,
                                (double W, double H) canvas, bool xLog = false, bool yLog = false)
        {
            double vpLeft   = viewport.X      * canvas.W;
            double vpTop    = viewport.Y      * canvas.H;
            double vpWidth  = viewport.Width  * canvas.W;
            double vpHeight = viewport.Height * canvas.H;

            double xScale, xOffset;
            if (xLog)
            {
                // Axes.RepairLogWindow guarantees a positive left edge on any window that reached
                // an Axes in log mode; a window handed here directly still cannot be trusted, and a
                // degenerate one collapses to a single decade rather than producing an infinity that
                // would silently blank the plot.
                double lgL = window.Left  > 0 ? Math.Log10(window.Left)  : 0.0;
                double lgR = window.Right > 0 ? Math.Log10(window.Right) : lgL + 1.0;
                if (!(lgR > lgL)) lgR = lgL + 1.0;
                xScale  = vpWidth / (lgR - lgL);
                xOffset = vpLeft  - lgL * xScale;
            }
            else
            {
                xScale  =  vpWidth  / window.Width;
                xOffset =  vpLeft   - window.Left * xScale;
            }
            double yScale, yOffset;
            if (yLog)
            {
                double lgB = window.Top    > 0 ? Math.Log10(window.Top)    : 0.0;
                double lgT = window.Bottom > 0 ? Math.Log10(window.Bottom) : lgB + 1.0;
                if (!(lgT > lgB)) lgT = lgB + 1.0;
                yScale  = -vpHeight / (lgT - lgB);
                yOffset =  vpTop + vpHeight - lgB * yScale;
            }
            else
            {
                yScale  = -vpHeight / window.Height;
                yOffset =  vpTop + vpHeight + window.Top * (vpHeight / window.Height);
            }

            return (xScale, yScale, xOffset, yOffset);
        }

        /// <summary>Builds the complete TransformSet for a plot at the given canvas size.</summary>
        public static TransformSet BuildTransforms(Plot plot, (double W, double H) canvasSize)
        {
            var vp = ComputeViewport(plot, canvasSize);
            // Rect alone. A Smith or Polar X carries Re(Γ), which is signed, and a Table has no
            // transform at all — so the mode cannot leak into a plot kind it has no meaning for even
            // if an Axes were handed it directly.
            bool xLog = plot.PlotType == PlotType.Rect && plot.Axes.XScale == AxisScale.Log;
            bool yLog = plot.PlotType == PlotType.Rect && plot.Axes.YScale == AxisScale.Log;
            var (x2Min, x2Max) = plot.Axes.X2BoxRange;
            var extraLeft  = WorldToCanvasParams(new PlotRect(x2Min, plot.Axes.Y3.Min, x2Max - x2Min, plot.Axes.Y3.Span),
                                                 vp, canvasSize, xLog);
            var extraRight = WorldToCanvasParams(new PlotRect(0, plot.Axes.Y4.Min, 1, plot.Axes.Y4.Span), vp, canvasSize);
            var primary = WorldToCanvasParams(plot.Axes.Window, vp, canvasSize, xLog, yLog);
            // Only a rectangular plot has them: on another a trace naming one is drawn on the plot's own axes.
            if (plot.PlotType != PlotType.Rect) extraLeft = extraRight = primary;
            return new TransformSet
            {
                Y3         = (extraLeft.YScale,  extraLeft.YOffset),
                Y4         = (extraRight.YScale, extraRight.YOffset),
                X2         = (extraLeft.XScale,  extraLeft.XOffset),
                X2Part     = plot.PlotType == PlotType.Rect && plot.Axes.X2Part is var part && part != (0, 1) ? part : null,
                Primary    = primary,
                Secondary  = WorldToCanvasParams(plot.Axes.WindowSecondary, vp, canvasSize, xLog),
                CanvasSize = canvasSize,
                Viewport   = vp,
                XLog       = xLog,
                YLog       = yLog
            };
        }

        /// <summary>The plotting region's left and right edges in canvas pixels — the plot box on a Rect plot, the disc
        /// on a Smith or Polar one. Read from the viewport BEFORE any band is taken out of it, because the bands only
        /// ever take height: a Below legend is laid out across this, and its band then decides the viewport's
        /// bottom.</summary>
        public static (double Left, double Right) PlotRegionX(Plot plot, (double W, double H) canvasSize)
        {
            var v = ComputeViewportCore(plot, canvasSize);
            return (v.X * canvasSize.W, (v.X + v.Width) * canvasSize.W);
        }

        private static PlotRect ComputeViewport(Plot plot, (double W, double H) canvasSize)
        {
            var v = ComputeViewportCore(plot, canvasSize);
            // A legend BELOW a rectangular plot takes its band out of the plot box, so the tick labels
            // and the X label move up with the box's bottom (R-dfr26-6-2). A Smith or Polar canvas is
            // made taller for it instead (PlotCanvasGeometry.BottomLabelExtraLogical), as it is for the
            // rows under the chart, so the disc keeps its size.
            if (plot.PlotType == PlotType.Rect && canvasSize.H > 0
                && LegendRenderer.BelowBandPx(plot, canvasSize) is > 0 and var legendPx)
            {
                double band = Math.Min(legendPx / canvasSize.H, v.Height * 0.4);
                v = new PlotRect(v.X, v.Y, v.Width, v.Height - band);
            }
            // A band reserved above a rectangular plot's axes (Plot.TopBandPx): the axes move down by it and the title
            // stays in the margin above it. Capped so the band can never take the plot box.
            if (plot.PlotType == PlotType.Rect && plot.TopBandPx > 0 && canvasSize.H > 0)
            {
                double band = Math.Min((plot.TopBandPx + AxesRenderer.TitleRowPx(plot, canvasSize)) / canvasSize.H, v.Height * 0.4);
                v = new PlotRect(v.X, v.Y + band, v.Width, v.Height - band);
            }
            return EqualScale(plot, v, canvasSize);
        }

        /// <summary><see cref="Axes.EqualAspect"/>: the plot box narrowed, centred, so a world unit is as many pixels along X
        /// as along Y. Unchanged on any other plot, a log axis or a degenerate window.</summary>
        private static PlotRect EqualScale(Plot plot, PlotRect v, (double W, double H) canvasSize)
        {
            var w = plot.Axes.Window;
            if (plot.PlotType != PlotType.Rect || !plot.Axes.EqualAspect || plot.Axes.XScale == AxisScale.Log
                || plot.Axes.YScale == AxisScale.Log || !(w.Width > 0) || !(w.Height > 0)
                || canvasSize.W <= 0 || canvasSize.H <= 0) return v;
            double sx = v.Width * canvasSize.W / w.Width, sy = v.Height * canvasSize.H / w.Height;   // px per unit
            if (sx > sy)
            {
                double width = v.Width * sy / sx;
                return new PlotRect(v.X + (v.Width - width) / 2, v.Y, width, v.Height);
            }
            double height = v.Height * sx / sy;
            return new PlotRect(v.X, v.Y + (v.Height - height) / 2, v.Width, height);
        }

        private static PlotRect ComputeViewportCore(Plot plot, (double W, double H) canvasSize)
        {
            if (plot.PlotType.IsComplex() && canvasSize.W > 0 && canvasSize.H > 0)
            {
                double effectiveH = Math.Min(canvasSize.W, canvasSize.H);

                // The bearings live OUTSIDE the boundary ring, so the room for them comes out of
                // the viewport — which is the one place that makes the clip, the transform, the
                // ring lattice and the autoscale all agree about where the disc's edge is.
                double bearings = plot.PlotType == PlotType.Polar && plot.ShowPolarAngleLabels
                    ? ComplexAngleLabelMargin : 0.0;

                // A Smith chart's rim RINGS take a band on every side, as the bearings do, and its
                // RULERS take rows below it (SmithChartPaper) — both zero unless they are switched on.
                bearings += SmithChartPaper.RingMargin(plot);
                double rulers = SmithChartPaper.RulerMargin(plot);

                double availW = canvasSize.W * (1 - 2 * ComplexSideMargin - 2 * bearings);
                double availH = effectiveH   * (1 - ComplexTopMarginBase - ComplexBottomMargin
                                                  - 2 * bearings - rulers);
                double side   = Math.Min(availW, availH);
                double fracW  = side / canvasSize.W;
                double fracH  = side / canvasSize.H;

                double topExtra = 0;
                if (!string.IsNullOrEmpty(plot.Title))
                {
                    double titleSz   = plot.TitleFontSize * effectiveH / 200.0;
                    double vpTopBase = ComplexTopMarginBase * effectiveH;
                    topExtra = Math.Max(0, titleSz * 1.3 - vpTopBase);
                }

                double viewportY = ((ComplexTopMarginBase + bearings) * effectiveH + topExtra)
                                   / canvasSize.H;
                // A canvas wider than tall that was not made taller for its title (a panel's plot fills its pane) would push the
                // disc off the bottom: there the disc gives up the title's room.
                if (viewportY + fracH > 1)
                {
                    side  = Math.Max(1, canvasSize.H * (1 - viewportY) - (ComplexBottomMargin + bearings + rulers) * effectiveH);
                    fracW = side / canvasSize.W;
                    fracH = side / canvasSize.H;
                }

                return new PlotRect(
                    0.5 - fracW / 2,
                    viewportY,
                    fracW,
                    fracH);
            }
            // Rect: the X label lives in the bottom margin, and a "plot versus" plot can need MORE
            // than one row there (one per trace, when their X quantities differ). Give the extra
            // rows their room by shrinking the plot box rather than letting them fall off the
            // canvas — capped, so a 20-trace plot cannot squeeze the box to nothing.
            if (plot.PlotType == PlotType.Rect && plot.XLabelsDiffer
                && canvasSize.W > 0 && canvasSize.H > 0)
            {
                int rows = plot.XLabelTraces.Count;
                if (rows > 1)
                {
                    double lw   = Math.Min(canvasSize.W, canvasSize.H) / 200.0;
                    double rowH = plot.Axes.FontSizeTicks * 0.9 * lw * 1.25 / canvasSize.H;
                    var v = plot.Axes.Viewport;
                    double shrink = Math.Min((rows - 1) * rowH, v.Height * 0.4);
                    return new PlotRect(v.X, v.Y, v.Width, v.Height - shrink);
                }
            }
            return plot.Axes.Viewport;
        }

        // ---- Draw — top-level entry point -------------------------------

        public static void Draw(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Plot                 plot,
            PlotDetail           detail,
            RenderTheme          theme,
            bool                 showFilePrefix   = true,
            float                watermarkOpacity = 0.06f,
            HashSet<Marker>?     selectedMarkers  = null,
            SKColor              selectionColor   = default,
            float                zoomLevel        = 1f,
            VswrReadout?         vswrReadout      = null,
            Func<Trace, string?>? aliasFor        = null,
            bool?                 alwaysShowSource = null,
            Action<SKCanvas, TransformSet>? overlay = null,
            TrialLayerCache?      trialCache      = null,
            bool                  drawCard        = true,
            HoverReadout?         hoverReadout    = null,
            Marker?               hoveredMarker   = null)
        {
            // The card (Plot.Card): the plot sits on the panel display controls and marker boxes are drawn on, under
            // everything else, for every plot kind — fitted to what the plot draws (PlotCanvasGeometry.CardSpan). A host
            // that draws label strips beside the canvas draws the card itself, wide enough for them (drawCard false).
            if (drawCard && plot.Card && canvasSize.W > 2 && canvasSize.H > 2)
            {
                var (cl, cr) = PlotCanvasGeometry.CardSpan(plot, canvasSize.W, canvasSize.H);
                CardStyle.Draw(canvas, theme, new SKRect((float)cl, 0, (float)cr, (float)canvasSize.H),
                               PlotCanvasGeometry.CardRadius(canvasSize.W, canvasSize.H));
            }

            // ANT-10: the 3D pattern surface has no world window, so it leaves BEFORE
            // BuildTransforms — the same seam, and for the same reason, as the Table above it
            // (brief-antenna-10-pattern-3d.md §2: every plot-kind seam here is an early return or an
            // additive switch case, never a two-armed if).
            if (plot.PlotType == PlotType.Surface3D)
            {
                SurfaceRenderer.Draw(canvas, canvasSize, plot, detail, theme,
                    aliasFor:         aliasFor,
                    alwaysShowSource: alwaysShowSource);
                return;
            }

            if (plot.PlotType == PlotType.Table)
            {
                TableRenderer.Draw(canvas, canvasSize, plot, theme,
                    zoomLevel:       zoomLevel,
                    showFilePrefix:  showFilePrefix,
                    selectedMarkers: selectedMarkers,
                    selectionColor:  selectionColor);
                return;
            }

            var tf = BuildTransforms(plot, canvasSize);

            // ---- Grid ----
            switch (plot.PlotType)
            {
                case PlotType.Rect:
                    var categories = plot.XCategories();
                    AxesRenderer.DrawRectGrid(canvas, canvasSize, plot, tf, detail, theme,
                                              xCategories: categories?.Labels, xCategoryFirst: categories?.First ?? 1);
                    AxesRenderer.DrawExtraAxes(canvas, canvasSize, plot, tf, detail, theme);
                    break;
                case PlotType.Polar:
                    AxesRenderer.DrawPolarGrid(canvas, canvasSize, plot.Axes, tf, theme, plot.PatternScale,
                                               plot.ShowPolarAngleLabels);
                    break;
                case PlotType.Smith:
                    AxesRenderer.DrawSmithGrid(canvas, canvasSize, plot.Axes, tf, theme,
                                               plot.ShowSmithAdmittanceGrid, plot.SmithLook);
                    // The rim rings and the rulers under the chart, and the rulers' cursor at each
                    // marker (SmithChartPaper; nothing unless the look switches them on).
                    SmithChartPaper.DrawChrome(canvas, canvasSize, plot, tf, theme);
                    break;
            }

            // ---- Watermark ----
            if (plot.ShowWatermark && watermarkOpacity > 0)
                DrawWatermark(canvas, canvasSize, plot, watermarkOpacity);

            // ---- Clip to plot area (traces + multi-marker lines) ----
            canvas.Save();
            canvas.ClipRect(ViewportClipRect(tf.Viewport, canvasSize));

            // ---- Contour fill pre-pass (under all traces) ---------------
            foreach (var trace in plot.Traces)
            {
                // A trace hidden by a control (brief-ddl-6 R-ddl6-5) is resolved but not drawn.
                if (trace.IsHidden) continue;
                var cd = trace.ContourData;
                if (cd == null) continue;
                if (cd.Grid == null) continue;

                switch (cd.FillType)
                {
                    case ContourFillType.TopoMap:
                        if (cd.Levels.Levels.Length > 0)
                        {
                            var contourPlane = plot.PlotType is PlotType.Smith or PlotType.Polar
                                ? SurfacePlane.Gamma : SurfacePlane.Z;
                            // §1: for Smith/Polar use the disk-covering fill grid so the fill
                            // reaches the circular clip edge; iso-lines use cd.Grid (recommended box).
                            var fillGrid = cd.FillGrid ?? cd.Grid;
                            ContourRenderer.DrawTopoMapFill(canvas, fillGrid, cd.Levels, tf, cd.ColorMap, contourPlane);
                        }
                        break;

                    case ContourFillType.HeatMap:
                        if (cd.Scatter is { } sc)
                            ContourRenderer.DrawHeatMapFill(canvas, canvasSize, sc, tf, cd.ColorMap);
                        // A gain map has no scatter: its heat map is the value itself, in fine bands (GammaMap).
                        else if (cd.FillLevels is { } fine)
                            ContourRenderer.DrawTopoMapFill(canvas, cd.FillGrid ?? cd.Grid, fine, tf, cd.ColorMap, SurfacePlane.Gamma);
                        break;
                }
            }

            // ---- WSProbe margin reference lines (WSP-4 R-wsp4-7) ---------
            //
            //  UNDER the curves, because they are a scale the curve is read against and not
            //  something drawn on top of it. Two, and they say different kinds of thing:
            //
            //   • the run's own MarginThreshold (dashed) — a SETTING, the level below which the run
            //     itself reported the probe as worth looking at;
            //   • the −12 dB floor (lighter) — a FACT: a node with positive resistance on both
            //     sides never reads below it, so anything under that line certifies negative
            //     resistance on one side (WSP-9 §2.2, overview D-16).
            //
            //  Drawn once per distinct level, not once per trace: two margin traces on one plot
            //  share the same floor, and stacking two identical strokes darkens it.
            if (plot.PlotType == PlotType.Rect)
                DrawWspMarginReferenceLines(canvas, canvasSize, plot, tf, theme);

            // ---- WSProbe critical points, on a polar plot (R-wsp4-7) -----
            //
            //  The two families read against DIFFERENT points: a driving-point locus (1/H0, 1/Y0)
            //  is read for a clockwise crossing of the negative real axis about the ORIGIN, and a
            //  loop gain is read about +1. Both are drawn, once, when the plot carries a WSProbe
            //  trace at all — a reader who has to remember which one applies is a reader who will
            //  occasionally use the wrong one.
            if (plot.PlotType == PlotType.Polar && plot.Traces.Any(t => t.IsWspTrace))
                DrawWspCriticalPoints(canvas, tf, theme);

            // ---- The user's hatched limit areas ------------------------------
            //
            //  Under everything a curve draws, ghosts included: an area is the background a curve is
            //  read against.
            if (plot.PlotType == PlotType.Rect)
                LimitAreaRenderer.Draw(canvas, canvasSize, plot, tf, theme);

            // ---- Tuning snapshot ghosts (brief-tuneopt-3 R-to3-9) ----------
            //
            //  UNDER the live curves: the ghost is the "before" a live curve is read against. Each
            //  already carries its own faded opacity and no point markers (SnapshotGhost), so this
            //  is the ordinary trace draw.
            bool plotIsRect = plot.PlotType == PlotType.Rect;
            foreach (var ghost in plot.GhostTraces)
            {
                int whole = canvas.Save();
                canvas.ClipRect(tf.ClipFor(ghost.Slot));
                TraceRenderer.Draw(canvas, canvasSize, ghost, tf, theme,
                    stemMode: plotIsRect && (ghost.IsHarmonicStem || ghost.IsMixIndexStem));
                canvas.RestoreToCount(whole);
            }

            // ---- Traces --------------------------------------------------
            var lastContour = plot.Traces.LastOrDefault(t => t.IsContourTrace && !t.IsHidden);
            foreach (var trace in plot.Traces)
            {
                if (trace.IsHidden) continue;
                if (trace.IsContourTrace)
                {
                    var cd = trace.ContourData!;
                    var polylines = cd.GetPolylines();
                    if (polylines != null && cd.ShowIsoLines)
                        ContourRenderer.DrawIsoLines(
                            canvas, canvasSize, polylines, tf,
                            cd.LineColor, cd.LineColorOverridden, cd.StrokeWidth, cd.ColorMap, cd.FadeLineOpacity);
                    // Labels, points and optima wait for the last contour's lines, so no contour's line crosses them.
                    if (ReferenceEquals(trace, lastContour))
                        DrawContourMarks(canvas, canvasSize, plot, tf);
                    continue;
                }
                // On a Smith or polar plot the viewport is the square that bounds the unit circle, so
                // a curve or a dot ON the rim lost the half of its width outside that square — a thick
                // trajectory along |Γ| = 1, the Smith Chart's load point a hair from the short. There
                // each trace is clipped to the viewport grown by its OWN extent (TraceBleedPx): half
                // its line, or its marker, and a pixel of antialiasing. A zoomed chart's curves then
                // still stop at its edge, at their centre line, rather than running on into the margin.
                float bleed = plot.PlotType.IsComplex() ? TraceBleedPx(trace.Properties, canvasSize) : 0f;
                if (bleed > 0f)
                {
                    var wide = ViewportClipRect(tf.Viewport, canvasSize);
                    wide.Inflate(bleed, bleed);
                    canvas.Restore();
                    canvas.Save();
                    canvas.ClipRect(wide);
                }
                // A trace whose analysis the optimizer is not running is stale (R-to10-7): dimmed.
                bool dim = plot.DimmedTraces.Contains(trace);
                // A trace on an X2 that takes part of the width stays in that part.
                bool inPart = plotIsRect && trace.OnX2 && tf.X2Part is not null;
                if (inPart) { canvas.Save(); canvas.ClipRect(tf.ClipFor(trace.Slot)); }
                if (dim) canvas.SaveLayer(DimPaint);
                // Bars and steps (brief-yield-8 R-ya8-1) are a Rect plot's; elsewhere the style is inert.
                if (plotIsRect && trace.DrawsBars)
                    StatisticsRenderer.DrawBars(canvas, canvasSize, trace, tf, theme, plot.FreqUnits);
                // A family or scatter drawn by trial (brief-yield-9): pass/fail, band, nominal, selection.
                else if (TrialRenderer.Handles(trace))
                    TrialRenderer.Draw(canvas, canvasSize, trace, plot, tf, theme, trialCache);
                else
                {
                    // brief NZ-2: a stability circle (stab_circle) shades its unstable side, under the line.
                    if (plot.PlotType == PlotType.Smith && trace.StableSide != 0)
                        TraceRenderer.ShadeUnstableSide(canvas, trace, tf, theme);
                    // A stability circle's unstable side, or a noise circle's inside, where the trace asks for it.
                    else if (plot.PlotType == PlotType.Smith && trace.ShadeRegion)
                    {
                        if (trace.IsStabilityCircle) TraceRenderer.ShadeUnstableCircles(canvas, trace, tf, theme);
                        else TraceRenderer.ShadeUnstableSide(canvas, trace, tf, theme, inside: true);
                    }
                    TraceRenderer.Draw(canvas, canvasSize, trace, tf, theme,
                        stemMode: plotIsRect && (trace.IsHarmonicStem || trace.IsMixIndexStem));
                }
                if (plotIsRect && trace.NormalFit is not null)
                    StatisticsRenderer.DrawNormalFit(canvas, canvasSize, trace, plot, tf, theme);
                if (dim) canvas.Restore();
                if (inPart) canvas.Restore();
                if (bleed > 0f)
                {
                    canvas.Restore();
                    canvas.Save();
                    canvas.ClipRect(ViewportClipRect(tf.Viewport, canvasSize));
                }
            }

            // ---- The goals' spec lines (brief-yield-8 R-ya8-3) --------------
            //
            //  Above the curves: a limit is what a curve is judged against, and a histogram's bars would hide one
            //  drawn beneath them.
            if (plotIsRect && plot.SpecLinesOn)
                StatisticsRenderer.DrawSpecLines(canvas, canvasSize, plot, tf, theme);

            // ---- The overlay seam (brief-smith-5-chart.md R-smith5-6) ----
            //
            //  HERE, and not after this method returns, because the z-order is the requirement: an
            //  overlay draws ABOVE the trajectories and BELOW the markers (harmonicaRF's own rule,
            //  docs/design/smith-chart.md §5.4), and the markers are drawn further down.
            //
            //  ITS CLIP IS ITS OWN. On a Smith or polar plot the viewport is the square that bounds
            //  the unit circle, so a gripper on a node near |Γ| = 1 — a shunt L of a few hundred pH
            //  sits a hair from the short — lost the half of its ring outside that square. There the
            //  clip is the viewport grown by OverlayBleedPx, which is a ring and its stroke. A
            //  rectangular plot keeps the viewport exactly: its overlays (a filter mask, a lasso)
            //  draw lines that run to the plot's edge and must stop there.
            //
            //  It is an Action rather than an interface because nothing below the firewall may name
            //  a control's seam: what arrives here is already bound to the canvas and the transform
            //  of THIS frame, which is IPlotOverlay's first rule seen from the other side.
            canvas.Restore();
            if (overlay is not null)
            {
                var overlayClip = ViewportClipRect(tf.Viewport, canvasSize);
                if (plot.PlotType.IsComplex()) overlayClip.Inflate(OverlayBleedPx, OverlayBleedPx);
                canvas.Save();
                canvas.ClipRect(overlayClip);
                overlay(canvas, tf);
                canvas.Restore();
            }

            if (plot.PlotType == PlotType.Rect)
            {
                canvas.Save();
                canvas.ClipRect(ViewportClipRect(tf.Viewport, canvasSize));
                foreach (var trace in plot.Traces)
                    foreach (var marker in trace.Markers)
                        if (marker.IsMulti && !trace.IsHidden)
                        {
                            canvas.Save();
                            canvas.ClipRect(tf.ClipFor(trace.Slot));
                            MarkerRenderer.DrawMultiMarkerLine(canvas, canvasSize, marker, trace, tf, theme);
                            canvas.Restore();
                        }
                canvas.Restore();
            }

            // ---- Title, x-axis label, and global Y labels ----
            if (detail == PlotDetail.Full)
            {
                if (plot.PlotType == PlotType.Rect)
                    AxesRenderer.DrawTitleAndAxisLabels(canvas, canvasSize, plot, tf, theme, aliasFor, alwaysShowSource);
                else if (plot.PlotType.IsComplex())
                    AxesRenderer.DrawComplexXLabels(canvas, canvasSize, plot, tf, theme);

                // ---- The legend (R-dfr26-6-2): over the curves, under the markers ----
                LegendRenderer.Draw(canvas, canvasSize, plot, tf, theme, aliasFor, alwaysShowSource);
            }

            if (detail == PlotDetail.Full)
            {
                foreach (var trace in plot.Traces)
                    foreach (var marker in trace.Markers)
                    {
                        var viewportClip = tf.ClipFor(trace.Slot);
                        if (trace.IsHidden) continue;
                        var resolvedMarker = plot.ResolveMarker(trace, marker);
                        if (resolvedMarker.Unavailable) continue;
                        if (marker.VswrEnabled && VswrAvailableFor(plot, trace, marker))
                        {
                            var vplane = plot.PlotType is PlotType.Smith or PlotType.Polar
                                ? SurfacePlane.Gamma : SurfacePlane.Z;
                            // Full complex marker reference — never drop the imaginary part, and use
                            // the reference the DISPLAYED data actually carries (MarkerZ0: the
                            // port's own Z0 when the trace's Z0 Override is off).
                            var z0Ref = trace.MarkerZ0 == System.Numerics.Complex.Zero
                                ? new System.Numerics.Complex(50.0, 0.0)
                                : trace.MarkerZ0;
                            canvas.Save();
                            canvas.ClipRect(viewportClip);
                            MarkerRenderer.DrawVswrLocus(canvas, canvasSize, marker, trace, tf, vplane, z0Ref);
                            canvas.Restore();
                        }
                        // The marker glyph is clipped to the plot box, like the trace it is
                        // attached to. Panning moves a marker's DATA POINT out of view; drawn
                        // unclipped its triangle and name kept going, over the tick labels and
                        // outside the axes entirely. On Smith/Polar the viewport is the SQUARE
                        // that bounds the chart circle, so this clip still lets a marker sit in
                        // the corners outside the circle — which is what those plots want. A marker whose
                        // point IS in view keeps its glyph above the top edge (MarkerRenderer.GlyphClip).
                        canvas.Save();
                        canvas.ClipRect(MarkerRenderer.GlyphClip(viewportClip, resolvedMarker, trace, tf, canvasSize));
                        MarkerRenderer.DrawSymbol(canvas, canvasSize, resolvedMarker, trace, tf, theme,
                            isSelected:     selectedMarkers?.Contains(marker) ?? false,
                            selectionColor: selectionColor,
                            isHovered:      ReferenceEquals(hoveredMarker, marker));
                        canvas.Restore();
                    }

                // ---- Live VSWR drag readout (unclipped — must not be cut off near the edge) ----
                if (vswrReadout is { } ro)
                {
                    using var font  = new SKFont(SkiaFonts.PlexRegular,
                                                 (float)(Math.Min(canvasSize.W, canvasSize.H) * 0.0224));
                    // Theme text colour — the SAME one MarkerInfoBox draws its lines in. It was a
                    // hardcoded black, which is invisible against a dark-theme plot background.
                    using var paint = new SKPaint { Color = theme.TextColor, IsAntialias = true };
                    canvas.DrawText(ro.Text, ro.PointerPx.X + 10f, ro.PointerPx.Y - 10f,
                                    SKTextAlign.Left, font, paint);
                }

            }
            if (hoverReadout is { } hoverPreview)
                DrawHoverReadout(canvas, canvasSize, theme, hoverPreview);
        }

        private static void DrawHoverReadout(SKCanvas canvas, (double W, double H) canvasSize,
            RenderTheme theme, HoverReadout readout)
        {
            const float fontSize = 12;
            const float padding = 8;
            const float lineHeight = 17;
            float maxTextWidth = (float)Math.Min(300, canvasSize.W - 2 * padding - 8);
            if (maxTextWidth <= 0) return;

            var lines = readout.Lines
                .SelectMany(line => MarkerTableRenderer.WrapText(line, maxTextWidth))
                .Take(8).ToList();
            if (lines.Count == 0) return;

            using var font = new SKFont(SkiaFonts.PlexRegular, fontSize);
            using var bold = new SKFont(SkiaFonts.PlexBold, fontSize);
            using var fallback = new SKFont(SkiaFonts.DejaVuRegular, fontSize);
            using var fallbackBold = new SKFont(SkiaFonts.DejaVuBold, fontSize);
            using var text = new SKPaint { Color = theme.TextColor, IsAntialias = true };
            using var fill = new SKPaint { Color = theme.BackgroundColor.WithAlpha(245), Style = SKPaintStyle.Fill };
            using var border = new SKPaint { Color = theme.BorderColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1 };

            float contentWidth = 0;
            for (int line = 0; line < lines.Count; line++)
                contentWidth = Math.Max(contentWidth, RendererText.MeasureTextWithFallback(lines[line],
                    line == 0 ? bold : font, line == 0 ? fallbackBold : fallback));
            float width = Math.Min((float)canvasSize.W - 8, contentWidth + 2 * padding);
            float height = lines.Count * lineHeight + 2 * padding;
            float x = readout.PointerPx.X + 14;
            float y = readout.PointerPx.Y + 14;
            if (x + width > canvasSize.W - 4) x = readout.PointerPx.X - width - 14;
            if (y + height > canvasSize.H - 4) y = readout.PointerPx.Y - height - 14;
            x = Math.Clamp(x, 4, (float)canvasSize.W - width - 4);
            y = Math.Clamp(y, 4, (float)canvasSize.H - height - 4);

            var rect = new SKRect(x, y, x + width, y + height);
            canvas.DrawRoundRect(rect, 4, 4, fill);
            canvas.DrawRoundRect(rect, 4, 4, border);
            for (int line = 0; line < lines.Count; line++)
                RendererText.DrawLeftTextWithFallback(canvas, lines[line], x + padding,
                    y + padding + fontSize + line * lineHeight, line == 0 ? bold : font,
                    line == 0 ? fallbackBold : fallback, text);
        }

        // §6.1: VSWR locus is available only when the marker has a well-defined Z/Γ value.
        //  - Smith/Polar plot: any marker on a complex plane qualifies.
        //  - Rect plot: only a contour marker (Z-plane); ordinary Rect traces are Cartesian (no Z/Γ).
        //  - Table excluded (tables don't reach this renderer path).
        internal static bool VswrAvailableFor(Plot plot, Trace trace, Marker marker)
        {
            if (plot.PlotType is PlotType.Smith or PlotType.Polar) return true;
            if (plot.PlotType == PlotType.Rect) return trace.IsContourTrace;
            return false;
        }

        // ---- Viewport clip rect -----------------------------------------

        /// <summary>How far past the viewport an overlay on a Smith or polar plot may draw, in canvas pixels:
        /// a gripper ring's radius and its hovered stroke, so a handle on the rim is whole.</summary>
        public const float OverlayBleedPx = 6f;

        /// <summary>What every visible contour draws over the iso-lines: all the labels, then each one's points and optima.</summary>
        private static void DrawContourMarks(SKCanvas canvas, (double W, double H) canvasSize, Plot plot, TransformSet tf)
        {
            var contours = plot.Traces.Where(t => t.IsContourTrace && !t.IsHidden).Select(t => t.ContourData!).ToList();
            var optima   = contours.SelectMany(cd => ContourRenderer.OptimaCentres(cd, tf)).ToList();
            foreach (var cd in contours)
                if (cd.ShowIsoLines && cd.DrawLabels && cd.GetPolylines() is { } polylines)
                    ContourRenderer.DrawIsoLineLabels(canvas, canvasSize, polylines, tf, cd.LabelBackground,
                        cd.LabelForeground, cd.LabelSpacing, (float)cd.LevelFontSize, cd.FadeLineOpacity, optima);
            foreach (var cd in contours)
            {
                if (cd.DisplayGridPoints && cd.Scatter is { } points)
                    ContourRenderer.DrawGridPoints(canvas, canvasSize, points, tf, cd.GridPointColor, (float)cd.GridPointSize);
                ContourRenderer.DrawOptimaMarkers(canvas, cd, tf, canvasSize);
            }
        }

        /// <summary>
        /// How far past the viewport one trace on a Smith or polar plot may draw: half its line, or its
        /// marker (a glyph's corner, and its outline), whichever reaches further — TraceRenderer's own
        /// sizes, which scale with the canvas — plus a pixel of antialiasing.
        /// </summary>
        public static float TraceBleedPx(TraceProperties props, (double W, double H) canvas)
        {
            float lw   = (float)(Math.Min(canvas.W, canvas.H) / 200.0);
            float line = props.LineEnabled   ? lw * (float)props.LineWidth / 2f : 0f;
            float mark = props.MarkerEnabled ? lw * ((float)props.MarkerSize * 1.5f + 0.25f) : 0f;
            float b    = MathF.Max(line, mark);
            return float.IsFinite(b) && b > 0f ? b + 1f : 0f;
        }

        public static SKRect ViewportClipRect(PlotRect viewport, (double W, double H) canvas)
        {
            float l = (float)(viewport.X                    * canvas.W);
            float t = (float)(viewport.Y                    * canvas.H);
            float r = (float)((viewport.X + viewport.Width) * canvas.W);
            float b = (float)((viewport.Y + viewport.Height)* canvas.H);
            return new SKRect(l, t, r, b);
        }

        // ---- Watermark --------------------------------------------------

        /// <summary>The origin and +1 as small reference marks on a polar plot carrying a WSProbe
        /// trace. See the call site for why both.</summary>
        private static void DrawWspCriticalPoints(SKCanvas canvas, TransformSet tf, RenderTheme theme)
        {
            using var paint = new SKPaint
            {
                Color = theme.TickColor.WithAlpha(150), StrokeWidth = 1f,
                IsAntialias = true, Style = SKPaintStyle.Stroke,
            };
            foreach (double re in new[] { 0.0, 1.0 })
            {
                var p = tf.PrimaryToCanvas(re, 0.0);
                canvas.DrawLine(p.X - 4f, p.Y, p.X + 4f, p.Y, paint);
                canvas.DrawLine(p.X, p.Y - 4f, p.X, p.Y + 4f, paint);
            }
        }

        /// <summary>
        /// The threshold and the −12 dB floor beneath every WSProbe margin trace on a rectangular
        /// plot. No-op when the plot carries none. See the call site for what each line means.
        /// </summary>
        private static void DrawWspMarginReferenceLines(
            SKCanvas canvas, (double W, double H) canvasSize, Plot plot, TransformSet tf,
            RenderTheme theme)
        {
            var drawn = new HashSet<(double Level, YAxisId Axis, SKRect Part, bool Dashed)>();

            foreach (var trace in plot.Traces)
            {
                if (!trace.ShowsWspMarginReferenceLines) continue;

                // The floor first, so the dashed threshold draws over it when the run set −12.
                Line(trace, WspMarginFloorDb, dashed: false, alpha: 70);
                if (double.IsFinite(trace.WspMarginThresholdDb))
                    Line(trace, trace.WspMarginThresholdDb, dashed: true, alpha: 140);
            }

            void Line(Trace trace, double db, bool dashed, byte alpha)
            {
                double level = trace.WspMarginLevelInDisplayUnits(db);
                if (!double.IsFinite(level)) return;
                var clip = tf.ClipFor(trace.Slot);      // across what the trace is drawn in
                if (!drawn.Add((level, trace.YAxisId, clip, dashed))) return;

                var p0 = tf.ToCanvas(0, level, trace.Slot);
                if (p0.Y < clip.Top || p0.Y > clip.Bottom) return;   // outside the framed window

                using var paint = new SKPaint
                {
                    Color       = theme.TickColor.WithAlpha(alpha),
                    StrokeWidth = 1f,
                    IsAntialias = true,
                    Style       = SKPaintStyle.Stroke,
                };

                if (!dashed)
                {
                    canvas.DrawLine(clip.Left, p0.Y, clip.Right, p0.Y, paint);
                    return;
                }

                // The dash is drawn as SEGMENTS rather than through SKPathEffect.CreateDash,
                // because Skia's SVG device does not honour a path effect on a stroke: the line
                // simply does not appear in the file, while the identical call renders on the PNG
                // and PDF backends. Emitting the geometry keeps the three exports agreeing, which
                // is the property `render`'s own byte-identity gate rests on.
                const float on = 5f, off = 4f;
                for (float x = clip.Left; x < clip.Right; x += on + off)
                    canvas.DrawLine(x, p0.Y, Math.Min(x + on, clip.Right), p0.Y, paint);
            }
        }

        /// <summary>
        /// The floor a passive node cannot go below (WSP-9 §2.2): with positive resistance on both
        /// sides of the node the margin is bounded below by 0.25, which is −12 dB at overview
        /// D-16's convention. Below it, one side presents negative resistance.
        /// </summary>
        public const double WspMarginFloorDb = -12.0;

        private static void DrawWatermark(
            SKCanvas             canvas,
            (double W, double H) canvasSize,
            Plot                 plot,
            float                opacity)
        {
            const string text = "circuitRF";
            float size = (float)(canvasSize.W * 0.45 * (text.Length <= 3 ? 1.0 : 0.5));

            using var font  = new SKFont(SkiaFonts.PlexBold, size);
            using var paint = new SKPaint
            {
                Color       = RenderTheme.WithOpacity(SKColors.Gray, opacity),
                IsAntialias = true
            };

            double vpCx = (plot.Axes.Viewport.X + plot.Axes.Viewport.Width  / 2) * canvasSize.W;
            double vpCy = (plot.Axes.Viewport.Y + plot.Axes.Viewport.Height / 2) * canvasSize.H;

            float tw = font.MeasureText(text);
            canvas.DrawText(text,
                (float)(vpCx - tw / 2),
                (float)(vpCy + size / 3),
                SKTextAlign.Left, font, paint);
        }
    }
}

// ================================================================
//  SmithChartPaper.cs  —  the Smith chart as printed chart paper
//
//  Everything SmithChartLook switches on that is not the Normal grid: the
//  other grid densities, the rings round the rim and the rulers under the
//  chart (docs/design/smith-chart.md §5.4a). AxesRenderer.DrawSmithGrid draws
//  the Normal grid exactly as it always has and calls in here for the rest.
//
//  The regional density ("Paper") follows the idea of py-microwave's
//  Smithpaper (github.com/sfpeik/py-microwave, MIT): regions bounded at
//  0, 0.2, 0.5, 1, 2, 5, 10, 20, 50, each with its own step, and a line is
//  drawn across a neighbouring region only where it is also a line of that
//  region's coarser step. The arithmetic here is written for this file.
// ================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CircuitRF.Design.Smith;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay
{
    /// <summary>One constant-value line of a density level: r = <see cref="Value"/> for x in
    /// [<see cref="From"/>, <see cref="To"/>], and the same numbers for x = ±<see cref="Value"/> over r.
    /// <see cref="To"/> may be infinite — the line runs into Γ = 1.</summary>
    public readonly record struct SmithGridLine(double Value, double From, double To, bool Major);

    public static class SmithChartPaper
    {
        // ── layout ───────────────────────────────────────────────────────────────────────────────
        //
        //  Fractions of min(W, H), the same unit PlotRenderer's complex-plot margins are in. The rings
        //  take a band on EVERY side, as the polar bearings do; the rulers take rows BELOW the disc.
        //  Both come out of the viewport, so the disc shrinks to make room and nothing is drawn over the
        //  legend, the label rows or the marker boxes.

        /// <summary>One rim ring's radial band.</summary>
        public const double RingBandFraction = 0.042;

        /// <summary>One ruler scale's row.</summary>
        public const double RulerRowFraction = 0.05;

        /// <summary>The gap between the disc (or its rings) and the first ruler row.</summary>
        public const double RulerGapFraction = 0.02;

        /// <summary>The look a plot draws with: its own on a Smith chart, the default on anything else.</summary>
        public static SmithChartLook LookOf(Plot plot)
            => plot is { PlotType: PlotType.Smith } ? plot.SmithLook : SmithChartLook.Default;

        /// <summary>The margin the rings take on every side.</summary>
        public static double RingMargin(Plot plot) => LookOf(plot).RingCount * RingBandFraction;

        /// <summary>The margin the rulers take below the disc.</summary>
        public static double RulerMargin(Plot plot)
        {
            int n = LookOf(plot).RulerCount;
            return n == 0 ? 0.0 : RulerGapFraction + n * RulerRowFraction;
        }

        /// <summary>How far below the disc's box the X-label rows start: past the rings and the rulers.
        /// Zero on every chart that has neither, which is every chart before this existed.</summary>
        internal static float BottomDropPx(Plot plot, float lw)
            => (float)((RingMargin(plot) + RulerMargin(plot)) * 200.0 * lw);

        // ── the scales (pure; the tests read these) ──────────────────────────────────────────────

        /// <summary>Wavelengths toward the generator at angle-of-Γ <paramref name="phiDeg"/>:
        /// (180° − φ)/720°, in [0, 0.5). Γ angle 180° is 0 λ, 0° is 0.25 λ.</summary>
        public static double WavelengthsTowardGenerator(double phiDeg) => Wrap((180.0 - phiDeg) / 720.0);

        /// <summary>Wavelengths toward the load: (180° + φ)/720°, in [0, 0.5).</summary>
        public static double WavelengthsTowardLoad(double phiDeg) => Wrap((180.0 + phiDeg) / 720.0);

        private static double Wrap(double lambda)
        {
            double w = lambda % 0.5;
            if (w < 0) w += 0.5;
            return Math.Abs(w - 0.5) < 1e-12 ? 0.0 : w;
        }

        public static double VswrOf(double mag)           => (1.0 + mag) / (1.0 - mag);
        public static double ReturnLossDbOf(double mag)   => -20.0 * Math.Log10(mag);
        public static double MismatchLossDbOf(double mag) => -10.0 * Math.Log10(1.0 - mag * mag);

        public static double MagnitudeOfVswr(double vswr)          => double.IsPositiveInfinity(vswr) ? 1.0 : (vswr - 1.0) / (vswr + 1.0);
        public static double MagnitudeOfReturnLossDb(double rl)    => double.IsPositiveInfinity(rl) ? 0.0 : Math.Pow(10.0, -rl / 20.0);
        public static double MagnitudeOfMismatchLossDb(double ml)  => double.IsPositiveInfinity(ml) ? 1.0 : Math.Sqrt(1.0 - Math.Pow(10.0, -ml / 10.0));

        /// <summary>A line's electrical length in wavelengths at <paramref name="frequencyHz"/>, from its
        /// length in degrees at its own reference frequency.</summary>
        public static double LineWavelengths(double electricalDeg, double frequencyHz, double referenceHz)
            => referenceHz > 0 ? electricalDeg * frequencyHz / referenceHz / 360.0 : double.NaN;

        // ── C1: the grid densities ───────────────────────────────────────────────────────────────

        /// <summary>The region boundaries the Fine and Paper grids are built on — and their heavier
        /// MAJOR lines.</summary>
        public static IReadOnlyList<double> Regions { get; } = [0, 0.2, 0.5, 1, 2, 5, 10, 20, 50];

        /// <summary>The step inside each region (between <see cref="Regions"/>[i] and [i+1]).</summary>
        private static readonly double[] PaperSteps = [0.01, 0.02, 0.05, 0.1, 0.2, 1, 2, 10];
        private static readonly double[] FineSteps  = [0.05, 0.1, 0.1, 0.2, 1, 5, 10, 30];

        /// <summary>The Coarse grid: three lines each way, the whole way round.</summary>
        private static readonly double[] CoarseValues = [0.5, 1, 2];

        /// <summary>
        /// The level <paramref name="density"/> draws at a unit-disc radius of <paramref name="unitPxR"/>
        /// canvas pixels. Auto follows the zoom; every other level is itself.
        /// </summary>
        public static SmithGridDensity Resolve(SmithGridDensity density, double unitPxR)
            => density != SmithGridDensity.Auto ? density
             : unitPxR < 110 ? SmithGridDensity.Coarse
             : unitPxR < 380 ? SmithGridDensity.Normal
             : unitPxR < 900 ? SmithGridDensity.Fine
             :                 SmithGridDensity.Paper;

        /// <summary>
        /// The constant-value lines of a non-Normal level, each with the stretch of the other
        /// coordinate it is drawn across. The Normal level is AxesRenderer's own pair of tables and is
        /// not repeated here.
        /// </summary>
        public static IReadOnlyList<SmithGridLine> Lines(SmithGridDensity level)
        {
            if (level == SmithGridDensity.Coarse)
                return [.. CoarseValues.Select(v => new SmithGridLine(v, 0, double.PositiveInfinity, true))];

            double[] steps = level switch
            {
                SmithGridDensity.Paper => PaperSteps,
                SmithGridDensity.Fine  => FineSteps,
                _ => throw new ArgumentOutOfRangeException(nameof(level)),
            };

            var lines = new List<SmithGridLine>();
            for (int seg = 0; seg < steps.Length; seg++)
            {
                double lo = Regions[seg], hi = Regions[seg + 1];
                int    n  = (int)Math.Round((hi - lo) / steps[seg]);
                for (int k = 0; k < n; k++)
                {
                    double v = Math.Round(lo + k * steps[seg], 9);
                    if (v == 0) continue;                       // r = 0 is the outline, x = 0 the real axis

                    // A region bound is a MAJOR line and runs the whole way, as the Normal grid's do.
                    if (Regions.Contains(v))
                    {
                        lines.Add(new SmithGridLine(v, 0, double.PositiveInfinity, true));
                        continue;
                    }

                    // Across region j a value is drawn where it is a multiple of the COARSER of the two
                    // regions' steps, which for j above its own is region j's step. Steps grow
                    // outwards, so where it stops being one it stops for good.
                    double to = Regions[seg + 1];
                    for (int j = seg + 1; j < steps.Length; j++)
                    {
                        if (!IsMultiple(v, steps[j])) break;
                        to = Regions[j + 1];
                    }
                    lines.Add(new SmithGridLine(v, 0, to, false));
                }
            }
            lines.Add(new SmithGridLine(Regions[^1], 0, double.PositiveInfinity, true));
            return lines;
        }

        /// <summary>The numbers a non-Normal level prints, in the order they are placed — which is a
        /// priority, since a number landing on one already placed is dropped.</summary>
        internal static IReadOnlyList<double> LabelValues(SmithGridDensity level) => level switch
        {
            SmithGridDensity.Coarse => [1, 0.5, 2],
            SmithGridDensity.Fine   => [1, 0.5, 2, 0.2, 5, 10, 20, 50, 0.3, 0.4, 0.6, 0.7, 0.8, 0.9, 1.4, 1.8, 3, 4],
            _                       => [1, 0.5, 2, 0.2, 5, 10, 20, 50, 0.1, 0.3, 0.4, 0.6, 0.7, 0.8, 0.9,
                                        1.2, 1.4, 1.6, 1.8, 3, 4],
        };

        private static bool IsMultiple(double v, double step)
        {
            double q = v / step;
            return Math.Abs(q - Math.Round(q)) < 1e-6;
        }

        /// <summary>A level's arcs, built ONCE in the Γ plane and cached: a frame transforms them to the
        /// canvas, which is a pass over the points rather than a rebuild, so panning a Paper chart costs
        /// what panning any path does.</summary>
        private sealed record Geometry(SKPath Minor, SKPath Major, SKPath Outside);

        private static readonly ConcurrentDictionary<(SmithGridDensity Level, int Sign), Lazy<Geometry>> Cache = new();

        private static Geometry GeometryFor(SmithGridDensity level, int sign)
            => Cache.GetOrAdd((level, sign), k => new Lazy<Geometry>(() => Build(k.Level, k.Sign))).Value;

        /// <summary>The negative-r circles and the outer reaches of the reactance arcs — what a zoomed-out
        /// or compressed chart shows outside |Γ| = 1. The same values the Normal grid draws there.</summary>
        private static readonly double[] OutsideR = [-0.5, -0.8, -1.2, -1.5, -2, -2.5, -3, -4, -7, -12];
        private static readonly double[] OutsideX = [0.2, 0.5, 1, 2, 5, 10];

        private static Geometry Build(SmithGridDensity level, int s)
        {
            var minor = new SKPath();
            var major = new SKPath();
            foreach (var line in Lines(level))
            {
                var path = line.Major ? major : minor;
                AddResistance(path, s, line.Value, line.From, line.To);
                AddReactance (path, s, line.Value, line.From, line.To);
            }

            var outside = new SKPath();
            foreach (double r in OutsideR)
            {
                double rad = Math.Abs(1.0 / (1.0 + r));
                outside.AddCircle((float)(s * (1.0 - 1.0 / (1.0 + r))), 0f, (float)rad);
            }
            foreach (double x in OutsideX)
                AddReactance(outside, s, x, double.NegativeInfinity, 0);
            return new Geometry(minor, major, outside);
        }

        /// <summary>Γ of z, reflected through the centre for the admittance family.</summary>
        private static Complex G(int s, Complex z) => s * ((z - 1.0) / (z + 1.0));

        private static double Finite(double v) => double.IsPositiveInfinity(v) ? 1e12 : double.IsNegativeInfinity(v) ? -1e12 : v;

        private static double Mid(double a, double b)
            => double.IsInfinity(b) ? (double.IsInfinity(a) ? 0 : a + Math.Max(1.0, Math.Abs(a)))
             : double.IsInfinity(a) ? b - Math.Max(1.0, Math.Abs(b))
             : 0.5 * (a + b);

        /// <summary>The constant-r circle r = <paramref name="r"/> for x in ±[<paramref name="x0"/>,
        /// <paramref name="x1"/>].</summary>
        private static void AddResistance(SKPath path, int s, double r, double x0, double x1)
        {
            double cx = s * r / (1.0 + r), rad = 1.0 / (1.0 + r);
            double Angle(double x) { var g = G(s, new Complex(r, Finite(x))); return Math.Atan2(g.Imaginary, g.Real - cx) * 180.0 / Math.PI; }
            double a = Angle(x0), m = Angle(Mid(x0, x1)), b = Angle(x1);
            AddArcThrough(path, cx, 0, rad, a, m, b);
            AddArcThrough(path, cx, 0, rad, -a, -m, -b);         // x < 0, the mirror image
        }

        /// <summary>The constant-reactance arcs x = ±<paramref name="x"/> for r in [<paramref name="r0"/>,
        /// <paramref name="r1"/>].</summary>
        private static void AddReactance(SKPath path, int s, double x, double r0, double r1)
        {
            double cx = s * 1.0, cy = s / x, rad = 1.0 / x;
            double Angle(double r) { var g = G(s, new Complex(Finite(r), x)); return Math.Atan2(g.Imaginary - cy, g.Real - cx) * 180.0 / Math.PI; }
            double a = Angle(r0), m = Angle(Mid(r0, r1)), b = Angle(r1);
            AddArcThrough(path, cx,  cy, rad, a, m, b);
            AddArcThrough(path, cx, -cy, rad, -a, -m, -b);
        }

        /// <summary>The arc of one circle from angle <paramref name="a"/> to <paramref name="b"/>
        /// (degrees, from +x towards +y — Skia's own convention in the path's coordinates) that passes
        /// through <paramref name="m"/>.</summary>
        private static void AddArcThrough(SKPath path, double cx, double cy, double rad, double a, double m, double b)
        {
            static double Norm(double d) { d %= 360.0; return d < 0 ? d + 360.0 : d; }
            double toM = Norm(m - a), toB = Norm(b - a);
            double sweep = toM <= toB ? toB : toB - 360.0;
            if (Math.Abs(sweep) < 1e-4) return;
            var oval = new SKRect((float)(cx - rad), (float)(cy - rad), (float)(cx + rad), (float)(cy + rad));
            path.AddArc(oval, (float)a, (float)sweep);
        }

        /// <summary>The Γ-plane → canvas map of <paramref name="tf"/>'s primary axes, as a matrix.</summary>
        private static SKMatrix GammaToCanvas(TransformSet tf)
            => new((float)tf.Primary.XScale, 0, (float)tf.Primary.XOffset,
                   0, (float)tf.Primary.YScale, (float)tf.Primary.YOffset,
                   0, 0, 1);

        /// <summary>
        /// Strokes a non-Normal level's grid: each family's minor lines and major lines are ONE path and
        /// ONE draw each, for the reason AxesRenderer gives — a crossing inside one draw is a single
        /// stroke's tone, where N draws composite N times and the grid goes dark where it is busiest.
        /// </summary>
        internal static void DrawGrid(SKCanvas canvas, TransformSet tf, SmithGridDensity level,
                                      bool impedance, bool admittance, SKColor zColor, SKColor yColor,
                                      float sw, double alpha, bool outside)
        {
            var m = GammaToCanvas(tf);
            // Admittance first, under the impedance family, as the Normal grid stacks them.
            if (admittance) StrokeFamily(canvas, GeometryFor(level, -1), m, level, yColor, sw, alpha, outside);
            if (impedance)  StrokeFamily(canvas, GeometryFor(level, +1), m, level, zColor, sw, alpha, outside);
        }

        private static void StrokeFamily(SKCanvas canvas, Geometry g, SKMatrix m, SmithGridDensity level,
                                         SKColor color, float sw, double alpha, bool outside)
        {
            // Paper's fine lines are lighter and thinner than the region bounds; Coarse has only majors.
            (double minorW, double minorA, double majorW) = level switch
            {
                SmithGridDensity.Paper => (0.55, 0.65, 1.6),
                SmithGridDensity.Fine  => (0.8,  0.8,  1.4),
                _                      => (1.0,  1.0,  1.0),
            };

            // A minor line is never wider than one device pixel: at that width Skia draws a stroke as a
            // hairline with its coverage folded into alpha, which is cheaper than stroking an outline, and
            // a Paper grid has hundreds of minor arcs. Measured (SmithChartLookTests.FrameTimes, 800 px):
            // Paper zoomed in 4x 10.5 -> 3.1 ms a frame, Paper with rings and rulers 26.7 -> 16.5 ms.
            // A vector export's device pixel is its own unit.
            double minor = Math.Min(sw * minorW, 1.0 / Math.Max(1e-3, Math.Abs(canvas.TotalMatrix.ScaleX)));

            void Stroke(SKPath src, double width, double aFactor)
            {
                if (src.IsEmpty) return;
                using var p = new SKPath();
                src.Transform(m, p);
                using var paint = new SKPaint
                {
                    Color       = color.WithAlpha((byte)Math.Clamp(alpha * aFactor * 255.0, 0, 255)),
                    StrokeWidth = (float)width,
                    Style       = SKPaintStyle.Stroke,
                    StrokeCap   = SKStrokeCap.Butt,
                    IsAntialias = true,
                };
                canvas.DrawPath(p, paint);
            }

            Stroke(g.Minor, minor, minorA);
            if (outside) Stroke(g.Outside, minor, minorA);
            Stroke(g.Major, sw * majorW, 1.0);
        }

        // ── C3: the rings round the rim ──────────────────────────────────────────────────────────

        /// <summary>One tick on a ring: where it is (angle of Γ, degrees), whether it is a major one, and
        /// its number.</summary>
        internal readonly record struct RingTick(double PhiDeg, bool Major, string? Label);

        internal static IEnumerable<RingTick> AngleTicks(int labelEvery)
        {
            for (int a = -178; a <= 180; a += 2)
                yield return new RingTick(a, a % 10 == 0,
                    a % labelEvery == 0 ? a.ToString(CultureInfo.InvariantCulture) : null);
        }

        /// <summary>Ticks every 0.002 λ, majors every 0.01 λ, numbers every <paramref name="labelEvery"/>
        /// thousandths.</summary>
        internal static IEnumerable<RingTick> WavelengthTicks(bool towardGenerator, int labelEvery)
        {
            for (int k = 0; k < 250; k++)
            {
                double lambda = k * 0.002;
                double phi    = towardGenerator ? 180.0 - 720.0 * lambda : 720.0 * lambda - 180.0;
                bool   major  = k % 5 == 0;
                yield return new RingTick(phi, major,
                    k * 2 % labelEvery == 0 ? lambda.ToString("0.00", CultureInfo.InvariantCulture) : null);
            }
        }

        /// <summary>
        /// The rings, inside out: the angle of Γ, then wavelengths toward the generator, then toward the
        /// load. One routine draws all three; a ring is its ticks, its numbers and a caption at the
        /// bottom saying which scale it is.
        /// </summary>
        internal static void DrawRings(SKCanvas canvas, (double W, double H) canvasSize, Plot plot,
                                       TransformSet tf, RenderTheme theme)
        {
            var look = LookOf(plot);
            if (look.RingCount == 0) return;

            float lw    = AxesRenderer.LineWidth(canvasSize);
            float band  = (float)(RingBandFraction * 200.0 * lw);
            var   ctr   = tf.PrimaryToCanvas(0.0, 0.0);
            float unitR = Math.Abs(tf.PrimaryToCanvas(1.0, 0.0).X - ctr.X);
            float rim   = (float)(unitR * look.OuterGamma);
            if (!(rim > 0) || !float.IsFinite(rim)) return;

            using var font     = new SKFont(SkiaFonts.PlexRegular, (float)(plot.Axes.FontSizeTicks * 0.68 * lw));
            using var fallback = new SKFont(SkiaFonts.DejaVuRegular, font.Size);
            using var ink      = new SKPaint { Color = theme.TextColor, IsAntialias = true };
            using var line     = new SKPaint
            {
                Color = theme.TextColor.WithAlpha(170), StrokeWidth = Math.Max(0.5f, lw * 0.35f),
                Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Butt,
            };

            // The rings go wherever the disc goes, and a zoomed-in disc's rim is off the plot: they are
            // kept to the box the viewport reserved for them, so they never reach the title or the rows.
            // The outermost circle is drawn ON that box's edge, so the box takes its stroke too: clipped at
            // the band, the outer half of the line (and its antialiasing) was cut flat where the circle
            // touches the box.
            float reach = band * look.RingCount + line.StrokeWidth + 1f;
            var clip = SKRect.Inflate(PlotRenderer.ViewportClipRect(tf.Viewport, canvasSize), reach, reach);
            canvas.Save();
            canvas.ClipRect(clip);

            // (ticks, label steps to try, how many degrees one step is, the widest number, caption)
            var rings = new List<(Func<int, IEnumerable<RingTick>> Ticks, int[] Steps, double DegPerStep, string Widest, string Caption)>();
            if (look.RingAngle)           rings.Add((AngleTicks, [10, 20, 30, 90], 1.0, "-170", "∠Γ (degrees)"));
            if (look.RingTowardGenerator) rings.Add((e => WavelengthTicks(true, e),  [10, 20, 50], 0.72, "0.00", "wavelengths toward generator →"));
            if (look.RingTowardLoad)      rings.Add((e => WavelengthTicks(false, e), [10, 20, 50], 0.72, "0.00", "← wavelengths toward load"));

            font.GetFontMetrics(out var fm);
            float capH = -fm.Ascent * 0.72f;

            for (int i = 0; i < rings.Count; i++)
            {
                float rIn  = rim + i * band;
                float rMid = rIn + band * 0.62f;
                var (ticks, steps, degPerStep, widest, caption) = rings[i];

                // The finest numbering whose numbers do not touch: the arc between two numbers has to
                // hold one of them with room to spare. (0.001 λ is 0.72° of the chart.)
                int   labelEvery = steps[^1];
                float sample     = RendererText.MeasureTextWithFallback(widest, font, fallback);
                foreach (int st in steps)
                    if (rMid * st * degPerStep * Math.PI / 180.0 > sample * 1.25f) { labelEvery = st; break; }

                // The caption sits at the bottom of its ring and the numbers there give way to it.
                float capW     = RendererText.MeasureTextWithFallback(caption, font, fallback);
                double capHalf = (capW * 0.5 + sample) / rMid * 180.0 / Math.PI;

                using var tickPath = new SKPath();
                foreach (var t in ticks(labelEvery))
                {
                    double rad = t.PhiDeg * Math.PI / 180.0;
                    float  ux  = (float)Math.Cos(rad), uy = (float)-Math.Sin(rad);
                    float  len = band * (t.Major ? 0.32f : 0.18f);
                    tickPath.MoveTo(ctr.X + ux * rIn, ctr.Y + uy * rIn);
                    tickPath.LineTo(ctr.X + ux * (rIn + len), ctr.Y + uy * (rIn + len));

                    if (t.Label is null || AngleFrom(t.PhiDeg, -90.0) < capHalf) continue;
                    DrawAlongRing(canvas, t.Label, ctr, rMid, t.PhiDeg, capH, font, fallback, ink);
                }
                canvas.DrawPath(tickPath, line);
                canvas.DrawCircle(ctr.X, ctr.Y, rIn + band, line);
                DrawCaption(canvas, caption, ctr, rMid, capH, font, fallback, ink);
            }
            canvas.Restore();
        }

        /// <summary>A ring's caption, centred at the bottom of the ring and bent along it a word at a time:
        /// straight, a caption as wide as these would cross the ring's own edges at its ends.</summary>
        private static void DrawCaption(SKCanvas canvas, string caption, SKPoint ctr, float r, float capH,
                                        SKFont font, SKFont fallback, SKPaint ink)
        {
            var   words = caption.Split(' ');
            float space = RendererText.MeasureTextWithFallback(" ", font, fallback);
            var   width = words.Select(w => RendererText.MeasureTextWithFallback(w, font, fallback)).ToArray();
            double degPerPx = 180.0 / Math.PI / r;
            double at = -90.0 - (width.Sum() + space * (words.Length - 1)) / 2.0 * degPerPx;   // left to right
            for (int i = 0; i < words.Length; i++)
            {
                DrawAlongRing(canvas, words[i], ctr, r, at + width[i] / 2.0 * degPerPx, capH, font, fallback, ink);
                at += (width[i] + space) * degPerPx;
            }
        }

        private static double AngleFrom(double a, double b)
        {
            double d = Math.Abs(a - b) % 360.0;
            return d > 180.0 ? 360.0 - d : d;
        }

        /// <summary>Text centred on the ring at angle <paramref name="phiDeg"/>, its baseline along the
        /// ring and turned so it never reads upside down.</summary>
        private static void DrawAlongRing(SKCanvas canvas, string text, SKPoint ctr, float r, double phiDeg,
                                          float capH, SKFont font, SKFont fallback, SKPaint ink)
        {
            double rad = phiDeg * Math.PI / 180.0;
            float  x   = ctr.X + (float)Math.Cos(rad) * r;
            float  y   = ctr.Y - (float)Math.Sin(rad) * r;
            double rot = 90.0 - phiDeg;
            rot = ((rot + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
            if (rot > 90.0)  rot -= 180.0;
            if (rot < -90.0) rot += 180.0;

            float w = RendererText.MeasureTextWithFallback(text, font, fallback);
            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateDegrees((float)rot);
            RendererText.DrawLeftTextWithFallback(canvas, text, -w / 2f, capH / 2f, font, fallback, ink);
            canvas.Restore();
        }

        // ── C4: the rulers under the chart ───────────────────────────────────────────────────────

        /// <summary>One ruler scale: its name, its ticks as (value, |Γ|, numbered).</summary>
        internal sealed record RulerScale(string Name, IReadOnlyList<(string Text, double Mag, bool Major)> Ticks);

        internal static IReadOnlyList<RulerScale> RulerScales(SmithChartLook look)
        {
            static string N(double v) => double.IsPositiveInfinity(v) ? "∞" : v.ToString("0.##", CultureInfo.InvariantCulture);
            var list = new List<RulerScale>();
            if (look.RulerVswr)
            {
                double[] major = [1, double.PositiveInfinity, 2, 3, 5, 1.5, 10, 1.2, 4, 20];
                double[] minor = [1.1, 1.3, 1.4, 1.6, 1.7, 1.8, 1.9, 2.5, 6, 7, 8, 9, 15];
                list.Add(new("VSWR", [.. major.Select(v => (N(v), MagnitudeOfVswr(v), true)),
                                      .. minor.Select(v => ("", MagnitudeOfVswr(v), false))]));
            }
            if (look.RulerReturnLoss)
            {
                double[] major = [0, double.PositiveInfinity, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 15, 20, 30, 9];
                var minor = Enumerable.Range(1, 19).Select(k => k * 0.5).Where(v => v % 1 != 0).Concat([11.0, 14, 25]);
                list.Add(new("RL (dB)", [.. major.Select(v => (N(v), MagnitudeOfReturnLossDb(v), true)),
                                         .. minor.Select(v => ("", MagnitudeOfReturnLossDb(v), false))]));
            }
            if (look.RulerGamma)
            {
                list.Add(new("|Γ|", [.. Enumerable.Range(0, 51).Select(k => k % 5 == 0
                                         ? ((k / 50.0).ToString("0.0", CultureInfo.InvariantCulture), k / 50.0, true)
                                         : ("", k / 50.0, false))]));
            }
            if (look.RulerMismatchLoss)
            {
                double[] major = [0, double.PositiveInfinity, 1, 3, 0.5, 0.2, 2, 5, 10, 0.1];
                double[] minor = [0.05, 0.3, 0.4, 0.7, 1.5, 4, 6, 7, 8];
                list.Add(new("ML (dB)", [.. major.Select(v => (N(v), MagnitudeOfMismatchLossDb(v), true)),
                                         .. minor.Select(v => ("", MagnitudeOfMismatchLossDb(v), false))]));
            }
            return list;
        }

        /// <summary>
        /// Where |Γ| = <paramref name="mag"/> falls on the rulers, in canvas X: the rulers run from the
        /// disc's left rim (|Γ| = 1) to its centre (|Γ| = 0) at the FITTED chart's scale, so a distance
        /// taken off the chart with dividers reads straight off them.
        /// </summary>
        public static float RulerX(Plot plot, TransformSet tf, (double W, double H) canvasSize, double mag)
        {
            var (cx, unitR) = RulerFrame(plot, tf, canvasSize);
            return (float)(cx - mag * unitR);
        }

        private static (double Cx, double UnitR) RulerFrame(Plot plot, TransformSet tf, (double W, double H) canvasSize)
        {
            double left  = tf.Viewport.X * canvasSize.W;
            double right = (tf.Viewport.X + tf.Viewport.Width) * canvasSize.W;
            return (0.5 * (left + right), 0.5 * (right - left) / LookOf(plot).OuterGamma);
        }

        /// <summary>
        /// The rulers, one row per scale, under the disc and its rings, and a cursor across all of them
        /// at each of <paramref name="cursors"/> (|Γ| values: the plot's markers, and a host's own —
        /// the Smith Chart tool's selected node).
        /// </summary>
        internal static void DrawRulers(SKCanvas canvas, (double W, double H) canvasSize, Plot plot,
                                        TransformSet tf, RenderTheme theme, IEnumerable<double> cursors)
        {
            var look   = LookOf(plot);
            var scales = RulerScales(look);
            if (scales.Count == 0) return;

            float lw  = AxesRenderer.LineWidth(canvasSize);
            float row = (float)(RulerRowFraction * 200.0 * lw);
            float vpBottom = (float)((tf.Viewport.Y + tf.Viewport.Height) * canvasSize.H);
            float top = vpBottom + (float)((RingMargin(plot) + RulerGapFraction) * 200.0 * lw);
            var (cx, unitR) = RulerFrame(plot, tf, canvasSize);
            if (!(unitR > 0)) return;

            using var font     = new SKFont(SkiaFonts.PlexRegular, (float)(plot.Axes.FontSizeTicks * 0.68 * lw));
            using var fallback = new SKFont(SkiaFonts.DejaVuRegular, font.Size);
            using var ink      = new SKPaint { Color = theme.TextColor, IsAntialias = true };
            using var line     = new SKPaint
            {
                Color = theme.TextColor.WithAlpha(170), StrokeWidth = Math.Max(0.5f, lw * 0.35f),
                Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Butt,
            };
            font.GetFontMetrics(out var fm);

            float x1 = (float)cx, x0 = (float)(cx - unitR);
            for (int i = 0; i < scales.Count; i++)
            {
                float baseY = top + i * row + row * 0.3f;
                using var path = new SKPath();
                path.MoveTo(x0, baseY);
                path.LineTo(x1, baseY);

                var placed = new List<(float L, float R)>();
                foreach (var (text, mag, major) in scales[i].Ticks)
                {
                    if (!(mag >= 0 && mag <= 1)) continue;
                    float x = (float)(cx - mag * unitR);
                    path.MoveTo(x, baseY);
                    path.LineTo(x, baseY + row * (major ? 0.22f : 0.12f));
                    if (text.Length == 0) continue;

                    float w = RendererText.MeasureTextWithFallback(text, font, fallback);
                    float l = x - w / 2f, r = x + w / 2f, pad = font.Size * 0.35f;
                    if (placed.Any(p => l - pad < p.R && r + pad > p.L)) continue;
                    placed.Add((l, r));
                    RendererText.DrawLeftTextWithFallback(canvas, text, l, baseY + row * 0.22f - fm.Ascent, font, fallback, ink);
                }
                canvas.DrawPath(path, line);
                RendererText.DrawLeftTextWithFallback(canvas, scales[i].Name, x1 + font.Size,
                    baseY + row * 0.22f - fm.Ascent * 0.5f, font, fallback, ink);
            }

            // The cursor: one line through every scale, so all four readings of one |Γ| are read
            // straight down it.
            using var cursorPaint = new SKPaint
            {
                Color = RenderTheme.SelectionColorFallback, StrokeWidth = Math.Max(1f, lw * 0.6f),
                Style = SKPaintStyle.Stroke, IsAntialias = true,
            };
            float yTop = top, yBottom = top + scales.Count * row;
            foreach (double mag in cursors)
            {
                if (!(mag >= 0 && mag <= 1)) continue;
                float x = (float)(cx - mag * unitR);
                canvas.DrawLine(x, yTop, x, yBottom, cursorPaint);
            }
        }

        /// <summary>
        /// The rings and the rulers of <paramref name="plot"/>'s look, with the rulers' cursor at every
        /// marker on a shown trace and at every point the host named (<see cref="Plot.SmithRulerCursors"/>).
        /// Nothing on a chart whose look has neither.
        /// </summary>
        public static void DrawChrome(SKCanvas canvas, (double W, double H) canvasSize, Plot plot,
                                      TransformSet tf, RenderTheme theme)
        {
            var look = LookOf(plot);
            if (look.RingCount == 0 && look.RulerCount == 0) return;

            DrawRings(canvas, canvasSize, plot, tf, theme);
            if (look.RulerCount == 0) return;

            var cursors = plot.SmithRulerCursors.Select(g => g.Magnitude).ToList();
            foreach (var trace in plot.Traces)
                if (!trace.IsHidden)
                    foreach (var marker in trace.Markers)
                    {
                        var at = trace.GetMarkerDataLocation(marker);
                        cursors.Add(Math.Sqrt((double)at.X * at.X + (double)at.Y * at.Y));
                    }
            DrawRulers(canvas, canvasSize, plot, tf, theme, cursors);
        }
    }
}

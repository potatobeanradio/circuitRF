using System;
using System.Collections.Generic;
using System.Numerics;
using CircuitRF.Design.Matching;
using CircuitRF.Design.Smith;
using CircuitRF.Render.DataDisplay;
using SkiaSharp;

namespace CircuitRF.Render.Smith;

/// <summary>
/// The impedance callout at each node of a cascade — a small box beside the node, tied to it by a
/// leader line in the node's own colour, saying what the network looks like at that point.
/// </summary>
/// <remarks>
/// <para><b>One drawing, three callers</b>: the Smith Chart tool's overlay, its headless render, and
/// the Match Designer's Smith panel. Each passes the scene it already built, so a callout always
/// names the node the chart drew.</para>
///
/// <para><b>Placement is cheap and deterministic.</b> Each box tries eight directions around its
/// node, starting with the one pointing away from the chart's centre, at a few increasing distances,
/// and takes the first spot that is inside the plot and clear of every node and every box already
/// placed. When nothing is clear it takes the first candidate; the leader still says which node a
/// box belongs to. A node that repeats an earlier node's place and text gets no second box.</para>
/// </remarks>
public static class SmithNodeCallouts
{
    private const float FontSize   = 9f;
    private const float BaseLw     = 2.0f;
    private const float NodeClear  = 6f;
    private const float FirstGap   = 10f;
    private const float RingStep   = 14f;
    private const int   Rings      = 4;

    /// <summary>Draws one callout per node of <paramref name="scene"/>, or nothing when
    /// <paramref name="mode"/> is Off.</summary>
    /// <param name="z0Ohm">The chart's reference impedance — what "normalised" is normalised to.</param>
    /// <param name="markNodes">Put a dot on each node. A caller that already draws a gripper there
    /// passes false.</param>
    public static void Draw(SKCanvas canvas, TransformSet tf, RenderTheme theme, SmithChartScene scene,
                            double z0Ohm, SmithNodeCallout mode, bool inOhms, bool markNodes)
    {
        if (mode == SmithNodeCallout.Off || scene.Nodes.Count == 0
            || scene.NodeGamma.Count != scene.Nodes.Count) return;

        float lw    = AxesRenderer.LineWidth((tf.CanvasSize.W, tf.CanvasSize.H));
        float scale = lw / BaseLw;
        float padX  = 4f * scale, padY = 3f * scale;

        using var font   = new SKFont(SkiaFonts.PlexRegular, FontSize * scale);
        using var text   = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = theme.TextColor };
        using var bg     = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill,
                                         Color = theme.BackgroundColor.WithAlpha(215) };
        using var border = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Stroke,
                                         StrokeWidth = 0.75f, Color = theme.GridColor };
        using var leader = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
        using var dot    = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };

        font.GetFontMetrics(out var m);
        float lineH = m.Descent - m.Ascent;

        var vp     = tf.Viewport;
        var bounds = new SKRect((float)(vp.X * tf.CanvasSize.W), (float)(vp.Y * tf.CanvasSize.H),
                                (float)((vp.X + vp.Width)  * tf.CanvasSize.W),
                                (float)((vp.Y + vp.Height) * tf.CanvasSize.H));
        var centre = tf.PrimaryToCanvas(0.0, 0.0);

        // The nodes that can be drawn, and every one of them an obstacle from the start.
        var at    = new List<(int K, SKPoint P)>();
        var taken = new List<SKRect>();
        float clear = NodeClear * scale;
        for (int k = 0; k < scene.Nodes.Count; k++)
        {
            var g = scene.NodeGamma[k];
            if (!double.IsFinite(g.Real) || !double.IsFinite(g.Imaginary)) continue;
            var p = tf.PrimaryToCanvas(g.Real, g.Imaginary);
            if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) continue;
            at.Add((k, p));
            taken.Add(new SKRect(p.X - clear, p.Y - clear, p.X + clear, p.Y + clear));
        }

        var said = new List<(SKPoint P, string Text)>();
        foreach (var (k, p) in at)
        {
            var lines = Lines(scene.Nodes[k].Z, z0Ohm, mode, inOhms);

            // A node that lands where an earlier one did, saying the same thing — a resonator handing
            // back the impedance it was given — gets its dot but not a second box.
            string joined = string.Join("\n", lines);
            bool repeat = said.Exists(s => s.Text == joined && SKPoint.Distance(s.P, p) < clear);
            said.Add((p, joined));
            float w = 0f;
            foreach (var l in lines) w = Math.Max(w, font.MeasureText(l));
            float halfW = w / 2f + padX, halfH = lines.Count * lineH / 2f + padY;

            var colour = theme.TraceColor(scene.Nodes[k].ElementIndex < 0
                ? SmithPlotBuilder.ReadingColor
                : SmithPlotBuilder.ColorFor(scene.Nodes[k].ElementIndex));
            if (markNodes)
            {
                dot.Color = colour;
                canvas.DrawCircle(p, 2.5f * scale, dot);
            }
            if (repeat) continue;

            var box = Place(p, centre, halfW, halfH, scale, bounds, taken);
            taken.Add(box);
            leader.Color = colour;
            // The leader starts at the node's dot, or outside the gripper ring a caller drew there.
            var end = new SKPoint(Math.Clamp(p.X, box.Left, box.Right), Math.Clamp(p.Y, box.Top, box.Bottom));
            var   v   = end - p;
            float len = v.Length, skip = markNodes ? 0f : SmithChartChrome.RingRadius;
            if (len > skip) canvas.DrawLine(p + new SKPoint(v.X * skip / len, v.Y * skip / len), end, leader);

            canvas.DrawRect(box, bg);
            canvas.DrawRect(box, border);
            float y = box.Top + padY - m.Ascent;
            foreach (var l in lines)
            {
                canvas.DrawText(l, box.Left + padX, y, SKTextAlign.Left, font, text);
                y += lineH;
            }
        }
    }

    /// <summary>
    /// What one callout says: <c>z = r + jx</c> normalised to <paramref name="z0Ohm"/>, or
    /// <c>Z = R + jX Ω</c>; and with <see cref="SmithNodeCallout.ZAndY"/> a second line with the
    /// admittance, <c>y = g + jb</c> or <c>Y = G + jB mS</c>. Three significant digits.
    /// </summary>
    public static IReadOnlyList<string> Lines(Complex z, double z0Ohm, SmithNodeCallout mode, bool inOhms)
    {
        if (mode == SmithNodeCallout.Off) return [];
        var zs = inOhms ? z : z / z0Ohm;
        string zLine = (inOhms ? "Z = " : "z = ") + Rect(zs) + (inOhms && IsFinite(zs) ? " Ω" : "");
        if (mode == SmithNodeCallout.Z) return [zLine];

        // Y = 1/Z; in ohms mode the admittance reads in millisiemens.
        var ys = Invert(zs) * (inOhms ? 1e3 : 1.0);
        string yLine = (inOhms ? "Y = " : "y = ") + Rect(ys) + (inOhms && IsFinite(ys) ? " mS" : "");
        return [zLine, yLine];
    }

    private static bool IsFinite(Complex c) => double.IsFinite(c.Real) && double.IsFinite(c.Imaginary);

    private static Complex Invert(Complex z) =>
        z == Complex.Zero ? new Complex(double.PositiveInfinity, 0)
        : !IsFinite(z)    ? Complex.Zero
        : 1.0 / z;

    private static string Rect(Complex c)
    {
        if (!IsFinite(c)) return "∞";
        // Arithmetic noise on a part that is zero (a matched node's reactance) reads as zero.
        double size = Math.Max(Math.Abs(c.Real), Math.Abs(c.Imaginary));
        double re = Math.Abs(c.Real)      < 1e-9 * size ? 0.0 : c.Real;
        double im = Math.Abs(c.Imaginary) < 1e-9 * size ? 0.0 : c.Imaginary;
        string sign = im < 0 ? " − j" : " + j";
        return MatchValueFormat.Significant(re, 3).Replace('-', '−')
             + sign + MatchValueFormat.Significant(Math.Abs(im), 3);
    }

    private static SKRect Place(SKPoint p, SKPoint centre, float halfW, float halfH, float scale,
                                SKRect bounds, List<SKRect> taken)
    {
        double a0 = Math.Atan2(p.Y - centre.Y, p.X - centre.X);
        if (Math.Abs(p.X - centre.X) + Math.Abs(p.Y - centre.Y) < 1f) a0 = -Math.PI / 2;

        SKRect? first = null;
        for (int ring = 0; ring < Rings; ring++)
        {
            float d = (FirstGap + ring * RingStep) * scale;
            foreach (int step in (ReadOnlySpan<int>)[0, 1, -1, 2, -2, 3, -3, 4])
            {
                double a = a0 + step * Math.PI / 4;
                float ux = (float)Math.Cos(a), uy = (float)Math.Sin(a);
                float cx = p.X + ux * (d + halfW), cy = p.Y + uy * (d + halfH);
                var box = Inside(new SKRect(cx - halfW, cy - halfH, cx + halfW, cy + halfH), bounds);
                first ??= box;
                if (!taken.Exists(r => r.IntersectsWith(box))) return box;
            }
        }
        return first!.Value;
    }

    private static SKRect Inside(SKRect r, SKRect b)
    {
        float dx = r.Left < b.Left ? b.Left - r.Left : r.Right  > b.Right  ? b.Right  - r.Right  : 0f;
        float dy = r.Top  < b.Top  ? b.Top  - r.Top  : r.Bottom > b.Bottom ? b.Bottom - r.Bottom : 0f;
        r.Offset(dx, dy);
        return r;
    }
}

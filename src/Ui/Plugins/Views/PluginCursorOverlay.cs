using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using CircuitRF.Design.Plugins;
using CircuitRF.Render;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.Controls;
using SkiaSharp;

namespace CircuitRF.Ui.Plugins.Views;

/// <summary>
/// A plot's cursors (X4, DOH-3): a vertical line at each named parameter's current value, through the
/// <see cref="IPlotOverlay"/> seam the Smith Chart's grippers use. Dragging one sets its parameter while it moves — the
/// slider's rule: nothing in flight is cancelled and only the newest value waits — and every plot naming the same
/// parameter draws it where the parameter now is, which is how a cursor is shared. The value is clamped to the
/// parameter's range and snapped to a slider's step. The overlay never changes the plot.
/// </summary>
public sealed class PluginCursorOverlay(PluginManifest manifest, PluginViewContext context) : IPlotOverlay
{
    private const float Grab = 5f;
    private static readonly SKColor Colour = new(0xE6, 0x7E, 0x22);

    /// <summary>The plot drawn under it, its cursors, and the factor from base SI to the plot's x display unit.</summary>
    public Plot? Plot { get; set; }
    public IReadOnlyList<PluginPlotCursor> Cursors { get; set; } = [];
    public double XScale { get; set; } = 1;
    private int? _dragging;

    /// <summary>A cursor's x in base SI, from its parameter's current text, or null.</summary>
    public double? ValueOf(PluginPlotCursor c)
    {
        if (context.ValueOf?.Invoke(c.Bind) is not { } text || manifest.Params.FirstOrDefault(p => p.Name == c.Bind) is not { } p) return null;
        return p.Kind == PluginParamKind.Quantity
            ? PluginParams.EvaluateQuantity(text, p.Unit ?? "", null).Value
            : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
    }

    public void Draw(SKCanvas canvas, TransformSet tf, RenderTheme theme)
    {
        if (Plot is null || Cursors.Count == 0) return;
        var win = Plot.Axes.Window;
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, Color = Colour };
        using var font = new SKFont(SkiaFonts.PlexRegular, 10f);
        using var text = new SKPaint { IsAntialias = true, Color = Colour };
        foreach (var c in Cursors)
        {
            if (ValueOf(c) is not { } v) continue;
            var top = tf.PrimaryToCanvas(v * XScale, win.Top);
            var bottom = tf.PrimaryToCanvas(v * XScale, win.Bottom);
            paint.StrokeWidth = _dragging == c.Index ? 2.5f : 1.5f;
            canvas.DrawLine(top, bottom, paint);
            if (c.Label is { Length: > 0 } label)
                canvas.DrawText(label, Math.Min(top.X, bottom.X) + 4, Math.Min(top.Y, bottom.Y) + 12, font, text);
        }
    }

    public object? HitTest(double canvasX, double canvasY, TransformSet tf)
    {
        if (Plot is null || context.SetLive is null) return null;
        var win = Plot.Axes.Window;
        foreach (var c in Cursors)
        {
            if (ValueOf(c) is not { } v) continue;
            var at = tf.PrimaryToCanvas(v * XScale, win.Top);
            if (Math.Abs(at.X - canvasX) <= Grab) return c.Index;
        }
        return null;
    }

    public void DragBegin(object handle) => _dragging = handle as int?;

    public void DragTo(Complex world)
    {
        if (_dragging is not { } i || Cursors.FirstOrDefault(c => c.Index == i) is not { } c) return;
        MoveTo(c, world.Real / XScale);
    }

    /// <summary>Sets cursor <paramref name="c"/>'s parameter to <paramref name="x"/> (base SI), clamped and snapped, as a
    /// drag to there does. Public so a harness can drag one.</summary>
    public void MoveTo(PluginPlotCursor c, double x)
    {
        if (manifest.Params.FirstOrDefault(p => p.Name == c.Bind) is not { } p || context.SetLive is null) return;
        double? Bound(System.Text.Json.JsonElement? e) => e is not { } b ? null
            : b.ValueKind == System.Text.Json.JsonValueKind.Number ? b.GetDouble()
            : PluginParams.EvaluateQuantity(b.GetString() ?? "", p.Unit ?? "", null).Value;
        if (p.SliderStep is > 0 and var step) x = (Bound(p.Min) ?? 0) + Math.Round((x - (Bound(p.Min) ?? 0)) / step) * step;
        if (Bound(p.Min) is { } lo) x = Math.Max(x, lo);
        if (Bound(p.Max) is { } hi) x = Math.Min(x, hi);
        string text = p.Kind == PluginParamKind.Quantity
            ? PluginViews.QuantityText(p, x, new PluginParamContext(null))
            : x.ToString("R", CultureInfo.InvariantCulture);
        context.SetLive(p.Name, text);
    }

    public void DragEnd(bool cancelled) => _dragging = null;
}

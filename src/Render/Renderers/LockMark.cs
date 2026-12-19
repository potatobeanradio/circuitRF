using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>
/// The small padlock drawn beside a LOCKED item's selection — a placed part, a shape or a wire — just outside the
/// top-right corner of what is selected. Selection chrome only, so a picture of the layout is unchanged. One drawing for
/// all three, so a locked item reads the same whatever it is.
/// </summary>
public static class LockMark
{
    /// <param name="unitsPerPixel">Canvas units per device pixel: the mark is a fixed size on screen.</param>
    public static void Draw(SKCanvas canvas, float cornerX, float cornerY, SKColor color, float unitsPerPixel)
    {
        float Px(float device) => device * unitsPerPixel;
        float w = Px(9), h = Px(7), r = Px(3), gap = Px(3);
        // Body just outside the corner, shackle above it.
        float left = cornerX + gap, top = cornerY - gap - h;
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = color };
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = color, StrokeWidth = Px(1.5f) };
        canvas.DrawRoundRect(new SKRect(left, top, left + w, top + h), Px(1), Px(1), fill);
        float cx = left + w / 2;
        using var shackle = new SKPath();
        shackle.MoveTo(cx - r, top);
        shackle.LineTo(cx - r, top - r);
        shackle.ArcTo(new SKRect(cx - r, top - 2 * r, cx + r, top), 180, 180, false);
        shackle.LineTo(cx + r, top);
        canvas.DrawPath(shackle, stroke);
    }
}

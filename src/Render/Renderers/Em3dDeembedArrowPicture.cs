// The vector picture's de-embedding arrows: Em3dDeembedArrow's geometry projected, painted over everything as the 3D view paints it.

using CircuitRF.Engine.Em3d;
using CircuitRF.Render.Scene3D;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>One de-embedding arrow in picture coordinates.</summary>
/// <param name="Unit">A view pixel's length on the page.</param>
public sealed record Em3dSceneDeembedArrow(Uv From, Uv To, IReadOnlyList<(Uv A, Uv B)> Outline, string Label, float Unit)
{
    /// <summary><paramref name="arrows"/> along <paramref name="projection"/>; what is behind its eye is left out.</summary>
    internal static IReadOnlyList<Em3dSceneDeembedArrow> Of(IReadOnlyList<Em3dDeembedArrow> arrows, Em3dProjection projection, float unit)
    {
        bool Ahead(Point3 p) => projection.Ahead(p) >= Em3dProjection.NearFraction * projection.Focal;
        return [.. arrows.Where(a => Ahead(a.From) && Ahead(a.To)).Select(a => new Em3dSceneDeembedArrow(
            projection.Project(a.From), projection.Project(a.To),
            [.. a.Outline.Where(s => Ahead(s.A) && Ahead(s.B)).Select(s => (projection.Project(s.A), projection.Project(s.B)))], a.Label, unit))];
    }

    internal void Paint(SKCanvas canvas, Func<Uv, SKPoint> map, bool textAsPaths)
    {
        var (r, g, b) = Em3dDeembedArrow.Colour;
        var ink = new SKColor(r, g, b);
        float width = Em3dDeembedArrow.OutlineWidth * Unit;
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = ink, StrokeWidth = width };
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = ink };
        using (var dash = SKPathEffect.CreateDash([Em3dDeembedArrow.OutlineDash * width, Em3dDeembedArrow.OutlineGap * width], 0))
        {
            stroke.PathEffect = dash;
            foreach (var (p, q) in Outline) canvas.DrawLine(map(p), map(q), stroke);
            stroke.PathEffect = null;
        }
        SKPoint from = map(From), tip = map(To);
        if (Em3dDeembedArrow.Head(from.X, from.Y, tip.X, tip.Y, Unit) is { } head)
        {
            var neck = new SKPoint((float)head.NeckX, (float)head.NeckY);
            using var path = new SKPath();
            path.AddPoly([tip, new SKPoint((float)head.LeftX, (float)head.LeftY), new SKPoint((float)head.RightX, (float)head.RightY)], close: true);
            var widths = Em3dDeembedArrow.Widths(SKPoint.Distance(from, tip), Unit);
            width = (float)widths.Shaft;
            float halo = 2 * (float)widths.Halo;
            // the page is white whatever the theme
            (stroke.Color, fill.Color, stroke.StrokeWidth) = (SKColors.White, SKColors.White, width + halo);
            canvas.DrawLine(from, neck, stroke);
            stroke.StrokeWidth = halo;
            canvas.DrawPath(path, fill);
            canvas.DrawPath(path, stroke);
            (stroke.Color, fill.Color, stroke.StrokeWidth) = (ink, ink, width);
            using (var dash = SKPathEffect.CreateDash([Em3dDeembedArrow.ShaftDash * width, Em3dDeembedArrow.ShaftGap * width], 0))
            {
                stroke.PathEffect = dash;
                canvas.DrawLine(from, neck, stroke);
                stroke.PathEffect = null;
            }
            canvas.DrawPath(path, fill);
        }
        using var font = new SKFont(SkiaFonts.PlexRegular, Em3dDeembedArrow.LabelSize * Unit);
        // past the tip, on the side the arrow points to, on the view's own label box
        float pad = 4 * Unit, w = font.MeasureText(Label), h = Em3dDeembedArrow.LabelSize * Unit;
        float x = tip.X >= from.X ? tip.X + 2 * pad : tip.X - 2 * pad - w;
        float y = tip.Y > from.Y ? tip.Y + pad + h : tip.Y - 2 * pad;
        fill.Color = new SKColor(250, 250, 252, 215);
        canvas.DrawRoundRect(new SKRect(x - pad, y - h, x + w + pad, y + pad), 3 * Unit, 3 * Unit, fill);
        fill.Color = new SKColor(35, 38, 44);   // not pure black: Skia's SVG device omits that fill
        Em3dText.Draw(canvas, textAsPaths, Label, x, y, SKTextAlign.Left, font, fill);
    }
}

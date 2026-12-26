using CircuitRF.Design.Layout.Em.LineSolver;
using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>Where metres go on the drawing: (<paramref name="CentreX"/>, <paramref name="CentreY"/>) at (<paramref name="AtX"/>, <paramref name="AtY"/>), at a
/// scale of its own along each axis.</summary>
public sealed record LineDrawingFrame(double CentreX, double CentreY, double ScaleX, double ScaleY, float AtX, float AtY, SKRect Plot)
{
    public float X(double metres) => (float)(AtX + (metres - CentreX) * ScaleX);
    public float Y(double metres) => (float)(AtY - (metres - CentreY) * ScaleY);

    /// <summary>All that the drawing shows, which is more than was asked for where its two scales are held together.</summary>
    public LineDrawingView Seen => new(CentreX + (Plot.Left - AtX) / ScaleX, CentreX + (Plot.Right - AtX) / ScaleX,
        CentreY - (Plot.Bottom - AtY) / ScaleY, CentreY - (Plot.Top - AtY) / ScaleY);
}

/// <summary>The part of a cross-section shown, in metres.</summary>
public sealed record LineDrawingView(double XMin, double XMax, double YMin, double YMax);

/// <summary>What can be dragged, which of it the mouse is on or has hold of, and what to write beside that one.</summary>
public sealed record LineDrawingEdit(IReadOnlyList<CrossSectionGrip> Grips, CrossSectionGrip? Hot = null, string? Label = null);

public static partial class LineCrossSectionRenderer
{
    private const float Reach = 6f;

    private static readonly SKColor GripInk = new(0x1E, 0x88, 0xE5);

    /// <summary>The grip at <paramref name="at"/>, or null: an edge before the metal it is of, and the metal before a level through it.</summary>
    public static CrossSectionGrip? GripAt(IReadOnlyList<CrossSectionGrip> grips, LineDrawingFrame frame, SKPoint at)
    {
        CrossSectionGrip? Nearest(CrossSectionGripShape shape, Func<CrossSectionGrip, float> miss) =>
            grips.Where(g => g.Shape == shape).Select(g => (Grip: g, Miss: miss(g))).Where(g => g.Miss <= Reach).OrderBy(g => g.Miss).FirstOrDefault().Grip;

        return Nearest(CrossSectionGripShape.Edge, g => at.Y < frame.Y(g.Y1) - Reach || at.Y > frame.Y(g.Y0) + Reach ? float.MaxValue : Math.Abs(at.X - frame.X(g.X0)))
            ?? Nearest(CrossSectionGripShape.Round, g => Math.Abs(SKPoint.Distance(at, new(frame.X(g.X0), frame.Y(g.Y0))) - (float)(g.Radius * frame.ScaleX)))
            ?? Nearest(CrossSectionGripShape.Pin, g => SKPoint.Distance(at, Handle(g, frame)) <= (g.X1 - g.X0) / 2 * frame.ScaleX ? 0 : float.MaxValue)
            // Just over the metal is its upper face's
            ?? Nearest(CrossSectionGripShape.Body, g => at.X >= frame.X(g.X0) && at.X <= frame.X(g.X1) && at.Y >= frame.Y(g.Y1) - 1.5f && at.Y <= frame.Y(g.Y0) + 4 ? 0 : float.MaxValue)
            ?? Nearest(CrossSectionGripShape.Level, g => at.X < Left(g, frame) || at.X > Right(g, frame) ? float.MaxValue : Math.Abs(at.Y - frame.Y(g.Y0)));
    }

    private static float Left(CrossSectionGrip g, LineDrawingFrame f) => double.IsFinite(g.X0) ? f.X(g.X0) : f.Plot.Left;
    private static float Right(CrossSectionGrip g, LineDrawingFrame f) => double.IsFinite(g.X1) ? f.X(g.X1) : f.Plot.Right;

    private static void DrawGrips(SKCanvas canvas, LineDrawingFrame frame, LineDrawingEdit edit)
    {
        using var fill = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var ink = new SKPaint { Color = GripInk, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f };
        if (edit.Hot is { } on) Mark(on);
        foreach (var g in edit.Grips.Where(g => g.Shape != CrossSectionGripShape.Body))
        {
            var at = Handle(g, frame);
            var box = new SKRect(at.X - 3, at.Y - 3, at.X + 3, at.Y + 3);
            canvas.DrawRect(box, fill);
            canvas.DrawRect(box, ink);
        }
        if (edit.Hot is not { } hot || string.IsNullOrEmpty(edit.Label)) return;

        var end = Handle(hot, frame);
        using var font = new SKFont(SkiaFonts.PlexRegular, 12f);
        float width = font.MeasureText(edit.Label) + 12, x = Math.Clamp(end.X + 10, frame.Plot.Left, Math.Max(frame.Plot.Left, frame.Plot.Right - width));
        float y = end.Y - 30 < frame.Plot.Top - 10 ? end.Y + 10 : end.Y - 30;
        using var card = new SKPaint { Color = GripInk, IsAntialias = true };
        canvas.DrawRoundRect(new SKRect(x, y, x + width, y + 20), 4, 4, card);
        canvas.DrawText(edit.Label, x + 6, y + 14, SKTextAlign.Left, font, fill);

        void Mark(CrossSectionGrip hot)
        {
            using var line = new SKPaint { Color = GripInk, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f };
            var end = Handle(hot, frame);
            switch (hot.Shape)
            {
                case CrossSectionGripShape.Edge: canvas.DrawLine(end.X, frame.Y(hot.Y0) + 5, end.X, frame.Y(hot.Y1) - 5, line); break;
                case CrossSectionGripShape.Level: canvas.DrawLine(Left(hot, frame), end.Y, Right(hot, frame), end.Y, line); break;
                case CrossSectionGripShape.Round: canvas.DrawCircle(frame.X(hot.X0), frame.Y(hot.Y0), (float)(hot.Radius * frame.ScaleX), line); break;
                default:
                    var metal = new SKRect(frame.X(hot.X0), frame.Y(hot.Y1), frame.X(hot.X1), frame.Y(hot.Y0));
                    if (hot.Shape == CrossSectionGripShape.Pin) canvas.DrawOval(metal, line); else canvas.DrawRect(metal, line);
                    break;
            }
        }
    }

    /// <summary>Where a grip's square stands: a level across the board has it near the left, clear of the metal.</summary>
    private static SKPoint Handle(CrossSectionGrip g, LineDrawingFrame f) => g.Shape switch
    {
        CrossSectionGripShape.Round => new(f.X(g.X0), f.Y(g.Y0 + g.Radius)),
        CrossSectionGripShape.Level when !double.IsFinite(g.X0) => new(f.Plot.Left + 0.08f * f.Plot.Width, f.Y(g.Y0)),
        _ => new(f.X((g.X0 + g.X1) / 2), f.Y((g.Y0 + g.Y1) / 2)),
    };
}

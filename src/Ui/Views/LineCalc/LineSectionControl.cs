using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using CircuitRF.Design.Layout.Em;

namespace CircuitRF.Ui.Views.LineCalc;

/// <summary>A part that <see cref="Controls.LineCrossSectionCanvas"/> has no cross-section for, with its dimensions named: its copper
/// from above, a coaxial line, or an array. Not to scale.</summary>
public sealed class LineSectionControl : Control
{
    public static readonly StyledProperty<LineCalcPart> PartProperty =
        AvaloniaProperty.Register<LineSectionControl, LineCalcPart>(nameof(Part));

    /// <summary>The lines and the letters; bound to the theme's text brush.</summary>
    public static readonly StyledProperty<IBrush?> InkProperty =
        AvaloniaProperty.Register<LineSectionControl, IBrush?>(nameof(Ink), Brushes.Gray);

    static LineSectionControl() => AffectsRender<LineSectionControl>(PartProperty, InkProperty);

    public LineCalcPart Part { get => GetValue(PartProperty); set => SetValue(PartProperty, value); }
    public IBrush? Ink { get => GetValue(InkProperty); set => SetValue(InkProperty, value); }

    private static readonly IBrush Copper = new SolidColorBrush(Color.FromRgb(200, 121, 43));
    private static readonly IBrush Dielectric = new SolidColorBrush(Color.FromArgb(110, 90, 165, 110));
    private const double DrawingWidth = 370, DrawingHeight = 180;

    public override void Render(DrawingContext dc)
    {
        double scale = Math.Min(Bounds.Width / DrawingWidth, Bounds.Height / DrawingHeight);
        if (!(scale > 0)) return;
        using var _ = dc.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(
            (Bounds.Width - DrawingWidth * scale) / 2, (Bounds.Height - DrawingHeight * scale) / 2));

        switch (Part)
        {
            case LineCalcPart.Coaxial:
                var centre = new Point(180, 95);
                dc.DrawEllipse(null, new Pen(Copper, 8), centre, 70, 70);
                dc.DrawEllipse(Dielectric, null, centre, 66, 66);
                dc.DrawEllipse(Copper, null, centre, 20, 20);
                Across(dc, 160, 200, 65, "Inner");
                Down(dc, 275, 29, 161, "Outer");
                break;
            case LineCalcPart.CoupledArray:
                dc.FillRectangle(Dielectric, new Rect(20, 80, 300, 60));
                dc.FillRectangle(Copper, new Rect(20, 140, 300, 8));
                Down(dc, 338, 80, 140, "H");
                for (int i = 0; i < 3; i++) dc.FillRectangle(Copper, new Rect(55 + 85 * i, 72, 60, 8));
                Across(dc, 55, 115, 54, "W");
                Across(dc, 115, 140, 54, "S");
                break;
            case LineCalcPart.Curve:
                dc.DrawGeometry(null, new Pen(Copper, 26), Arc(new Point(110, 150), 100, 180, 270));
                dc.DrawLine(new Pen(Ink), new Point(110, 150), new Point(110 - 70.7, 150 - 70.7));
                Label(dc, "R", 80, 100);
                Label(dc, "Angle", 116, 132);
                Down(dc, 122, 37, 63, "W");
                break;
            case LineCalcPart.Taper:
                Fill(dc, Copper, new(40, 45), new(280, 80), new(280, 110), new(40, 145));
                Down(dc, 28, 45, 145, "W1", left: true);
                Down(dc, 294, 80, 110, "W2");
                Across(dc, 40, 280, 28, "L");
                break;
            case LineCalcPart.RadialStub:
                // a 60 degree sector from the apex, cut where it is as wide as the feed
                var apex = new Point(160, 158);
                var sector = new StreamGeometry();
                using (var g = sector.Open())
                {
                    g.BeginFigure(new Point(148, 137.2), true);
                    g.LineTo(new Point(95, 45.4));
                    g.ArcTo(new Point(225, 45.4), new Size(130, 130), 0, false, SweepDirection.Clockwise);
                    g.LineTo(new Point(172, 137.2));
                    g.EndFigure(true);
                }
                dc.DrawGeometry(Copper, null, sector);
                dc.FillRectangle(Copper, new Rect(20, 137.2, 280, 24));
                dc.DrawLine(new Pen(Ink), apex, new Point(240, 48));
                Label(dc, "Ro", 246, 44);
                Across(dc, 148, 172, 128, "W", Brushes.Black);
                Label(dc, "Angle", 141, 72, Brushes.Black);
                break;
            case LineCalcPart.Gap:
                dc.FillRectangle(Copper, new Rect(20, 70, 125, 50));
                dc.FillRectangle(Copper, new Rect(180, 70, 125, 50));
                Across(dc, 145, 180, 56, "S");
                Down(dc, 320, 70, 120, "W");
                break;
        }
    }

    private void Across(DrawingContext dc, double x1, double x2, double y, string name, IBrush? ink = null)
    {
        var pen = new Pen(ink ?? Ink);
        dc.DrawLine(pen, new Point(x1, y), new Point(x2, y));
        dc.DrawLine(pen, new Point(x1, y - 5), new Point(x1, y + 5));
        dc.DrawLine(pen, new Point(x2, y - 5), new Point(x2, y + 5));
        var text = Text(name, ink);
        dc.DrawText(text, new Point((x1 + x2 - text.Width) / 2, y - 7 - text.Height));
    }

    private static void Fill(DrawingContext dc, IBrush brush, params Point[] outline) =>
        dc.DrawGeometry(brush, null, new PolylineGeometry(outline, true));

    private static Geometry Arc(Point centre, double radius, double fromDeg, double toDeg)
    {
        Point At(double deg) => new(centre.X + radius * Math.Cos(deg * Math.PI / 180), centre.Y + radius * Math.Sin(deg * Math.PI / 180));
        var arc = new StreamGeometry();
        using var g = arc.Open();
        g.BeginFigure(At(fromDeg), false);
        g.ArcTo(At(toDeg), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
        g.EndFigure(false);
        return arc;
    }

    private void Label(DrawingContext dc, string name, double x, double y, IBrush? ink = null) => dc.DrawText(Text(name, ink), new Point(x, y));

    private void Down(DrawingContext dc, double x, double y1, double y2, string name, bool left = false)
    {
        var pen = new Pen(Ink);
        dc.DrawLine(pen, new Point(x, y1), new Point(x, y2));
        dc.DrawLine(pen, new Point(x - 5, y1), new Point(x + 5, y1));
        dc.DrawLine(pen, new Point(x - 5, y2), new Point(x + 5, y2));
        var text = Text(name, null);
        dc.DrawText(text, new Point(left ? x - 9 - text.Width : x + 9, (y1 + y2 - text.Height) / 2));
    }

    private FormattedText Text(string name, IBrush? ink) =>
        new(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(TextElement.GetFontFamily(this)), 13, ink ?? Ink);
}

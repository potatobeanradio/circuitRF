using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CircuitRF.Design.Layout.Em;

namespace CircuitRF.Ui.Views.LineCalc;

/// <summary>A part with its dimensions named: its cross-section, or its copper from above. Not to scale.</summary>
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
                dc.DrawEllipse(Copper, null, centre, 74, 74);
                dc.DrawEllipse(Brushes.White, null, centre, 66, 66);
                dc.DrawEllipse(Dielectric, null, centre, 66, 66);
                dc.DrawEllipse(Copper, null, centre, 20, 20);
                Across(dc, 160, 200, 65, "Inner", Brushes.Black);
                Down(dc, 275, 29, 161, "Outer");
                break;
            case LineCalcPart.Stripline:
                dc.FillRectangle(Dielectric, new Rect(20, 40, 300, 100));
                dc.FillRectangle(Copper, new Rect(20, 32, 300, 8));
                dc.FillRectangle(Copper, new Rect(20, 140, 300, 8));
                dc.FillRectangle(Copper, new Rect(130, 86, 80, 8));
                Across(dc, 130, 210, 76, "W");
                Down(dc, 338, 40, 140, "H");
                break;
            case LineCalcPart.CoupledMicrostrip or LineCalcPart.CoupledArray:
                bool array = Part == LineCalcPart.CoupledArray;
                Board(dc);
                for (int i = 0; i < (array ? 3 : 2); i++) dc.FillRectangle(Copper, new Rect((array ? 55 : 95) + 85 * i, 72, 60, 8));
                Across(dc, array ? 55 : 95, array ? 115 : 155, 54, "W");
                Across(dc, array ? 115 : 155, array ? 140 : 180, 54, "S");
                break;
            case LineCalcPart.BroadsideMicrostrip or LineCalcPart.BroadsideStripline:
                bool covered = Part == LineCalcPart.BroadsideStripline;
                dc.FillRectangle(Dielectric, covered ? new Rect(20, 28, 300, 124) : new Rect(20, 70, 300, 82));
                dc.FillRectangle(Copper, new Rect(20, 152, 300, 8));
                if (covered) dc.FillRectangle(Copper, new Rect(20, 20, 300, 8));
                dc.FillRectangle(Copper, new Rect(90, 62, 90, 8));
                dc.FillRectangle(Copper, new Rect(140, 100, 90, 8));
                Across(dc, 90, 180, 50, "W");
                Across(dc, 135, 185, 134, "O");
                Down(dc, 250, 70, 100, "Hs");
                Down(dc, 338, 108, 152, "Hb");
                if (covered) Down(dc, 338, 28, 62, "Ha");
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
            default:
                dc.FillRectangle(Dielectric, new Rect(20, 80, 300, 60));
                dc.FillRectangle(Copper, new Rect(130, 72, 80, 8));
                Across(dc, 130, 210, 54, "W");
                Down(dc, 338, 80, 140, "H");
                if (Part != LineCalcPart.Coplanar) dc.FillRectangle(Copper, new Rect(20, 140, 300, 8));
                if (Part != LineCalcPart.Microstrip)
                {
                    dc.FillRectangle(Copper, new Rect(20, 72, 80, 8));
                    dc.FillRectangle(Copper, new Rect(240, 72, 80, 8));
                    Across(dc, 100, 130, 54, "G");
                    Across(dc, 210, 240, 54, "G");
                }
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

    /// <summary>Microstrip's board: dielectric on its ground, H named.</summary>
    private void Board(DrawingContext dc)
    {
        dc.FillRectangle(Dielectric, new Rect(20, 80, 300, 60));
        dc.FillRectangle(Copper, new Rect(20, 140, 300, 8));
        Down(dc, 338, 80, 140, "H");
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
        new(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), 13, ink ?? Ink);
}

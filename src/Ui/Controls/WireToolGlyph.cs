using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace CircuitRF.Ui.Controls;

/// <summary>The wire tools' icons, one per <see cref="WireToolGlyph.Kind"/>.</summary>
public enum WireGlyph { Wirebond, Profile, Matrix, Angle, Transform, Export, Compare }

/// <summary>
/// A wirebond-themed toolbar icon on a 16 × 16 grid, stroked in the inherited text colour as a Material icon is — so a
/// disabled button greys it and a checked toggle inverts it with no styling of its own. <see cref="WireGlyph.Wirebond"/>
/// is the Settings ▸ Wirebond Defaults icon, drawn from the same paths, and every other glyph is built from its loop.
/// </summary>
public sealed class WireToolGlyph : Control
{
    public static readonly StyledProperty<WireGlyph> KindProperty =
        AvaloniaProperty.Register<WireToolGlyph, WireGlyph>(nameof(Kind));

    public WireGlyph Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    static WireToolGlyph() => AffectsRender<WireToolGlyph>(KindProperty, TextElement.ForegroundProperty);

    public WireToolGlyph() { Width = 16; Height = 16; }

    /// <summary>The Settings topic's wirebond: a ball on the left pad, the loop rising steeply from it and sloping down to
    /// the stitch on the right pad.</summary>
    public const string WirebondLoop = "M3.5,11.5 C3.5,4.5 5.5,2.5 8,3 C10.5,3.5 11.5,7.5 12.5,11.5";
    public const string WirebondPads = "M1,13.5 L6,13.5 M10,13.5 L15,13.5";

    private readonly record struct Stroke(string Data, double Width);
    private readonly record struct Dot(double X, double Y, double R);

    private static (Stroke[] Strokes, Dot[] Dots) Parts(WireGlyph kind) => kind switch
    {
        WireGlyph.Wirebond => ([new(WirebondPads, 2), new(WirebondLoop, 1.4)], [new(3.5, 12, 1.6)]),

        // The loop seen from the side, with its height dimensioned.
        WireGlyph.Profile => ([new("M5,13.5 C5,6 7,3 9.5,3.3 C12,3.6 13.5,8 14.5,13.5", 1.4), new("M4,14.5 L15.5,14.5", 1),
                               new("M1.5,3.3 L1.5,14.5 M0.5,3.3 L2.5,3.3", 1)], []),

        // The inductance matrix: brackets round a grid of entries.
        WireGlyph.Matrix => ([new("M4,1.5 L1.5,1.5 L1.5,14.5 L4,14.5 M12,1.5 L14.5,1.5 L14.5,14.5 L12,14.5", 1.3)],
                             [new(5, 5, 1), new(8, 5, 1), new(11, 5, 1), new(5, 8, 1), new(8, 8, 1), new(11, 8, 1),
                              new(5, 11, 1), new(8, 11, 1), new(11, 11, 1)]),

        // A wire seen from above, swung about its far end.
        WireGlyph.Angle => ([new("M1.5,12.5 L13.5,12.5", 1), new("M13.5,12.5 L4.3,3.3", 1.5),
                             new("M6.5,12.5 A7,7 0 0 1 8.55,7.55", 1.2), new("M6.36,7.74 L8.55,7.55 L8.36,9.74", 1.2)],
                            [new(13.5, 12.5, 1.7)]),

        // A small loop inside a selection's corner handles.
        WireGlyph.Transform => ([new("M1.5,5 L1.5,1.5 L5,1.5 M11,1.5 L14.5,1.5 L14.5,5 M14.5,11 L14.5,14.5 L11,14.5 M5,14.5 L1.5,14.5 L1.5,11", 1.2),
                                 new("M4.5,11.5 C4.5,6.5 6.3,4.8 8,5 C9.8,5.2 10.8,8 11.5,11.5", 1.4)], []),

        // The loop, and an arrow out of it.
        WireGlyph.Export => ([new("M1.5,13 C1.5,6.5 3,4.5 5,4.8 C6.9,5.1 7.8,8.5 8.5,13", 1.4), new("M0.5,14.5 L9.5,14.5", 1),
                              new("M9.5,6.5 L15,6.5 M12.5,4 L15,6.5 L12.5,9", 1.3)], []),

        // The wire (the distributed model) above a coil (the lumped one).
        WireGlyph.Compare => ([new("M2,7.5 C2,3 4.5,1.5 8,1.8 C11.5,2.1 13.5,4 14,7.5", 1.4),
                               new("M1,13.5 L3,13.5 A1.5,1.5 0 0 1 6,13.5 A1.5,1.5 0 0 1 9,13.5 A1.5,1.5 0 0 1 12,13.5 L15,13.5", 1.3)], []),

        _ => ([], []),
    };

    private static readonly Dictionary<string, Geometry> Parsed = [];

    public override void Render(DrawingContext ctx)
    {
        var brush = TextElement.GetForeground(this) ?? Brushes.Gray;
        var (strokes, dots) = Parts(Kind);
        double s = Math.Min(Bounds.Width, Bounds.Height) / 16.0;

        using (ctx.PushTransform(Matrix.CreateScale(s, s)))
        {
            foreach (var stroke in strokes)
            {
                if (!Parsed.TryGetValue(stroke.Data, out var geometry)) Parsed[stroke.Data] = geometry = Geometry.Parse(stroke.Data);
                ctx.DrawGeometry(null, new Pen(brush, stroke.Width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
            }
            foreach (var dot in dots)
                ctx.DrawEllipse(brush, null, new Point(dot.X, dot.Y), dot.R, dot.R);
        }
    }
}

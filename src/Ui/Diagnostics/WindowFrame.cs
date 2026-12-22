using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using CircuitRF.Ui.Theming;
using SkiaSharp;

namespace CircuitRF.Ui.Diagnostics;

/// <summary>
/// A SYNTHETIC window frame drawn around a captured figure.
///
/// <para>Native title bars belong to the operating system and are not in Avalonia's visual tree, so
/// a captured "window" has no frame at all unless the generator draws one. Drawing our own is not a
/// compromise: it renders identically on Windows, macOS and Linux, which is better for the docs than
/// shipping whichever OS the author happened to be sitting at.</para>
///
/// <para>It is deliberately NEUTRAL — a plain bar, a title, three small dots at the trailing edge.
/// It must not read as an imitation of a specific operating system's chrome, so there are no
/// traffic-light colours, no Segoe glyphs and no platform-shaped corners.</para>
///
/// <para>Colours are the docs stylesheet's own surface tokens
/// (<c>docs/user/assets/css/circuitrf-docs.css</c>), so a framed figure sits on the page as if it
/// belonged there. None of them is pure black, which also keeps the frame clear of the Skia
/// black-alpha trap described in <see cref="DocsPaintRemap"/>.</para>
/// </summary>
public sealed class WindowFrame
{
    /// <summary>Height of the synthetic title bar, in the same units as the capture size: about what the operating
    /// systems draw (macOS 28, Windows a little over 30).</summary>
    public const int TitleBarHeight = 28;

    private const double CornerRadius = 8;
    private const double DotDiameter  = 9;

    public string Title { get; }

    private WindowFrame(string title) => Title = title;

    /// <summary>A frame carrying <paramref name="title"/> in its title bar.</summary>
    public static WindowFrame Titled(string title) => new(title);

    /// <summary>
    /// The docs stylesheet's <c>--surface</c> token — what <c>figure.figure .frame</c> is painted in.
    ///
    /// <para><b>Every capture is backed with this, framed or not.</b> Skia's SVG device writes a
    /// zero-alpha fill as an OPAQUE one (it drops <c>fill-opacity</c>), so a transparent window
    /// background serialised as a full-canvas slab: white in the light figures, near-black in the
    /// dark ones. Framed figures hid it under their own body colour; the bare-panel figures — the
    /// snap strip, the Wire Profile, the trace cards — showed a black rectangle behind the panel and
    /// out to the edges of the frame (owner, 2026-08-20). Painting the frame's own colour instead
    /// makes the slab invisible by being correct rather than by being covered.</para>
    /// </summary>
    public static Color DocsSurface(ColorVariant v)
        => v == ColorVariant.Dark ? Color.Parse("#15222D") : Color.Parse("#F6F8FA");

    // Docs-stylesheet surface tokens, light and dark.
    private static (Color Bar, Color Border, Color Text, Color Dot, Color Body) Palette(ColorVariant v)
        => v == ColorVariant.Dark
            ? (Color.Parse("#1C2C39"), Color.Parse("#283A48"), Color.Parse("#9DB0C0"),
               Color.Parse("#3C4E5D"), Color.Parse("#0E1820"))
            : (Color.Parse("#EEF2F5"), Color.Parse("#DCE3EA"), Color.Parse("#5C6B7A"),
               Color.Parse("#C3CDD6"), Color.Parse("#FFFFFF"));

    /// <summary>The title's size and weight, the bar's three dots — one set of numbers for <see cref="Wrap"/> and
    /// <see cref="Draw"/>.</summary>
    public const double TitleFontSize = 12.5;
    private const double DotSpacing = 6;
    private const double DotsRightMargin = 12;

    /// <summary>The border's width, on every side.</summary>
    public const float BorderWidth = 1;

    /// <summary>The size <see cref="Draw"/> paints for content of <paramref name="w"/> x <paramref name="h"/>: a border on
    /// every side and the title bar above.</summary>
    public static SKSize FramedSize(float w, float h)
        => new(w + 2 * BorderWidth, h + TitleBarHeight + 2 * BorderWidth);

    /// <summary>Where <see cref="Draw"/> puts the content's top-left corner.</summary>
    public static SKPoint ContentOrigin => new(BorderWidth, BorderWidth + TitleBarHeight);

    /// <summary>
    /// brief-wsc R-wsc-3 — the same frame as <see cref="Wrap"/>, painted straight onto a canvas around content that cannot
    /// be re-hosted: a window that is on screen. <paramref name="drawContent"/> draws <paramref name="w"/> x
    /// <paramref name="h"/> at the origin, and is clipped to the frame's rounded body. The whole is
    /// <see cref="FramedSize"/>.
    /// </summary>
    /// <param name="titleFace">The face the title is set in: the application's own (Inter SemiBold), which is what
    /// <see cref="Wrap"/>'s TextBlock draws with.</param>
    public void Draw(SKCanvas canvas, float w, float h, ColorVariant variant, SKTypeface titleFace, Action<SKCanvas> drawContent)
    {
        var p = Palette(variant);
        var size = FramedSize(w, h);
        var outer = new SKRoundRect(new SKRect(0, 0, size.Width, size.Height), (float)CornerRadius);
        var innerRect = new SKRect(BorderWidth, BorderWidth, size.Width - BorderWidth, size.Height - BorderWidth);
        var inner = new SKRoundRect(innerRect, (float)CornerRadius - BorderWidth);

        using (var border = new SKPaint { Color = Sk(p.Border), IsAntialias = true })
            canvas.DrawRoundRect(outer, border);

        canvas.Save();
        canvas.ClipRoundRect(inner, SKClipOperation.Intersect, antialias: true);
        using (var body = new SKPaint { Color = Sk(p.Body) })
            canvas.DrawRect(innerRect, body);
        using (var bar = new SKPaint { Color = Sk(p.Bar) })
            canvas.DrawRect(new SKRect(BorderWidth, BorderWidth, size.Width - BorderWidth, BorderWidth + TitleBarHeight), bar);

        using (var font = new SKFont(titleFace, (float)TitleFontSize) { Subpixel = true })
        using (var ink = new SKPaint { Color = Sk(p.Text), IsAntialias = true })
        {
            var m = font.Metrics;
            float baseline = BorderWidth + TitleBarHeight / 2f - (m.Ascent + m.Descent) / 2f;
            canvas.DrawText(Title, size.Width / 2f, baseline, SKTextAlign.Center, font, ink);
        }

        using (var dot = new SKPaint { Color = Sk(p.Dot), IsAntialias = true })
        {
            float r = (float)DotDiameter / 2f, cy = BorderWidth + TitleBarHeight / 2f;
            float cx = size.Width - BorderWidth - (float)DotsRightMargin - r;
            for (int i = 0; i < 3; i++, cx -= (float)(DotDiameter + DotSpacing))
                canvas.DrawCircle(cx, cy, r, dot);
        }

        var origin = ContentOrigin;
        canvas.Translate(origin.X, origin.Y);
        canvas.ClipRect(new SKRect(0, 0, w, h));
        drawContent(canvas);
        canvas.Restore();
    }

    private static SKColor Sk(Color c) => new(c.R, c.G, c.B, c.A);

    /// <summary>
    /// Wrap <paramref name="content"/> (sized <paramref name="w"/> x <paramref name="h"/>) in the
    /// frame. The result is <paramref name="w"/> x (<paramref name="h"/> +
    /// <see cref="TitleBarHeight"/>) — the catalog's stated size is the CONTENT size, and the frame
    /// is added around it, so adding a frame never changes what is inside the figure.
    /// </summary>
    public Control Wrap(Control content, int w, int h, ColorVariant variant)
    {
        var p = Palette(variant);

        var dots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = DotSpacing,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, DotsRightMargin, 0),
        };
        for (int i = 0; i < 3; i++)
            dots.Children.Add(new Ellipse
            {
                Width = DotDiameter, Height = DotDiameter,
                Fill = new SolidColorBrush(p.Dot),
            });

        var bar = new Panel
        {
            Height = TitleBarHeight,
            Background = new SolidColorBrush(p.Bar),
            Children =
            {
                new TextBlock
                {
                    Text = Title,
                    Foreground = new SolidColorBrush(p.Text),
                    FontSize = TitleFontSize,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
                dots,
            },
        };

        content.Width  = w;
        content.Height = h;

        var stack = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Background = new SolidColorBrush(p.Body),
        };
        Grid.SetRow(bar, 0);
        Grid.SetRow(content, 1);
        stack.Children.Add(bar);
        stack.Children.Add(content);

        return new Border
        {
            Width = w,
            Height = h + TitleBarHeight,
            CornerRadius = new CornerRadius(CornerRadius),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(p.Border),
            ClipToBounds = true,
            Child = stack,
        };
    }
}

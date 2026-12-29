using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using CircuitRF.Render;

namespace CircuitRF.Ui.Theming;

/// <summary>
/// The window chrome in the active theme's colours: the optional <c>Ui.*</c> and <c>Plot.Page</c> roles written over the colour keys every
/// control and view already reads. A theme that states none of them leaves the chrome as the platform draws it.
/// </summary>
public static class ThemeChrome
{
    private static ResourceDictionary? _installed;
    private static ColorTheme? _theme;

    /// <summary>Raised on the UI thread once another theme's colours are in place. Light against dark is <c>ActualThemeVariantChanged</c>.</summary>
    public static event Action? Applied;

    /// <summary>Runs <paramref name="sync"/> when the variant changes and when another theme is chosen, for as long as
    /// <paramref name="control"/> is on screen: a plot holds the colours it was given, so both have to hand it new ones.</summary>
    public static void Follow(Control control, Action sync)
    {
        control.ActualThemeVariantChanged += (_, _) => sync();
        void Start() { Applied -= sync; Applied += sync; sync(); }
        void Stop() => Applied -= sync;
        if (control is Window window) { window.Opened += (_, _) => Start(); window.Closed += (_, _) => Stop(); }
        else { control.AttachedToVisualTree += (_, _) => Start(); control.DetachedFromVisualTree += (_, _) => Stop(); }
    }

    /// <summary>Replaces what the last theme installed with what <paramref name="theme"/> states, both variants.</summary>
    public static void Apply(Application app, ColorTheme theme)
    {
        if (ReferenceEquals(theme, _theme)) return;
        _theme = theme;
        var light = Build(theme, ColorVariant.Light);
        var dark  = Build(theme, ColorVariant.Dark);
        if (_installed is { } old) { app.Resources.MergedDictionaries.Remove(old); _installed = null; }
        if (light.Count > 0 || dark.Count > 0) Install(app, theme, light, dark);
        Converters.MessageLevelToColorConverter.SetInfo(theme.Stated(ColorRole.UiAccent, ColorVariant.Dark) is { } c ? Color.FromRgb(c.R, c.G, c.B) : null);
        Applied?.Invoke();
    }

    private static void Install(Application app, ColorTheme theme, ResourceDictionary light, ResourceDictionary dark)
    {
        _installed = new ResourceDictionary();
        _installed.ThemeDictionaries[ThemeVariant.Light] = light;
        // The control theme keeps its light brushes under Default and resolves their colours by that key.
        _installed.ThemeDictionaries[ThemeVariant.Default] = Build(theme, ColorVariant.Light);
        _installed.ThemeDictionaries[ThemeVariant.Dark]  = dark;
        app.Resources.MergedDictionaries.Add(_installed);   // last merged is looked up first
    }

    private static ResourceDictionary Build(ColorTheme theme, ColorVariant variant)
    {
        var d = new ResourceDictionary();
        foreach (var (key, value) in Keys(theme, variant)) d[key] = value;
        return d;
    }

    /// <summary>Every resource key the theme sets, as a <see cref="Color"/> or a brush.</summary>
    internal static Dictionary<string, object> Keys(ColorTheme theme, ColorVariant variant)
    {
        var d = new Dictionary<string, object>();
        // A role stated for one variant only is left out of both: the other would otherwise take the light one's colour.
        Color? Of(string role) => theme.Stated(role, ColorVariant.Light) is not null && theme.Stated(role, ColorVariant.Dark) is not null
            && theme.Stated(role, variant) is { } c ? Color.FromArgb(c.A, c.R, c.G, c.B) : null;
        void Brush(string key, Color c) => d[key] = new SolidColorBrush(c);

        if (Of(ColorRole.UiAccent) is { } accent)
        {
            d["SystemAccentColor"] = accent;
            for (int i = 1; i <= 3; i++)
            {
                d[$"SystemAccentColorLight{i}"] = Mix(accent, Colors.White, 0.18 * i);
                d[$"SystemAccentColorDark{i}"]  = Mix(accent, Colors.Black, 0.18 * i);
            }
            Brush("DockTabSelectedForegroundBrush", variant == ColorVariant.Dark ? Mix(accent, Colors.White, 0.36) : accent);
            Brush("DockTargetIndicatorBrush", accent);
            Brush("DockThemeAccentBrush", accent);
        }
        if (Of(ColorRole.UiWindow) is { } window)
        {
            d["SystemChromeLowColor"] = d["SystemRegionColor"] = window;
            d["SystemChromeMediumColor"] = Of(ColorRole.UiText) is { } ink ? Mix(window, ink, 0.05) : window;
        }
        if (Of(ColorRole.UiCard) is { } card)
        {
            d["SystemChromeMediumLowColor"] = card;
            Brush("CrfCardBrush", card);
            Brush("ExpanderHeaderBackground", card);
        }
        if (Of(ColorRole.UiSidebar) is { } sidebar) Brush("CrfSidebarBrush", sidebar);
        if (Of(ColorRole.UiField) is { } field) Steps("SystemAlt", field);
        if (Of(ColorRole.UiText) is { } text)
        {
            Steps("SystemBase", text);
            d["SystemListLowColor"]    = Fade(text, 0x19);
            d["SystemListMediumColor"] = Fade(text, 0x33);
            Brush("CrfTileBorderBrush", Fade(text, 0x44));
            Brush("CrfBandedRowBrush", Fade(Of(ColorRole.UiAccent) ?? text, 0x18));
        }
        if (Of(ColorRole.PlotPage) is { } page) Brush("CrfDataDisplayCanvasBrush", page);
        return d;

        // The platform's own five steps of one colour.
        void Steps(string prefix, Color c)
        {
            d[prefix + "HighColor"]       = c;
            d[prefix + "MediumHighColor"] = Fade(c, 0xCC);
            d[prefix + "MediumColor"]     = Fade(c, 0x99);
            d[prefix + "MediumLowColor"]  = Fade(c, 0x66);
            d[prefix + "LowColor"]        = Fade(c, 0x33);
        }
    }

    private static Color Fade(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t)
        => Color.FromArgb(a.A, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}

using SkiaSharp;

namespace CircuitRF.Render;

/// <summary>
/// SKColor token bundle consumed by the schematic renderer.
/// Built from a ColorTheme via FromTheme (Layer 2 projection) — never hardcoded.
/// Overlay/selection/accent colors are not yet user-themed and keep variant-specific defaults.
/// </summary>
public sealed class SchematicRenderTheme
{
    // ── Themed roles ──────────────────────────────────────────────────────────

    public SKColor Background        { get; init; }
    public SKColor Grid              { get; init; }
    public SKColor Wire              { get; init; }
    public SKColor SymbolLine        { get; init; }   // component body lines
    public SKColor SymbolPlus        { get; init; }   // +/− polarity marks (VoltageSource)
    public SKColor ComponentNameText { get; init; }   // label row 0: type / component name
    public SKColor InstanceNameText  { get; init; }   // label row 1: instance name
    public SKColor ParameterNameText { get; init; }   // label row 2+: parameters
    public SKColor ConnectionDot     { get; init; }   // wire-to-wire junction dot
    public SKColor UnconnectedPort   { get; init; }   // unconnected pin marker (= System.Warning)
    public SKColor Warning           { get; init; }   // unconnected wire endpoint (= System.Warning)
    public SKColor ConnectedPin      { get; init; }   // filled dot on a connected port
    public SKColor OpticalPin        { get; init; }   // diamond on a connected optical pin
    public SKColor NetLabelText      { get; init; }   // wire node-name label

    // ── Not yet themed (overlay, interaction, LOD) ────────────────────────────

    public SKColor LodRect           { get; init; }
    public SKColor SelectionBox      { get; init; }
    public SKColor SelectionFill     { get; init; }
    public SKColor RubberBandStroke  { get; init; }
    public SKColor RubberBandFill    { get; init; }
    public SKColor GhostBody         { get; init; }
    public SKColor WireRouting       { get; init; }
    public SKColor DisabledGlyph     { get; init; }

    /// <summary>A parameter's text while a tuning session holds a value for it that the schematic does
    /// not (brief-tuneopt-4 R-to4-7) — the canvas showing what is being simulated, not what is saved.</summary>
    public SKColor TunedText         { get; init; }

    // ── Projection factory (L2) ───────────────────────────────────────────────

    /// <summary>
    /// Builds a SchematicRenderTheme by projecting the given ColorTheme's roles to SKColor.
    /// Overlay / interaction colors that are not yet user-themed keep variant-specific defaults.
    /// </summary>
    public static SchematicRenderTheme FromTheme(ColorTheme theme, ColorVariant variant)
    {
        SKColor SK(string role)
        {
            var c = theme.Resolve(role, variant);
            return new SKColor(c.R, c.G, c.B, c.A);
        }

        bool isLight = variant == ColorVariant.Light;
        var selection = theme.Stated(ColorRole.UiAccent, variant) is { } accent ? new SKColor(accent.R, accent.G, accent.B)
                      : isLight ? new SKColor(0, 120, 215) : new SKColor(70, 160, 255);
        return new SchematicRenderTheme
        {
            // ── Themed roles ──────────────────────────────────────────────────
            Background        = SK(ColorRole.SchematicBackground),
            Grid              = SK(ColorRole.SchematicGrid),
            Wire              = SK(ColorRole.SchematicWire),
            SymbolLine        = SK(ColorRole.SchematicSymbolLine),
            SymbolPlus        = SK(ColorRole.SchematicSymbolPlus),
            ComponentNameText = SK(ColorRole.SchematicComponentNameText),
            InstanceNameText  = SK(ColorRole.SchematicInstanceNameText),
            ParameterNameText = SK(ColorRole.SchematicParameterNameText),
            ConnectionDot     = SK(ColorRole.SchematicWireJunctionDot),
            UnconnectedPort   = SK(ColorRole.SystemWarning),
            Warning           = SK(ColorRole.SystemWarning),
            ConnectedPin      = SK(ColorRole.SchematicConnectedPin),
            OpticalPin        = SK(ColorRole.SchematicOpticalPin),
            NetLabelText      = SK(ColorRole.SchematicNodeLabelText),

            // ── Not yet themed — vary by variant ──────────────────────────────
            LodRect          = isLight ? new SKColor( 70,  90, 180, 180) : new SKColor(100, 120, 220, 180),
            SelectionBox     = selection.WithAlpha(255),
            SelectionFill    = selection.WithAlpha((byte)(isLight ? 40 : 50)),
            RubberBandStroke = isLight ? new SKColor(  0, 120, 215, 200) : new SKColor( 70, 160, 255, 200),
            RubberBandFill   = isLight ? new SKColor(  0, 120, 215,  28) : new SKColor( 70, 160, 255,  35),
            GhostBody        = isLight ? new SKColor(  0, 100, 180, 120) : new SKColor( 80, 180, 255, 130),
            WireRouting      = SK(ColorRole.SchematicWireRouting),
            DisabledGlyph    = isLight ? new SKColor(200,  60,  60, 160) : new SKColor(240,  80,  80, 160),
            TunedText        = isLight ? new SKColor(196,  92,   0, 255) : new SKColor(255, 168,  64, 255),
        };
    }

    // ── Convenience statics (derived from BuiltIn — one source of truth) ──────

    /// <summary>Default light-mode token set, derived from ColorTheme.BuiltIn.</summary>
    public static readonly SchematicRenderTheme Light = FromTheme(ColorTheme.BuiltIn, ColorVariant.Light);

    /// <summary>Default dark-mode token set, derived from ColorTheme.BuiltIn.</summary>
    public static readonly SchematicRenderTheme Dark  = FromTheme(ColorTheme.BuiltIn, ColorVariant.Dark);

    // ── Accent override ───────────────────────────────────────────────────────

    /// <summary>Returns a copy with rubber-band colors replaced by the system accent color.</summary>
    public SchematicRenderTheme WithAccent(SKColor accent) => new()
    {
        Background        = Background,
        Grid              = Grid,
        Wire              = Wire,
        SymbolLine        = SymbolLine,
        SymbolPlus        = SymbolPlus,
        ComponentNameText = ComponentNameText,
        InstanceNameText  = InstanceNameText,
        ParameterNameText = ParameterNameText,
        ConnectionDot     = ConnectionDot,
        UnconnectedPort   = UnconnectedPort,
        Warning           = Warning,
        ConnectedPin      = ConnectedPin,
        OpticalPin        = OpticalPin,
        NetLabelText      = NetLabelText,
        LodRect           = LodRect,
        SelectionBox      = SelectionBox,
        SelectionFill     = SelectionFill,
        RubberBandStroke  = accent.WithAlpha(200),
        RubberBandFill    = accent.WithAlpha(35),
        GhostBody         = GhostBody,
        WireRouting       = WireRouting,
        DisabledGlyph     = DisabledGlyph,
        TunedText         = TunedText,
    };

    /// <summary>Returns a copy with all symbol-line colors replaced by a neutral grey matching the toolbar foreground.</summary>
    public SchematicRenderTheme WithMonochrome(bool isLight)
    {
        var grey = isLight ? new SKColor(55, 55, 55) : new SKColor(200, 200, 200);
        return new SchematicRenderTheme
        {
            Background        = Background,
            Grid              = Grid,
            Wire              = Wire,
            SymbolLine        = grey,
            SymbolPlus        = grey,
            ComponentNameText = ComponentNameText,
            InstanceNameText  = InstanceNameText,
            ParameterNameText = ParameterNameText,
            ConnectionDot     = ConnectionDot,
            UnconnectedPort   = UnconnectedPort,
            Warning           = Warning,
            ConnectedPin      = grey,
            OpticalPin        = grey,
            NetLabelText      = NetLabelText,
            LodRect           = LodRect,
            SelectionBox      = SelectionBox,
            SelectionFill     = SelectionFill,
            RubberBandStroke  = RubberBandStroke,
            RubberBandFill    = RubberBandFill,
            GhostBody         = GhostBody,
            WireRouting       = WireRouting,
            DisabledGlyph     = DisabledGlyph,
            TunedText         = TunedText,
        };
    }
}

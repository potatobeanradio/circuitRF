using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace CircuitRF.Render;

/// <summary>
/// Resolves a theme name to a <see cref="ColorTheme"/> using the ordered search chain:
///   1. workspace directory   (project-local overrides)
///   2. user themes directory (per-user custom themes)
///   3. built-in provider     (the shipped .ccolor assets, embedded in this assembly)
///   4. <see cref="ColorTheme.BuiltIn"/> fallback (always succeeds)
/// </summary>
public static class ThemeResolver
{
    /// <summary>
    /// Step 3 of the chain. <b>Defaults to the framework-free reader below rather than to null</b>
    /// (R-rnd1-5, 2026-09-07).
    ///
    /// <para><b>Why that mattered.</b> This used to be installed only by <c>App.axaml.cs</c>, out of
    /// <c>avares://CircuitRF.Ui/Assets/Color/</c> through Avalonia's <c>AssetLoader</c>. With no app
    /// host it was simply never installed, so a theme name that resolves in the GUI fell through
    /// step 3 to <see cref="ColorTheme.BuiltIn"/> — a DIFFERENT PICTURE, reported as a success. The
    /// shipped <c>.ccolor</c> now lives in this assembly's own manifest resources and is read with
    /// <see cref="Assembly.GetManifestResourceStream(string)"/>, which needs no platform at all.</para>
    /// </summary>
    private static Func<string, ColorTheme?>? _builtInProvider = LoadEmbeddedTheme;

    /// <summary>
    /// The shipped themes, read out of THIS assembly — see
    /// <see cref="BuiltInThemeNames"/>. Returns null for anything else, which is what lets the
    /// chain fall through to <see cref="ColorTheme.BuiltIn"/>.
    /// </summary>
    private static ColorTheme? LoadEmbeddedTheme(string name)
    {
        // The LogicalName the .csproj assigns: "CircuitRF.Render.Assets.Color.<name>.ccolor".
        using var stream = typeof(ThemeResolver).Assembly.GetManifestResourceStream(
            $"CircuitRF.Render.Assets.Color.{name}.ccolor");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        try { return ColorThemeIo.Load(reader.ReadToEnd()); } catch { return null; }
    }

    /// <summary>
    /// The theme the application opens with when the user has never chosen one.
    ///
    /// <para><b>There is exactly one shipped theme and this is it</b> (owner, 2026-08-17). The six
    /// <c>wBond-…</c> palettes existed to be judged side by side; the winning one's six
    /// <c>wBond.*</c> roles were folded into <c>Default</c> itself — in
    /// <c>Assets/Color/Default.ccolor</c> and in <see cref="ColorTheme.BuiltIn"/>, which must agree —
    /// and all six files were deleted. So the wire colours the owner chose are simply what the
    /// default IS, rather than something to go and select.</para>
    ///
    /// <para>Kept as a named constant rather than the literal because it is asked in two different
    /// voices: "no preference recorded, what do I open with", and "is this name worth recording at
    /// all". A <c>.cws</c> or a <c>preferences.json</c> still naming a deleted <c>wBond-…</c> theme
    /// falls through the resolution chain below and lands on <see cref="ColorTheme.BuiltIn"/> — which
    /// now carries those very colours.</para>
    /// </summary>
    public const string DefaultThemeName = "Default";

    public static string UserThemesDir =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "circuitRF", "themes");

    /// <summary>
    /// Replaces the built-in provider. <b>Nothing in this repository needs to call it any more</b> —
    /// the default above already reads the shipped themes with no platform — but the seam stays so a
    /// host that ships its own bundled palettes can install one.
    /// </summary>
    public static void SetBuiltInProvider(Func<string, ColorTheme?> provider)
        => _builtInProvider = provider;

    /// <summary>
    /// Puts step 3 back to the embedded reader. <b>A test that replaces the provider must call this
    /// rather than installing a no-op</b>: since R-rnd1-5 the default is not "nothing", it is the
    /// shipped <c>.ccolor</c>, and leaving a no-op behind makes every LATER test in the process
    /// resolve every theme name to <see cref="ColorTheme.BuiltIn"/> — the exact silent fallback this
    /// brief removed, reintroduced by the test suite instead of by the code.
    /// </summary>
    public static void ResetBuiltInProvider() => _builtInProvider = LoadEmbeddedTheme;

    /// <summary>
    /// Resolves <paramref name="name"/> to a theme using the four-step chain.
    /// Never throws — always returns a valid <see cref="ColorTheme"/>.
    /// </summary>
    public static ColorTheme Resolve(string name, string? workspaceDirPath = null)
    {
        // 1. workspace dir
        if (workspaceDirPath is not null)
        {
            var wsPath = Path.Combine(workspaceDirPath, name + ".ccolor");
            if (File.Exists(wsPath))
            {
                try { return ColorThemeIo.LoadFile(wsPath); } catch { }
            }
        }

        // 2. user themes dir
        var userPath = Path.Combine(UserThemesDir, name + ".ccolor");
        if (File.Exists(userPath))
        {
            try { return ColorThemeIo.LoadFile(userPath); } catch { }
        }

        // 3. built-in provider (this assembly's own embedded .ccolor, unless replaced)
        if (_builtInProvider is not null)
        {
            try
            {
                var built = _builtInProvider(name);
                if (built is not null) return built;
            }
            catch { }
        }

        // 4. BuiltIn fallback
        return ColorTheme.BuiltIn;
    }

    /// <summary>
    /// Every theme the application ships as a bundled asset, in <c>Assets/Color/</c>.
    ///
    /// <para><b>A list, because an embedded asset directory cannot be enumerated.</b> Avalonia's
    /// <c>AssetLoader</c> opens a resource by URI; there is no directory to walk, which is why
    /// <see cref="SetBuiltInProvider"/> takes a NAME and returns a theme. So the built-ins are named
    /// here and resolved there — and a name that is in this list but has no asset behind it simply
    /// falls through the resolution chain to <see cref="ColorTheme.BuiltIn"/>, which is a working
    /// theme rather than a failure.</para>
    ///
    /// <para><b>Default</b> states no window colour, so the window follows the system and its accent. <b>Matrix</b> states
    /// them all. Before 2026-08-17 six <c>wBond-…</c> palettes shipped alongside Default to
    /// be judged side by side; the winner's six <c>wBond.*</c> roles were folded into <c>Default</c>
    /// itself and all six files were deleted, so the wire colours the owner chose are what the default
    /// IS rather than something to select. A <c>.cws</c> or <c>preferences.json</c> still naming one of
    /// the deleted themes resolves through the chain above and lands on
    /// <see cref="ColorTheme.BuiltIn"/> — which carries those very colours, so nothing regresses.</para>
    ///
    /// <para><b>The wire-to-accent relationship folded in with them is worth keeping written down</b>
    /// (2026-08-16), because it is the rule any future palette has to satisfy. It is transcribed from a
    /// pairing the owner named as working — <c>Schematic.Wire</c> and <c>Schematic.WireJunctionDot</c>
    /// — which measures <b>~72° apart on the colour wheel</b> with the dot roughly TWICE as saturated
    /// as the wire and a little lighter: ADJACENT, not complementary, and not the same hue either. The
    /// first set shipped paired each wire with its COMPLEMENT (180°) and the verdict was that the
    /// accent sat "too far different than the wBond.Wire colour".</para>
    ///
    /// <para><c>wBond.Selected</c> is deliberately outside that rule — a near-black on the light
    /// ground, a near-white on the dark one. It is a STATE, not an accent: it has to be unmistakable
    /// against the wire, the vertex and the canvas at once, and a third hue would compete with the
    /// two the palette is actually built from.</para>
    ///
    /// <para><b>No spaces in a built-in's name</b>, and that is a constraint rather than a style
    /// choice: a built-in is fetched as <c>avares://…/Assets/Color/&lt;name&gt;.ccolor</c>, and a
    /// space in a URI is percent-escaped by <see cref="Uri"/> before the asset loader ever sees it —
    /// so a theme called "wBond Copper" would be looked up as "wBond%20Copper" and silently resolve
    /// to <see cref="ColorTheme.BuiltIn"/> instead. A user's OWN theme is loaded from a file path and
    /// may be called anything.</para>
    /// </summary>
    public static IReadOnlyList<string> BuiltInThemeNames { get; } = [DefaultThemeName, "Matrix"];

    /// <summary>
    /// Returns the union of theme names found in the workspace dir, the user themes dir, and the
    /// bundled <see cref="BuiltInThemeNames"/>. Always sorted; always includes "Default".
    /// </summary>
    public static IReadOnlyList<string> DiscoverThemeNames(string? workspaceDirPath = null)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (workspaceDirPath is not null && Directory.Exists(workspaceDirPath))
            foreach (var f in Directory.EnumerateFiles(workspaceDirPath, "*.ccolor"))
                names.Add(Path.GetFileNameWithoutExtension(f));

        if (Directory.Exists(UserThemesDir))
            foreach (var f in Directory.EnumerateFiles(UserThemesDir, "*.ccolor"))
                names.Add(Path.GetFileNameWithoutExtension(f));

        foreach (string builtIn in BuiltInThemeNames) names.Add(builtIn);

        var list = new List<string>(names);
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    /// <summary>Saves <paramref name="theme"/> to the user themes directory.</summary>
    public static void SaveUserTheme(ColorTheme theme)
    {
        Directory.CreateDirectory(UserThemesDir);
        ColorThemeIo.SaveFile(Path.Combine(UserThemesDir, theme.Name + ".ccolor"), theme);
    }
}

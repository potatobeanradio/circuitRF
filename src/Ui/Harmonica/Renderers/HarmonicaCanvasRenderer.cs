using System;
using System.Collections.Generic;
using System.Linq;
using CircuitRF.Harmonica;
using CircuitRF.Ui.Renderers;
using SkiaSharp;

namespace CircuitRF.Ui.Harmonica.Renderers;

/// <summary>
/// Draws a whole harmonicaRF document — or one panel of it — onto an arbitrary
/// <see cref="SKCanvas"/> at an arbitrary size.
///
/// <para><b>Why this exists as its own class.</b> The panel composition used to live inside
/// <c>HarmonicaCanvas</c>'s draw operation, which meant the only thing that could produce it was a
/// live Avalonia control. <i>Copy Plot</i> (§7.6) and any future export need the same picture on a
/// PDF, an SVG and a bitmap surface, and a second composition would be a second answer to "where do
/// the panels go" — which is exactly what <c>CharmLayout</c> exists to stop. One composer, several
/// consumers.</para>
/// </summary>
public static class HarmonicaCanvasRenderer
{
    /// <summary>One frame's worth of everything the panels need, snapshotted away from the view
    /// model so a render can safely happen off the UI thread or after the model has moved on.</summary>
    /// <param name="Frame">The solved frame the panels draw.</param>
    /// <param name="Layout">§7.1's placement, in fractions.</param>
    /// <param name="Theme">The resolved Layer-2 colour tokens.</param>
    /// <param name="Dark">Whether the dark variant is active — the renderers take it explicitly.</param>
    /// <param name="Picked">§7.7's picked traces, each with its own panel.</param>
    /// <param name="TopmostMarker">R-h9r2-5 — the session's promoted marker, so the composed picture
    /// agrees with the live canvas about which marker is drawn on top.</param>
    /// <param name="PowerBackdrop">
    /// brief-harmonicarf-r4 §4 — the Power Smith panel's own two-layer render cache, or null for an
    /// uncached draw (the ordinary case for a one-off render: Copy Plot, export, a test). Owned by the
    /// LIVE canvas control, never constructed here — a cache tied to a single throwaway render would
    /// pay the offscreen-surface cost for no future frame to amortise it against.
    /// </param>
    /// <param name="EfficiencyBackdrop">The Efficiency Smith panel's own cache, same rule.</param>
    /// <param name="DeviceScale">
    /// The live canvas's own device pixel ratio (<c>TopLevel.RenderScaling</c>), so a cached layer's
    /// offscreen surface is rasterised at the SAME density the live (uncached) path already draws at
    /// via Avalonia's own pre-scaled canvas — 1.0 for any uncached caller, which needs no device scale
    /// at all since it never allocates an offscreen surface.
    /// </param>
    /// <param name="ShowIsoLineLabels">
    /// D11's iso-line-label toggle — carried into the cache key defensively (§4.4's own minimum field
    /// list names it) even though no renderer currently reads it to draw a label; a future label
    /// implementation then needs no cache-invalidation work of its own.
    /// </param>
    /// <param name="PowerSweepTimeDomain">brief-harmonicarf-r6d §4 — whether the power-sweep panel's
    /// slot is showing the Time Domain view instead of the ordinary power sweep.</param>
    /// <param name="Settings">brief-harmonicarf-r6e §2 — the document's own axis-limits/autoscale
    /// state, read by the loadline/power-sweep/time-domain panels. Defaults to a fresh
    /// <c>HarmonicaSettings</c> (autoscale off, no stored limits — today's behaviour) for a null
    /// <paramref name="vm"/>.</param>
    public readonly record struct Snapshot(
        HarmonicaFrame                    Frame,
        CharmLayout                       Layout,
        HarmonicaRenderTheme              Theme,
        bool                              Dark,
        IReadOnlyList<HarmonicaPickedTrace> Picked,
        bool                              ShowGridPoints,
        HarmonicaMarker?                  TopmostMarker = null,
        HarmonicaBackdropCache?           PowerBackdrop = null,
        HarmonicaBackdropCache?           EfficiencyBackdrop = null,
        double                            DeviceScale = 1.0,
        bool                              ShowIsoLineLabels = false,
        bool                              PowerSweepTimeDomain = false,
        HarmonicaSettings?                Settings = null)
    {
        public static Snapshot Of(HarmonicaViewModel? vm) => new(
            vm?.Frame       ?? HarmonicaFrame.Empty,
            vm?.Layout      ?? CharmLayout.Default,
            vm?.RenderTheme ?? HarmonicaRenderTheme.Dark,
            vm?.Variant     != ColorVariant.Light,
            vm is null ? [] : [.. vm.PickedTraces],
            vm?.ShowGridPoints ?? false,
            vm?.TopmostMarker,
            ShowIsoLineLabels: vm?.ShowIsoLineLabels ?? false,
            PowerSweepTimeDomain: vm?.ShowPowerSweepTimeDomain ?? false,
            Settings: vm?.Model.Settings ?? new HarmonicaSettings());

        /// <summary>The same snapshot, with the live canvas's own render caches and device scale
        /// attached — <see cref="Of"/> alone (as every non-canvas caller still uses it) never has a
        /// cache, on purpose.</summary>
        public Snapshot WithBackdropCaches(
            HarmonicaBackdropCache powerCache, HarmonicaBackdropCache efficiencyCache, double deviceScale)
            => this with
            {
                PowerBackdrop = powerCache, EfficiencyBackdrop = efficiencyCache, DeviceScale = deviceScale,
            };
    }

    /// <summary>Fills the target rect with the document background. Never <c>canvas.Clear</c>, which
    /// uses Src blend and would replace the whole surface — this codebase has shipped that twice.
    ///
    /// <para><b>R-h9a-12 — <paramref name="transparent"/> skips the fill entirely, it never draws a
    /// transparent rect.</b> Mirrors <c>LayoutRenderer</c>'s own <c>TransparentBackground</c> option
    /// (R-L1f-5): the destination surface is expected to ARRIVE transparent (a fresh PDF page / SVG
    /// canvas already does; <c>HarmonicaClipboard</c>'s bitmap path calls <c>SKBitmap.Erase(SKColors.
    /// Transparent)</c> first) — drawing a rect with alpha-0 paint would still be a real draw call, and
    /// a real draw call is exactly what a future accidental non-zero alpha would silently corrupt.
    /// Defaults <c>false</c> so the live canvas — which must stay unaffected — needs no change at its
    /// one call site.</para>
    /// </summary>
    public static void FillBackground(SKCanvas canvas, double w, double h, HarmonicaRenderTheme theme,
                                      bool transparent = false)
    {
        if (transparent) return;
        using var bg = new SKPaint { Color = theme.Background, IsAntialias = false };
        canvas.DrawRect(new SKRect(0, 0, (float)w, (float)h), bg);
    }

    /// <summary>Every panel, laid out from <see cref="CharmLayout"/> across a <c>w × h</c> area.</summary>
    /// <param name="cards">Each panel on its card, as the window shows it. A copied picture has none: it is transparent.</param>
    public static void DrawAll(SKCanvas canvas, double w, double h, Snapshot s, bool cards = false)
    {
        foreach (string id in PanelIds(s))
        {
            string panelId = id;
            InPanel(canvas, w, h, s.Layout, panelId, size =>
            {
                if (cards) DrawCard(canvas, size, s.Theme);
                DrawPanelBody(canvas, panelId, size, s);
            });
        }
    }

    /// <summary>Half the gap between two cards, in logical pixels. The settings strip's cards keep it too.</summary>
    public const double CardInset = 4;

    /// <summary>The card a plot stands on, just inside its panel. The panel's own geometry, and so every hit test, is unchanged.</summary>
    private static void DrawCard(SKCanvas canvas, (double W, double H) size, HarmonicaRenderTheme theme)
    {
        var r = new SKRect((float)CardInset + 0.5f, (float)CardInset + 0.5f, (float)(size.W - CardInset) - 0.5f, (float)(size.H - CardInset) - 0.5f);
        if (r.Width <= 0 || r.Height <= 0) return;
        using var fill = new SKPaint { Color = theme.Panel, IsAntialias = true };
        using var edge = new SKPaint { Color = theme.AxisLine.WithAlpha(60), IsAntialias = true, IsStroke = true, StrokeWidth = 1 };
        canvas.DrawRoundRect(r, 6, 6, fill);
        canvas.DrawRoundRect(r, 6, 6, edge);
    }

    /// <summary>
    /// ONE panel, filling the whole <c>w × h</c> area rather than its own fraction of a document —
    /// what <i>Copy Plot</i> hands to a page.
    /// </summary>
    public static void DrawPanel(SKCanvas canvas, double w, double h, string panelId, Snapshot s)
        => DrawPanelBody(canvas, panelId, (w, h), s);

    /// <summary>
    /// Every panel that draws something, in draw order. The readout strip is deliberately absent: it
    /// is Avalonia <c>TextBlock</c>s, not a Skia panel (H4–H5's own note), so it has no body here.
    /// </summary>
    public static IReadOnlyList<string> PanelIds(Snapshot s)
        => [HarmonicaPanelId.SmithPower, HarmonicaPanelId.SmithEfficiency,
            HarmonicaPanelId.Loadline,   HarmonicaPanelId.PowerSweep,
            .. s.Picked.Select(p => p.PanelId)];

    /// <summary>A human-facing name for a panel id, for the Copy Plot report.</summary>
    public static string DisplayName(string panelId, Snapshot s)
        => panelId switch
        {
            HarmonicaPanelId.SmithPower      => "Power",
            HarmonicaPanelId.SmithEfficiency => "Efficiency",
            HarmonicaPanelId.Loadline        => "Loadline",
            HarmonicaPanelId.PowerSweep      => s.PowerSweepTimeDomain ? "Time domain" : "Power sweep",
            _ => s.Picked.FirstOrDefault(p => p.PanelId == panelId) is { } t
                ? (t.Label is { Length: > 0 } l ? l : t.Spec)
                : panelId,
        };

    private static void DrawPanelBody(SKCanvas canvas, string panelId,
                                      (double W, double H) size, Snapshot s)
    {
        switch (panelId)
        {
            case HarmonicaPanelId.SmithPower:
                HarmonicaPanelRenderer.DrawSmithPanel(canvas, size, s.Frame.SmithPower, s.Theme, s.Dark,
                                                      s.ShowGridPoints, s.TopmostMarker,
                                                      s.PowerBackdrop, s.DeviceScale, s.ShowIsoLineLabels);
                return;
            case HarmonicaPanelId.SmithEfficiency:
                HarmonicaPanelRenderer.DrawSmithPanel(canvas, size, s.Frame.SmithEfficiency, s.Theme, s.Dark,
                                                      s.ShowGridPoints, s.TopmostMarker,
                                                      s.EfficiencyBackdrop, s.DeviceScale, s.ShowIsoLineLabels);
                return;
            case HarmonicaPanelId.Loadline:
                HarmonicaPanelRenderer.DrawLoadlinePanel(canvas, size, s.Frame.Loadline, s.Theme, s.Dark,
                                                         s.Settings ?? new HarmonicaSettings());
                return;
            case HarmonicaPanelId.PowerSweep:
                // brief-harmonicarf-r6d §4 — the title fly menu repurposes this slot; the panel it
                // draws is a property of the DOCUMENT (persisted), not of which panel id it occupies.
                if (s.PowerSweepTimeDomain)
                    HarmonicaPanelRenderer.DrawTimeDomainPanel(canvas, size, s.Frame.Loadline, s.Theme, s.Dark,
                                                               s.Settings ?? new HarmonicaSettings());
                else
                    HarmonicaPanelRenderer.DrawPowerSweepPanel(canvas, size, s.Frame.PowerSweep, s.Theme, s.Dark,
                                                               s.Settings ?? new HarmonicaSettings());
                return;
        }

        var picked = s.Picked.FirstOrDefault(p => p.PanelId == panelId);
        if (picked is null) return;

        var plot = HarmonicaTracePicker.TryBuild(picked, s.Frame.Published, s.Theme, out string? error);
        HarmonicaPanelRenderer.DrawPickedTracePanel(canvas, size, plot, error, s.Theme, s.Dark);
    }

    /// <summary>Clips and translates into one panel's own rect, then hands the panel renderer a
    /// canvas whose origin is that panel's top-left — so no renderer knows it is one of several.</summary>
    private static void InPanel(SKCanvas canvas, double w, double h, CharmLayout layout,
                                string panelId, Action<(double W, double H)> body)
    {
        var p = layout.PlacementOf(panelId);
        float x = (float)(p.X * w), y = (float)(p.Y * h);
        float pw = (float)(p.W * w), ph = (float)(p.H * h);
        if (pw <= 1 || ph <= 1) return;

        canvas.Save();
        canvas.ClipRect(new SKRect(x, y, x + pw, y + ph));
        canvas.Translate(x, y);
        body((pw, ph));
        canvas.Restore();
    }
}

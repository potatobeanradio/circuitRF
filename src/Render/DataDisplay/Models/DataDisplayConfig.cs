// ================================================================
//  DataDisplayConfig.cs  —  JSON-serialisable snapshot of the canvas layout
//
//  Ported from splotRF/src/Models/DataDisplayConfig.cs — namespace renamed to
//  CircuitRF.Ui.DataDisplay.
//
//  FORMAT VERSIONS
//  v2 (single-source): adds SelectedDataSource; trace SourcePath stores logical SourceRef.
//      v1 files are rejected (alpha no-back-compat). FormatVersion default stays 1 so
//      the clipboard copy/paste path (which omits this field) continues to work unchanged.
//      Multi-tab is detected by Tabs.Count > 0 (not by FormatVersion) and still applies here.
//  v1 (original): single or multi tab, absolute/relative SourcePath in traces.
// ================================================================

using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using RfCore;
using RfCore.Loadpull;

namespace CircuitRF.Render.DataDisplay;

// Per-tab snapshot — zoom, offset, and all plot containers for one tab.
public sealed class TabConfig
{
    public string Name        { get; set; } = "Tab 1";
    public double ZoomLevel   { get; set; } = 1.0;
    public double ViewOffsetX { get; set; } = 0.0;
    public double ViewOffsetY { get; set; } = 0.0;
    public List<PlotContainerConfig> Plots { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<CanvasAnnotation>? Annotations { get; set; }

    /// <summary>The tab's display controls (brief-ddl-5); omitted when it has none, so a file from before reads and
    /// writes as it was.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DisplayControl>? Controls { get; set; }
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "Kind")]
[JsonDerivedType(typeof(CanvasText), "Text")]
[JsonDerivedType(typeof(CanvasLine), "Line")]
[JsonDerivedType(typeof(CanvasBox), "Box")]
[JsonDerivedType(typeof(CanvasOval), "Oval")]
public abstract record CanvasAnnotation
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Color { get; init; }

    public double LineWidth { get; init; } = 1.5;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FillColor { get; init; }
}

public sealed record CanvasText(double X, double Y, string Text) : CanvasAnnotation
{
    public double FontSize { get; init; } = 16;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? WrapWidth { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CanvasTextRotation Rotation { get; init; }

    /// <summary>Lock Position, as a display control has: neither moved nor resized on the canvas, still selected and
    /// edited. Omitted when off.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Locked { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<CanvasTextRotation>))]
public enum CanvasTextRotation { R0 = 0, R90 = 90, R180 = 180, R270 = 270 }

[JsonConverter(typeof(JsonStringEnumConverter<CanvasLineStyle>))]
public enum CanvasLineStyle { Solid, Dashed }

public sealed record CanvasLine(double X, double Y, double EndX, double EndY,
                                CanvasLineStyle Style = CanvasLineStyle.Solid) : CanvasAnnotation
{
    public bool StartArrow { get; init; }
    public bool EndArrow { get; init; }
}

public sealed record CanvasBox(double X, double Y, double EndX, double EndY,
                               CanvasLineStyle Style = CanvasLineStyle.Solid) : CanvasAnnotation;

public sealed record CanvasOval(double X, double Y, double EndX, double EndY,
                                CanvasLineStyle Style = CanvasLineStyle.Solid) : CanvasAnnotation;

public sealed class DataDisplayConfig
{
    public const int CurrentFormatVersion = 2;

    // Written on every save; rejected on mismatch (alpha no-back-compat policy).
    // Default = 1 so clipboard JSON (which omits this field) passes the check
    // without triggering the version mismatch guard in the paste path.
    public int FormatVersion { get; set; } = 1;

    // Logical datasource id selected at the document level (drives the toolbar combo).
    // "run.npy" or null = sentinel (most-recent run); "<name>.npy" (flat results/, R-res-1) = a
    // specific run/baseline; abs path = explicit Touchstone file.
    public string? SelectedDataSource { get; set; }

    /// <summary>
    /// R-res-4 — every data source this display references, keyed the same way a trace's own
    /// SourcePath/SourceRef is (relative to the results root when the file lives under it, else the
    /// absolute path), mapped to its user-facing alias. Loaded BEFORE tab/trace restoration so a
    /// dataset with no current trace still reloads (or shows broken, R-res-5) and carries its alias;
    /// aliases are stored here rather than re-derived at load time — see DataSourceEntryViewModel.Alias.
    /// </summary>
    public Dictionary<string, string> SourceAliases { get; set; } = new();

    // v2: multi-tab layout.  Non-empty list takes precedence over legacy fields.
    public List<TabConfig> Tabs { get; set; } = new();

    // Index of the tab that was active when the file was saved.  Zero-based.
    // Clamped to the actual tab count on load so old/edited files are safe.
    public int ActiveTabIndex { get; set; } = 0;

    // Window geometry — logical pixels for Width/Height, physical pixels for Left/Top.
    // Zero values mean "not saved"; window is not repositioned.
    public double WindowWidth  { get; set; }
    public double WindowHeight { get; set; }
    public double WindowLeft   { get; set; }
    public double WindowTop    { get; set; }

    // v1 legacy fields — single-tab layout without a TabConfig wrapper.
    // Populated by PlotExporter for clipboard copy/paste (format stays as v1 there).
    public List<PlotContainerConfig> Plots { get; set; } = new();
    public double ZoomLevel   { get; set; } = 1.0;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<CanvasAnnotation>? Annotations { get; set; }
    /// <summary>Display controls on the clipboard (brief-ddl-5), as a v1 fragment carries its plots.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DisplayControl>? Controls { get; set; }
    public double ViewOffsetX { get; set; } = 0.0;
    public double ViewOffsetY { get; set; } = 0.0;
}

public sealed class PlotContainerConfig
{
    public double   Left   { get; set; }
    public double   Top    { get; set; }
    public double   Width  { get; set; }
    public double   Height { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PlotType PlotType { get; set; } = PlotType.Smith;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FreqUnit FreqUnit { get; set; } = FreqUnit.GHz;

    // Custom axis labels.  Empty string + false = "not set" (use auto-generated label).
    // Absent in older .splot files — defaults here match Plot's own defaults so
    // round-tripping an uncustomised plot produces no visible change.
    public string CustomTitle     { get; set; } = "";
    public bool   CustomTitleOn   { get; set; }

    /// <summary>The title's size, % of its ordinary one (<c>Plot.TitleSize</c>); omitted at 100.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TitleSize      { get; set; }

    /// <summary>The plot sits on a rounded card (Plot.Card); omitted when off, so earlier files are unchanged.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool   Card            { get; set; }

    /// <summary>Lock Position (<c>Plot.PositionLocked</c>); omitted when off.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool   Locked          { get; set; }

    /// <summary>The plot's stacking among the tab's plots: a higher one is drawn over a lower one. Written by a save
    /// only (not by a copy, nor by the undo of an edit — a click that brings a plot forward is not an edit); 0, not
    /// written, for a file from before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int    ZIndex          { get; set; }
    public string CustomXLabel    { get; set; } = "";
    public bool   CustomXLabelOn  { get; set; }
    public string CustomYLabel    { get; set; } = "";
    public bool   CustomYLabelOn  { get; set; }
    public string CustomY2Label   { get; set; } = "";
    public bool   CustomY2LabelOn { get; set; }

    // Table-view settings (ignored for non-Table plot types).
    public bool   TableViewAscendingSortOrder { get; set; } = true;
    public int    TableViewScrollIndex        { get; set; } = 0;
    public double FontSize                    { get; set; } = 12;
    public double FreqColumnWidth             { get; set; } = 115;

    // Summary-table state (Phase 7.5). Defaults match Plot so a non-summary Table round-trips unchanged.
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TableOptimum  TableOptimum     { get; set; } = TableOptimum.Mxp;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TableReadMode TableReadMode    { get; set; } = TableReadMode.Interp;
    public double        TableCompression { get; set; } = 3.0;
    /// <summary>The marker an <c>AtMarker</c> summary reads at (brief-ddl-3 R-ddl3-5); omitted otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?       TableMarkerLink     { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?       TableMarkerLinkName { get; set; }
    // Brief LPW (R-lpw-7) — the summary's compression reference, table-wide; omitted at the defaults (Gt, Gmax).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?       TableCompressionReference { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CompressionType TableCompressionType { get; set; } = CompressionType.Gmax;
    public string?       SummaryLoadpullGroup { get; set; }

    // ---- The dB radial mode (ANT-7 §2) --------------------------------------
    //
    //  Defaults match Plot's own, so a plot that never touched the mode round-trips byte for byte
    //  and every `.cdd` written before ANT-7 loads as the Linear polar plot it was.
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PolarRadialMode      PolarRadial           { get; set; } = PolarRadialMode.Linear;
    public double               PolarDbFloor          { get; set; } = -40.0;
    public double               PolarDbRingStep       { get; set; } = 10.0;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PolarDbReferenceMode PolarDbReference      { get; set; } = PolarDbReferenceMode.Peak;
    public double               PolarDbReferenceValue { get; set; }
    public string               PolarDbUnit           { get; set; } = "";

    /// <summary>Bearings around the rim. <b>False by default</b>, so a `.cdd` written before
    /// 2026-09-11 draws the picture it always drew.</summary>
    public bool                 PolarAngleLabels      { get; set; }

    /// <summary>The Smith chart's admittance grid (<c>Plot.ShowSmithAdmittanceGrid</c>). <b>False by
    /// default</b>, for <see cref="PolarAngleLabels"/>'s reason.</summary>
    public bool                 SmithAdmittanceGrid   { get; set; }

    /// <summary>The rest of the Smith chart's look (<c>Plot.SmithLook</c>: density, rings, rulers, outer
    /// |Γ|). <b>Absent when it is the default</b>, and the ZY grid is never written here but as
    /// <see cref="SmithAdmittanceGrid"/> — see <c>SmithChartLook.ForFile</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CircuitRF.Design.Smith.SmithChartLook? SmithChart { get; set; }

    /// <summary>The legend (<c>Plot.Legend</c>, R-dfr26-6-2). <b>Off is not written</b>, so a display
    /// that never turned one on saves the bytes it saved before.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public LegendPlacement      Legend                { get; set; }

    /// <summary>A floating legend's position (<c>Plot.LegendPos</c>), in Data Display logical coordinates. Written only
    /// for <see cref="LegendPlacement.Floating"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double?              LegendLeft            { get; set; }

    /// <inheritdoc cref="LegendLeft"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double?              LegendTop             { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowMarkerTable { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MarkerTableShowInfoBoxes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MarkerTableLeft { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MarkerTableTop { get; set; }
    /// <summary>The marker table's card (<c>Plot.MarkerTableCard</c>); null, not written, follows the plot's card.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MarkerTableCard { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MarkerTableLocked { get; set; }

    // ---- The 3D pattern surface (ANT-10 §2) ---------------------------------
    //
    //  Two angles and a zoom, not a matrix — see PatternCamera for why. Defaults are
    //  PatternCamera.Default's, so a `.cdd` written before ANT-10 loads on the isometric view
    //  rather than on a degenerate camera looking down its own axis.
    public double SurfaceAzimuthDeg   { get; set; } = 35.0;
    public double SurfaceElevationDeg { get; set; } = 25.0;
    public double SurfaceZoom         { get; set; } = 1.0;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContourColorMap SurfaceColorMap { get; set; } = ContourColorMap.Cool;
    public bool SurfaceShowGroundDisc { get; set; } = true;
    public bool SurfaceShowAxes       { get; set; } = true;

    /// <summary>Draw the limits of the goals the plot's traces draw (brief-yield-8 R-ya8-3). <b>Null — "on where a
    /// trace's source records goals" — is not written</b>, so a display that never touched it saves the bytes it saved
    /// before, and a file without it draws the goals of a yield result, which is the default the toggle has.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SpecLines { get; set; }

    /// <summary>The plot's hatched limit areas (<see cref="LimitArea"/>). Null when it has none, and then not
    /// written, so a display without any saves the bytes it saved before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LimitAreaConfig>? LimitAreas { get; set; }

    /// <summary>The colour bar. <b>True by default</b>, which is what a <c>.cdd</c> written before
    /// 2026-09-11 carries — the legend was unconditional then (below its font threshold) and a
    /// document that never had the setting must load with it on.</summary>
    public bool SurfaceShowLegend     { get; set; } = true;

    public List<TraceConfig> Traces { get; set; } = new();

    // Null on older .splot files — load code defaults to full autoscale when absent.
    public AxesConfig? Axes { get; set; }
}

/// <summary>
/// Serialised axis window extents and autoscale flags for one plot.
/// Absent in older .splot files — null means full autoscale on load,
/// matching the behaviour of files written before this field existed.
/// </summary>
public sealed class AxesConfig
{
    // Autoscale flags.  Default true so a null AxesConfig (old files) behaves
    // identically to the old code: everything is autoscaled on every load.
    public bool AutoscaleX      { get; set; } = true;
    public bool AutoscaleY      { get; set; } = true;
    public bool AutoscaleRightY { get; set; } = true;
    public bool AutoscaleMag    { get; set; } = true;

    // Primary axis window (world / data coordinates).
    // Rect: X = freq min, Y = data min (left-Y), Width = freq span, Height = left-Y span.
    // Smith/Polar: X = Re min, Y = Im min, Width/Height = extents.
    public double WindowX      { get; set; } = -1;
    public double WindowY      { get; set; } = -1;
    public double WindowWidth  { get; set; } =  2;
    public double WindowHeight { get; set; } =  2;

    // Secondary (right Y) axis window.
    public double WindowSecondaryX      { get; set; } = -1;
    public double WindowSecondaryY      { get; set; } = -1;
    public double WindowSecondaryWidth  { get; set; } =  2;
    public double WindowSecondaryHeight { get; set; } =  2;

    /// <summary>
    /// Linear or Log X axis (brief LOGX, M4). <b>Defaults to Linear and must</b>: that is what every
    /// <c>.cdd</c> written before this field existed meant, and the enum's own default value, so an
    /// old file reads back as the picture it was saved as.
    ///
    /// <para>Written as a NAME, not an ordinal — a numeric enum in a saved document is a value that
    /// changes meaning the next time someone inserts a member.</para>
    ///
    /// <para><b>The two halves of this format are hand-maintained and a hundred lines apart</b>
    /// (<see cref="AxisSliceConfig"/>'s own header records what happened the last time they drifted).
    /// The reader is <c>PlotConfigLoader.LoadPlot</c>; the writer is
    /// <c>DataDisplayViewModel.BuildPlotContainerConfig</c>. Both were changed with this field.</para>
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AxisScale XScale { get; set; } = AxisScale.Linear;

    /// <summary>The left Y axis's scale (<c>Axes.YScale</c>, discussion #52). <b>Linear is not written</b>, so a display
    /// that never turned log Y on saves the bytes it saved before; read with <see cref="XScale"/>, before the windows.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AxisScale YScale { get; set; } = AxisScale.Linear;

    /// <summary>One world unit as many pixels along X as along Y (<c>Axes.EqualAspect</c>, brief NZ-8). <b>Off is not
    /// written</b>, so a display that never turned it on saves the bytes it saved before. Read in
    /// <c>PlotConfigLoader.RestoreAxes</c>, written in <c>DataDisplayViewModel.BuildPlotContainerConfig</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EqualAspect { get; set; }

    /// <summary>The major grid spacing typed in Axes Limits (<c>Axes.XStep</c>/<c>YStep</c>/<c>Y2Step</c>), in each axis's
    /// own units. <b>Zero is automatic and is not written</b>, so a display that never set one saves the bytes it saved
    /// before. Read in <c>PlotConfigLoader.RestoreAxes</c>, written in <c>DataDisplayViewModel.BuildPlotContainerConfig</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double XStep { get; set; }

    /// <inheritdoc cref="XStep"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double YStep { get; set; }

    /// <inheritdoc cref="XStep"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double Y2Step { get; set; }

    /// <summary>The outer left Y, outer right Y and second X axes (<c>Axes.Y3</c>, <c>Y4</c>, <c>X2</c>). <b>One that is not
    /// used is not written</b>, so a display without them saves the bytes it saved before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ExtraAxisConfig? Y3 { get; set; }
    /// <inheritdoc cref="Y3"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ExtraAxisConfig? Y4 { get; set; }
    /// <inheritdoc cref="Y3"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ExtraAxisConfig? X2 { get; set; }

    /// <summary>X2 is under X rather than along the top (<c>Axes.X2AtBottom</c>); off is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool X2AtBottom { get; set; }

    /// <summary>The part of the box X2 takes (<c>Axes.X2Width</c>, <c>X2Offset</c>), as fractions of its width; null, and not
    /// written, for all of it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? X2Width  { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? X2Offset { get; set; }

    /// <summary>The colour and minor ticks of each axis that sets one (<c>Axes.Look</c>), by its name; null when none
    /// does.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<AxisId, AxisLookConfig>? Looks { get; set; }

    public static Dictionary<AxisId, AxisLookConfig>? LooksOf(Axes axes)
    {
        var set = Enum.GetValues<AxisId>().Where(id => axes.Look(id) != default)
                      .ToDictionary(id => id, id => AxisLookConfig.From(axes.Look(id)));
        return set.Count > 0 ? set : null;
    }

    public void ApplyLooks(Axes axes)
    {
        axes.X2AtBottom = X2AtBottom;
        axes.X2Width    = X2Width  ?? 1;
        axes.X2Offset   = X2Offset ?? 0;
        foreach (var id in Enum.GetValues<AxisId>())
            axes.SetLook(id, Looks is not null && Looks.TryGetValue(id, out var look) ? look.ToLook() : default);
    }
}

/// <summary>One <see cref="AxisLook"/> as a <c>.cdd</c> stores it. What is automatic is not written.</summary>
public sealed class AxisLookConfig
{
    /// <summary><c>#rrggbb</c>, or <c>#aarrggbb</c> when it is not opaque; or <c>Plot</c> or <c>Trace</c>, whose colour it
    /// takes (<see cref="AxisColorFrom"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Color { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MinorTicks { get; set; }

    public static AxisLookConfig From(AxisLook look) => new()
    {
        Color      = look.Color is { } c ? c.Alpha == 255 ? $"#{c.Red:x2}{c.Green:x2}{c.Blue:x2}" : c.ToString()
                   : look.From == AxisColorFrom.Auto ? null : look.From.ToString(),
        MinorTicks = look.MinorTicks,
    };

    public AxisLook ToLook() =>
        Color == nameof(AxisColorFrom.Plot)  ? new(null, MinorTicks, AxisColorFrom.Plot)
      : Color == nameof(AxisColorFrom.Trace) ? new(null, MinorTicks, AxisColorFrom.Trace)
      : new(SkiaSharp.SKColor.TryParse(Color, out var c) ? c : null, MinorTicks);
}

/// <summary>One <see cref="ExtraAxis"/> as a <c>.cdd</c> stores it.</summary>
public sealed class ExtraAxisConfig
{
    public double Min { get; set; }
    public double Max { get; set; }
    public bool   Autoscale { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Step { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool LabelOn { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]    public string? Label { get; set; }

    /// <summary>Null for an axis nothing uses and nobody has set.</summary>
    public static ExtraAxisConfig? From(ExtraAxis a) =>
        !a.Show && a.Autoscale && a.Step == 0 && !a.LabelOn && a.Label.Length == 0 ? null : new()
        {
            Min = a.Min, Max = a.Max, Autoscale = a.Autoscale, Step = a.Step,
            LabelOn = a.LabelOn, Label = a.Label.Length > 0 ? a.Label : null,
        };

    /// <summary>Puts this on <paramref name="axis"/>. False when the range is missing, for the caller to fit.</summary>
    public bool ApplyTo(ExtraAxis axis)
    {
        axis.Autoscale = Autoscale;
        axis.Step      = Step;
        axis.LabelOn   = LabelOn;
        axis.Label     = Label ?? "";
        return axis.SetRange(Min, Max);
    }
}

// ---- Cube-bound persistence (Phase 7.2c-a) ----------------------------------

/// <summary>
/// Serialisable form of one AxisSlice.  Null CubeName in TraceConfig means
/// network-bound (old .cdd files load unchanged — no migration required).
/// </summary>
public sealed class AxisSliceConfig
{
    public string AxisName { get; set; } = "";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AxisRole Role { get; set; } = AxisRole.PinToIndex;

    public int Index { get; set; }

    /// <summary>Start of a kept sub-range on a KeepAsX axis — the "10" of a typed <c>S[10..50, 1, 1]</c>.</summary>
    public int RangeStart { get; set; }

    /// <summary>
    /// End (exclusive) of that sub-range. <b>Defaults to −1, and must:</b> −1 means "the whole axis",
    /// which is <see cref="AxisSlice"/>'s own default and therefore what a <c>.cdd</c> written before
    /// this field existed has to read back as. Letting it default to 0 would be far worse than the
    /// bug it fixes — 0 is a legal EMPTY range, so every restored trace would load with no points.
    /// </summary>
    public int RangeEndExclusive { get; set; } = -1;

    /// <summary>Net-name label for a pinned axis, so a restored spec reads <c>V[:, "X1.drain"]</c>
    /// rather than falling back to a bare index.</summary>
    public string Label { get; set; } = "";

    /// <summary>
    /// The id of the link source that chooses this pinned axis's index (brief-ddl-1 R-ddl1-4) — a marker's
    /// <c>Id</c>. Null for an ordinary pin. <see cref="Index"/> stays the index DRAWN, which is also what the trace
    /// shows when the source is gone, and what an older circuitRF that does not know this field draws.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Link { get; set; }

    /// <summary>The link source's name when the file was written — for a person reading the file and for the
    /// "m1 is gone" note. Resolution uses <see cref="Link"/>, never this.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LinkName { get; set; }

    // The two halves of the .cdd mapping, kept adjacent on purpose. AxisSlice has six fields and this
    // DTO carried three, written and read by two hand-maintained field lists a couple of hundred
    // lines apart in DataDisplayViewModel — so a narrowed X range and a net-name label were dropped
    // on every save/load. The range loss was invisible rather than merely wrong: the trace card went
    // on showing the typed spec while the plot drew the whole axis, because a trace with both
    // CubeName and Slice set resolves through the SLICE, not through Expression.

    public static AxisSliceConfig From(AxisSlice s) => new()
    {
        AxisName          = s.AxisName,
        Role              = s.Role,
        Index             = s.Index,
        RangeStart        = s.RangeStart,
        RangeEndExclusive = s.RangeEndExclusive,
        Label             = s.Label ?? "",
        Link              = s.Link,
        LinkName          = s.Link is null ? null : s.LinkName,
    };

    public AxisSlice ToSlice() =>
        new(AxisName, Role, Index, RangeStart, RangeEndExclusive, Label ?? "", Link, Link is null ? null : LinkName);
}

public sealed class TraceConfig
{
    public string?  SourcePath       { get; set; }
    public int      Row              { get; set; }
    public int      Col              { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MatrixType MatrixType { get; set; } = MatrixType.S;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DerivedParameters Derived { get; set; } = DerivedParameters.None;

    // Ordered port selection for network metrics (R-stb-3a). Defaults match Trace's own, so a
    // pre-existing .cdd written before these existed loads as input=1/output=2 — exactly the
    // 2-port behaviour it had when saved.
    public int  InputPort             { get; set; } = 1;
    public int  OutputPort            { get; set; } = 2;
    public bool PassivityWholeNetwork { get; set; } = true;

    /// <summary>
    /// The fixture a passive-readout trace reads its DUT impedance out of. Defaults to
    /// shunt-through, matching <c>Trace</c>'s own default — a `.cdd` written before this existed
    /// loads as shunt-through, which is the reading a 2-port vendor part file wants and the only
    /// possible reading of a 1-port one.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RfCore.Data.PassiveExtraction PassiveExtraction { get; set; }
        = RfCore.Data.PassiveExtraction.ShuntThrough;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DependentVarFormat YAxis  { get; set; } = DependentVarFormat.Db;

    public bool   UseSecondaryAxis   { get; set; }

    /// <summary>Y3 or Y4 (<c>Trace.YAxisId</c>). Y and Y2 are said by <see cref="UseSecondaryAxis"/>, as before there
    /// were others, and nothing is written here for them.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public YAxisId OuterAxis         { get; set; }

    /// <summary>Against the second X axis (<c>Trace.OnX2</c>); off is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool   OnX2             { get; set; }

    /// <summary>The axes <see cref="UseSecondaryAxis"/>, <see cref="OuterAxis"/> and <see cref="OnX2"/> say.</summary>
    [JsonIgnore]
    public AxisSlot Slot
    {
        get => new(OuterAxis != YAxisId.Y ? OuterAxis : UseSecondaryAxis ? YAxisId.Y2 : YAxisId.Y, OnX2);
        set
        {
            UseSecondaryAxis = value.Y == YAxisId.Y2;
            OuterAxis        = value.Y is YAxisId.Y3 or YAxisId.Y4 ? value.Y : YAxisId.Y;
            OnX2           = value.X2;
        }
    }
    public string Z0                 { get; set; } = "50";

    /// <summary>Whether the trace card's Z0 "Override" checkbox is on. Absent in files written
    /// before the override gate existed, and false is the right reading there: no override means
    /// the data is shown at the source's own per-port references, un-renormalized.</summary>
    public bool   Z0Override         { get; set; }

    // Table-view per-trace settings.
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MatrixFormat    MatrixFormat          { get; set; } = MatrixFormat.MA;
    public double          ColumnWidth           { get; set; } = 115;
    public double          XColumnWidth          { get; set; } = 0;
    public Dictionary<int, double> FamilyColumnWidths { get; set; } = new();
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PrecisionFormat FormatString          { get; set; } = PrecisionFormat.F;
    public int             MaximumFractionDigits { get; set; } = 3;

    // Cube-bound fields (Phase 7.2c-a). Null = network-bound; loads as before.
    public string?               CubeName      { get; set; }
    public List<AxisSliceConfig> CubeSlice     { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CubeTransform         CubeTransform { get; set; } = CubeTransform.None;

    /// <summary>
    /// <b>Draw this pattern trace on the NEGATIVE side of broadside</b> — the back half of a polar
    /// cut, which is the &#966; + 180&#176; branch. See <see cref="Trace.MirrorPatternAngle"/> for
    /// why a cut needs two traces and why it is the angle rather than the value that is mirrored.
    /// <b>Absent, i.e. false, in every <c>.cdd</c> written before it</b>, which is the picture those
    /// files already drew.
    /// </summary>
    public bool MirrorPatternAngle { get; set; }

    /// <summary>See <see cref="Trace.NoLegend"/>. Not written when false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NoLegend { get; set; }

    /// <summary>One trace drawing BOTH halves of a cut — see <see cref="Trace.PatternWholePlane"/>.
    /// <b>False by default</b>, so every `.cdd` written before 2026-09-11 keeps the two-trace form
    /// it was authored in.</summary>
    public bool PatternWholePlane { get; set; }

    /// <summary>Read this trace's dBm level against a different reference power than the run
    /// published — see <see cref="Trace.ReferenceInputPowerDbmOverride"/>. <b>Null is "the run's
    /// own"</b>, which is every `.cdd` written before 2026-09-11 and every trace that is not a
    /// referenced level.</summary>
    public double? ReferenceInputPowerDbmOverride { get; set; }

    // Expression-mode field. When non-null, supersedes CubeName/CubeSlice/CubeTransform for value production.
    public string?               Expression    { get; set; }

    // "Plot versus" (Y vs X). Null = X comes from the cube's swept axis, exactly as before this
    // existed, so every .cdd written earlier loads unchanged.
    public string?               XSpec         { get; set; }

    /// <summary>The frequency index an expression keeping a <c>freq</c> axis is drawn at (Trace.ExpressionFreqIndex). Null
    /// when unset, so every .cdd written before it loads unchanged.</summary>
    public int?                  ExpressionFreqIndex { get; set; }

    /// <summary>The link source <see cref="ExpressionFreqIndex"/> follows (brief-ddl-4 R-ddl4-4); omitted when unlinked.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?               ExpressionFreqLink     { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?               ExpressionFreqLinkName { get; set; }

    /// <summary>The source whose value shows this trace (brief-ddl-6 R-ddl6-5): a control's id, or its name in a
    /// hand-written file. Omitted when the trace is always shown.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?               ShownBy         { get; set; }
    /// <summary>Shown while the <see cref="ShownBy"/> value is zero.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool                  ShownByInverted { get; set; }

    /// <summary>Absolute path of the X side's data source; null = the same source as the Y side.</summary>
    public string?               XSourcePath   { get; set; }

    /// <summary>The designer's own name for the trace — see <see cref="Trace.Label"/>. Not written when empty, so a
    /// display with no labels saves the bytes it saved before the field existed (DFR27-3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; set; }

    public TracePropertiesConfig   Properties { get; set; } = new();
    public List<MarkerConfig>      Markers    { get; set; } = new();

    /// <summary>A fitted normal curve over this histogram (brief-yield-8 R-ya8-4). Not written when off.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NormalFit { get; set; }

    /// <summary>What the Statistics menu rewrote this trace from, so "Back to curves" survives a save
    /// (brief-yield-8 R-ya8-2). Not written for a trace that is not a statistics view.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StatisticsOriginConfig? StatisticsOrigin { get; set; }

    // ── The trial views (brief-yield-9). Each is written only when it differs from the default, so a display that
    //    uses none of them saves the bytes it saved before they existed. ────────────────────────────────────────

    /// <summary>Colour the family's members by a per-member cube — <c>pass</c>, a cube address, or <c>corner</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ColorBy { get; set; }

    /// <summary>False hides the nominal over a trial family; null (not written) is the default, shown.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Nominal { get; set; }

    /// <summary>The envelope as <c>plot --trace</c> spells it — <c>minmax</c>, <c>p:1</c>, <c>sigma:3</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Envelope { get; set; }

    /// <summary>False draws the envelope without the members; null (not written) draws them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Curves { get; set; }

    /// <summary>A scatter's least-squares line. Not written when off.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FitLine { get; set; }

    /// <summary>Copies a trace's trial views into this config, writing only what differs from the default.</summary>
    public void SetTrialViews(Trace t)
    {
        ColorBy  = t.ColorBy;
        Nominal  = t.ShowNominal ? null : false;
        Envelope = t.Envelope.Spelling;
        Curves   = t.ShowCurves ? null : false;
        FitLine  = t.ShowFitLine;
    }

    /// <summary>Applies this config's trial views to a trace; an envelope it cannot read is left off.</summary>
    public void ApplyTrialViews(Trace t)
    {
        t.ColorBy     = ColorBy;
        t.ShowNominal = Nominal ?? true;
        t.Envelope    = TrialEnvelope.TryParse(Envelope, out var e, out _) ? e : TrialEnvelope.Off;
        t.ShowCurves  = Curves ?? true;
        t.ShowFitLine = FitLine;
    }

    /// <summary>
    /// Keep this trace out of the plot's autoscale — see <see cref="Trace.ExcludeFromAutoscale"/>.
    /// </summary>
    /// <remarks>
    /// <b>Absent, i.e. false, in every <c>.cdd</c> written before it</b>, which is the framing those
    /// files already had: until now the flag was set only in code, by railRF's masks and by the
    /// Smith Chart tool's own chrome, and neither of those is persisted.
    ///
    /// <para>It is persisted because the Smith Chart tool's OVERLAYS are, and their whole reason for
    /// carrying it is specific: a stability circle can be enormous — an unconditionally stable
    /// device's load circle routinely sits far outside the unit disc — and one unlucky piece of
    /// reference material reframing the chart would squash the cascade the user is working on into
    /// a corner of it.</para>
    /// </remarks>
    public bool ExcludeFromAutoscale { get; set; }

    /// <summary>On a Smith chart, a stability circle's unstable side, or a noise circle's inside, is shaded. Not written
    /// when off, the default, so a display saved before it re-saves unchanged.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShadeRegion { get; set; }

    /// <summary>Non-null when this trace draws a WSProbe metric (WSP-4, R-wsp4-11). The trace is
    /// still cube-bound — <see cref="CubeName"/> names the run's own <c>…wsp</c> matrix and
    /// <see cref="CubeSlice"/> is authored against the METRIC's axes — so a reader that does not
    /// know about this field still finds a well-formed cube trace. Absent in every `.cdd` written
    /// before WSP-4, which loads unchanged.</summary>
    public WspTraceConfig? WsProbe { get; set; }

    /// <summary>Non-null when this trace is a loadpull contour trace (7.4e).
    /// When present, the standard network/cube-bound fields are ignored.</summary>
    public ContourTraceConfig? ContourTrace { get; set; }

    /// <summary>Non-null when this trace is a summary-table column (7.5). Mutually exclusive with ContourTrace.</summary>
    public SummaryColumnConfig? SummaryColumn { get; set; }
}

/// <summary>The persisted <see cref="TraceStatisticsOrigin"/> — the fields that decide what a trace reads and how it
/// draws, as <see cref="TraceConfig"/> spells them.</summary>
public sealed class StatisticsOriginConfig
{
    public string?               Expression    { get; set; }
    public string?               CubeName      { get; set; }
    public List<AxisSliceConfig> CubeSlice     { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CubeTransform         CubeTransform { get; set; } = CubeTransform.None;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TraceDrawStyle        DrawStyle     { get; set; } = TraceDrawStyle.Line;

    public static StatisticsOriginConfig? From(TraceStatisticsOrigin? o) => o is null ? null : new()
    {
        Expression    = o.Expression,
        CubeName      = o.CubeName,
        CubeSlice     = o.Slice is null ? new() : [.. o.Slice.Select(AxisSliceConfig.From)],
        CubeTransform = o.Transform,
        DrawStyle     = o.DrawStyle,
    };

    public TraceStatisticsOrigin ToOrigin() => new(
        Expression, CubeName, CubeSlice.Count > 0 ? [.. CubeSlice.Select(s => s.ToSlice())] : null, CubeTransform, DrawStyle);
}

/// <summary>
/// Persisted authoring state for one WSProbe trace (WSP-4, R-wsp4-11) — which probe (or pair, or
/// ordered set) the metric is taken at, which metric, and the two options some of them read.
///
/// <para><b>Probes are named, never indexed.</b> The document's <c>idx</c> is assigned at
/// elaboration in flattened netlist order, so a design that gains a probe renumbers the ones after
/// it — a saved display carrying an index would come back drawing a different node with nothing
/// said. The label is the stable identity, and a label this run does not have is reported by name
/// with the run's own list beside it.</para>
///
/// <para><see cref="Metric"/> is written by NAME (<c>JsonStringEnumConverter</c>), and
/// <see cref="WspMetric"/> is append-only for the reason
/// <see cref="DerivedParameters"/> is.</para>
/// </summary>
public sealed class WspTraceConfig
{
    public string       Probe { get; set; } = "";
    public string       With  { get; set; } = "";
    public List<string> Set   { get; set; } = new();

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WspMetric Metric { get; set; } = WspMetric.None;

    /// <summary>The circulator/pair/Ohtomo reference, in the trace card's own complex spelling.
    /// "0" means "take the source group's own port-1 Re(Z0), else 50 Ohm" — resolved at draw time,
    /// so a display authored against one run reads the next run's reference.</summary>
    public string Z0 { get; set; } = "0";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RfCore.Stability.WspSide ActiveSide { get; set; } = RfCore.Stability.WspSide.G;

    public int SetIndex { get; set; } = 1;

    // ── The Envelope sub-card (R-wsp4-9) ─────────────────────────────────────
    //
    //  Absent in a `.cdd` written before it, and every default below is the card's own "off" —
    //  so an older file loads with an envelope that is not being asked for, rather than one
    //  asking for a grid nobody authored.

    /// <summary>The probe whose G-side termination the source ladder replaces. Empty = unpulled.</summary>
    public string SourceProbe { get; set; } = "";

    /// <summary>The probe whose L-side termination the load ladder replaces. Empty = unpulled.</summary>
    public string LoadProbe { get; set; } = "";

    /// <summary>The source ladder, one |ΓS| per rung. Empty is the side's off state.</summary>
    public List<double> GammaSMags { get; set; } = new();

    /// <inheritdoc cref="GammaSMags"/>
    public List<double> GammaLMags { get; set; } = new();

    /// <summary>The angular step of both Γ grids, in degrees.</summary>
    public double ThetaStepDeg { get; set; } = 15.0;

    /// <summary>The passivated run <c>NDFenc</c> is taken against — a cube spec in the same source.
    /// Empty reads the <c>wsp_passive</c> beside this group's own <c>wsp</c>.</summary>
    public string PassiveSource { get; set; } = "";
}

/// <summary>Persisted authoring state for one summary-table column (Phase 7.5).
/// When present, the trace is a summary column; standard network/cube fields are ignored.</summary>
public sealed class SummaryColumnConfig
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SummaryColumnKind Kind { get; set; } = SummaryColumnKind.Metric;
    public string MetricName     { get; set; } = "Pout";
    public string Header         { get; set; } = "";
    public int    FractionDigits { get; set; } = 1;
    public double ColumnWidth    { get; set; } = 0;
}

public sealed class MarkerConfig
{
    /// <summary>
    /// The marker's persistent identity (<c>Marker.Id</c>, a <see cref="Guid"/> string), which a linked slice pin
    /// names (brief-ddl-1 R-ddl1-1). Always written. A file written before links existed has none, and its markers
    /// get a fresh id as they load — nothing could have linked to them.
    /// </summary>
    public string? Id { get; set; }

    public string  Name                   { get; set; } = "m0";
    public int     Index                  { get; set; }
    public double  Freq                   { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FreqUnit FreqUnits { get; set; } = FreqUnit.GHz;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MatrixFormat MatrixFormat { get; set; } = MatrixFormat.MA;

    /// <summary>How the marker's IMPEDANCE row is spelled — independent of
    /// <see cref="MatrixFormat"/>, which spells the Γ/S value. Defaults to RI, so a display saved
    /// before this field existed reads back with the R+jX the marker itself defaults to.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MatrixFormat MatrixFormatImpedance { get; set; } = MatrixFormat.RI;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MarkerStyle Style { get; set; } = MarkerStyle.Medium;

    public bool   UseNormalizedImpedance  { get; set; } = true;

    // Issue #100: what the impedance row is read against, and the extra reflection rows. Each is written only when
    // it says something UseNormalizedImpedance does not (Marker.NormZReference), so a file from before re-saves as
    // it was. Loaded markers take the reference the stored Norm Z switch stands for.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MarkerImpedanceReference? ImpedanceReference { get; set; }
    /// <summary>Zv for a Value reference, as "50" or "57+j19".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImpedanceReferenceValue { get; set; }
    /// <summary>The number of the port a Port reference reads against, when it is not the marker's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int?   ImpedanceReferencePort  { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool   ReadAdmittance          { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MarkerReadouts? Readouts       { get; set; }

    public int    MaximumFractionDigits   { get; set; } = 4;

    // Info-box position in logical pixels relative to the PlotContainerView.
    public double InfoBoxX { get; set; }
    public double InfoBoxY { get; set; }

    // Multi-marker / delta mode flags.
    public bool IsMulti { get; set; }
    public bool IsDelta { get; set; }

    /// <summary>The name of the marker on the same plot this one reads Δ from (<c>Marker.DeltaTo</c>); written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeltaTo { get; set; }

    /// <summary>The id, or in a hand-written file the name, of the marker this one takes its frequency from
    /// (<c>Marker.FreqFrom</c>); written only when set.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FreqFrom { get; set; }

    // For stability-circle markers: snapped world position.
    public float PositionStaticX { get; set; }
    public float PositionStaticY { get; set; }

    /// <summary>A freely-placed marker (<c>Marker.FreePosition</c>) — its position IS
    /// <see cref="PositionStaticX"/>/<see cref="PositionStaticY"/>. <b>False by default</b>, so
    /// every marker in a display written before free placement existed reads back bound to its
    /// trace exactly as it was.</summary>
    public bool FreePosition { get; set; }

    /// <summary>A free marker a shift-drag has landed ON a curve (<c>Marker.SnappedToCurve</c>) —
    /// which is what makes it draw as a triangle rather than as a ring. <b>False by default</b>, so
    /// a marker written before the two glyphs existed reads back floating, which is what it was.</summary>
    public bool SnappedToCurve { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MarkerKind MarkerKind { get; set; } = MarkerKind.Polyline;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MarkerFunction Function { get; set; } = MarkerFunction.Normal;

    public bool   ShowInfoBox    { get; set; } = true;
    /// <summary>The info box's card (<c>Marker.InfoBoxCard</c>); null, not written, follows the Marker Box setting.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool?  InfoBoxCard    { get; set; }
    public bool   ContourSnapped { get; set; }
    public bool   VswrEnabled    { get; set; }
    public double VswrValue      { get; set; } = 2.0;
}

/// <summary>Persisted authoring state for one loadpull contour trace (7.4e).
/// The Grid/Scatter/Levels are not persisted — they are re-derived at load time by RebuildContour.</summary>
public sealed class ContourTraceConfig
{
    public string MetricName { get; set; } = "Pout";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ConstraintKind ConstraintKind { get; set; } = ConstraintKind.Compression;

    public string ConstraintMetricName { get; set; } = "";
    public double ConstraintValue      { get; set; } = 3.0;

    // Brief LPW (R-lpw-7) — the gain a compression constraint is measured on and from where. Omitted when they are the
    // defaults (Gt, from its running maximum), so a `.cdd` written before them reads back as it drew and re-saves as it was.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompressionReference { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CompressionType CompressionType { get; set; } = CompressionType.Gmax;

    public int    FreqIndex            { get; set; } = 0;
    /// <summary>The link source the frequency follows (brief-ddl-4 R-ddl4-3); omitted when it is a fixed index.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FreqLink            { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FreqLinkName        { get; set; }
    public string? LoadpullGroup       { get; set; }

    /// <summary>The gain a map shows (<see cref="GammaMap"/>); omitted for a loadpull contour, so every file written
    /// before maps reads back and re-saves unchanged.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GammaMapMetric? Map         { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContourLevelMode LevelMode  { get; set; } = ContourLevelMode.Range;

    public double LevelStart { get; set; } = -30.0;
    public double LevelStep  { get; set; } = 0.5;
    public double LevelStop  { get; set; } = 60.0;
    public int    LevelCount { get; set; } = 10;

    public bool ShowIsoLines { get; set; } = true;
    public bool ShowFill     { get; set; }
    public bool DrawLabels   { get; set; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContourFillKind SelectedFillKind { get; set; } = ContourFillKind.TopoMap;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ContourColorMap ColorMap { get; set; } = ContourColorMap.Bone;

    public double LabelSpacing { get; set; } = 1.0;

    // ---- Overlay display toggles -------------------------------------
    public bool    DisplayMxp        { get; set; }
    public bool    DisplayMxe        { get; set; }
    public bool    DisplayGridPoints { get; set; }
    public uint    GridPointColor    { get; set; } = 0xFF000000u; // SKColors.Black ARGB
    /// <summary>Omitted: black on the colormap's own label background, white on a <see cref="LabelBackground"/> the file states.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint?   LabelForeground   { get; set; }

    // ---- Iso-line style ----------------------------------------------
    public uint   LineColor          { get; set; } = 0xDCFFFFFFu; // white, 220 alpha
    public float  StrokeWidth        { get; set; } = 1.5f;
    public bool   LineColorOverridden { get; set; }
    /// <summary>Omitted: the colormap's default (<see cref="ContourData.DefaultLabelBackground"/>).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public uint?  LabelBackground    { get; set; }
    public double GridPointSize      { get; set; } = 3.0;
    public double LevelFontSize      { get; set; } = 9.0;
    public bool   FadeLineOpacity    { get; set; }

    // ---- Interp engine params -----------------------------------------
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RbfKernel InterpKernel { get; set; } = ContourDefaults.Kernel;
    public double    Smoothing    { get; set; } = ContourDefaults.Smoothing;
    public double?   Epsilon      { get; set; } = ContourDefaults.Epsilon;
}

public sealed class TracePropertiesConfig
{
    public bool   LineEnabled    { get; set; } = true;
    public double LineWidth      { get; set; } = 1.0;
    public int    LineColorIndex { get; set; } = 12;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LineType LineType     { get; set; } = LineType.Solid;

    /// <summary>The line's opacity, 0 to 1; omitted when it is opaque.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LineOpacity   { get; set; }

    public bool   MarkerEnabled    { get; set; }
    public double MarkerSize       { get; set; } = 1.5;
    public int    MarkerColorIndex { get; set; } = 12;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MarkerType MarkerType { get; set; } = MarkerType.Circle;

    /// <summary>Line, bars or step (brief-yield-8 R-ya8-1). <b>Not written when it is Line</b>, so a display that
    /// draws no bars saves the bytes it saved before the style existed, and a file without it reads as Line.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TraceDrawStyle DrawStyle { get; set; } = TraceDrawStyle.Line;
}

// ================================================================
//  ContourData.cs  —  Per-trace model for loadpull contour rendering
//
//  Carries the SurfaceGrid, level set, fill type, and cached
//  iso-polylines for one contour trace.  The Grid/Scatter/Levels
//  fields are set by the VM (TraceRowViewModel.RebuildContour) from
//  a LoadpullSurface instance; the authoring params below drive that
//  rebuild and are persisted in .cdd via ContourTraceConfig.
//
//  FillType is now a computed getter from ShowFill + SelectedFillKind
//  so the renderer contract is unchanged while the card can toggle
//  ShowFill independently of the selected fill kind.
// ================================================================

using System;
using System.Collections.Generic;
using System.Numerics;
using RfCore.Loadpull;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay
{
    public enum ContourFillType      { None, Lines, TopoMap, HeatMap }
    public enum ContourLevelMode     { Range, Count }
    public enum ContourFillKind      { TopoMap, HeatMap }
    public enum ContourFillSelection { None, Topography, Heatmap }

    /// <summary>Matplotlib-style colormap names. Render mapping is deferred — the renderer keeps
    /// the current blue→red palette until a later pass maps these names to ramps.</summary>
    // DEFERRED: renderer ignores ColorMap until colormap ramp mapping is implemented.
    public enum ContourColorMap
    { Gray, Bone, Pink, Spring, Summer, Autumn, Winter, Cool, Wistia, Hot, Afmhot, GistHeat, Copper }

    public sealed class ContourData
    {
        // ---- Data inputs (set externally by LoadpullSurface wiring) --------

        /// <summary>Resampled metric surface (from <c>LoadpullSurface.Resample</c>).
        /// Setting a new reference invalidates the polyline cache.</summary>
        public SurfaceGrid?      Grid     { get; set; }

        /// <summary>Disk-covering fill grid (Gamma plane only): resampled over [-1,1]×[-1,1] at
        /// higher resolution so the TopoMap fill reaches the Smith circular-clip edge.
        /// Null on Rect plots (fill uses <see cref="Grid"/>).</summary>
        public SurfaceGrid?      FillGrid { get; set; }

        /// <summary>Scatter points (from <c>LoadpullSurface.Reduce</c>). Used only for HeatMap.</summary>
        public ScatterReduction? Scatter { get; set; }

        // ---- Level set (set externally from ContourExtractor) --------------

        public ContourLevelSet Levels { get; set; } = new ContourLevelSet(Array.Empty<double>());

        // ---- Authoring params (persisted in .cdd; VM mirrors these) --------

        public string         MetricName            { get; set; } = "Pout";
        public ConstraintKind ContourConstraintKind { get; set; } = ConstraintKind.Compression;
        public string         ConstraintMetricName  { get; set; } = "";
        public double         ConstraintValue       { get; set; } = 3.0;
        /// <summary>The gain a compression constraint is measured on: null/<c>Gt_dB</c> (the default) or <c>Gp_dB</c>.</summary>
        public string?        CompressionReference  { get; set; }
        /// <summary>Where a compression constraint is measured from: the running maximum (default) or the small-signal gain.</summary>
        public CompressionType CompressionType      { get; set; } = CompressionType.Gmax;
        public int            FreqIndex             { get; set; } = 0;
        /// <summary>The link source <see cref="FreqIndex"/> follows (a marker's id), or null when it is a fixed index
        /// (brief-ddl-4 R-ddl4-3). <see cref="FreqIndex"/> stays the index drawn and is the frozen fallback.</summary>
        public string?        FreqLink              { get; set; }
        /// <summary>The followed source's name as last seen; alone (no id) it is an unbound name.</summary>
        public string?        FreqLinkName          { get; set; }
        /// <summary>True when the frequency follows a link source.</summary>
        public bool           IsFreqLinked          => FreqLink is not null || FreqLinkName is not null;
        /// <summary>Why nothing is drawn, when nothing can be (too few loads reach the constraint); null when the
        /// contour drew. Set by <c>ContourResolve.Rebuild</c>; not persisted.</summary>
        public string?        Status                { get; set; }
        /// <summary>Which recognized loadpull group (analysis name, e.g. "LP1"/"LPP1") this contour is
        /// built from when the source carries more than one. Null/empty = the first loadpull view.</summary>
        public string?        LoadpullGroup         { get; set; }

        // ---- Gain map (GammaMap.cs) ------------------------------------------

        /// <summary>Non-null when this contour is a two-port's gain mapped over Γ (<see cref="GammaMap"/>), read
        /// from the trace's own source rather than fitted to loadpull data. Persisted; null for a loadpull contour.</summary>
        public GammaMapMetric? Map          { get; set; }
        /// <summary>The frequency a map is drawn at, for its title. Set by <c>GammaMap.Rebuild</c>; not persisted.</summary>
        public double?        MapFrequency          { get; set; }
        /// <summary>The fine bands a map's heat-map fill is drawn in. Set by <c>GammaMap.Rebuild</c>; not persisted.</summary>
        public ContourLevelSet? FillLevels          { get; set; }

        // ---- Level-set authoring -------------------------------------------

        public ContourLevelMode LevelMode  { get; set; } = ContourLevelMode.Count;
        public double           LevelStart { get; set; } = -30.0;
        public double           LevelStep  { get; set; } = 0.5;
        public double           LevelStop  { get; set; } = 60.0;
        public int              LevelCount { get; set; } = 10;

        // ---- Display toggles -----------------------------------------------

        public bool ShowIsoLines { get; set; } = true;

        /// <summary>Whether to render the fill layer. Default is plane-dependent (see ContourDefaults).</summary>
        public bool ShowFill     { get; set; }

        public bool DrawLabels   { get; set; }

        // ---- Fill kind + derived FillType ----------------------------------

        /// <summary>The fill style when ShowFill is true. Remembered across ShowFill toggles.</summary>
        public ContourFillKind SelectedFillKind { get; set; } = ContourFillKind.TopoMap;

        /// <summary>Fill type as read by the renderer — derived from ShowFill and SelectedFillKind.
        /// None when ShowFill is false; TopoMap or HeatMap otherwise.</summary>
        public ContourFillType FillType => ShowFill
            ? (SelectedFillKind == ContourFillKind.TopoMap
                ? ContourFillType.TopoMap
                : ContourFillType.HeatMap)
            : ContourFillType.None;

        // ---- Style ---------------------------------------------------------

        public SKColor LineColor         { get; set; } = new SKColor(255, 255, 255, 220);
        public float   StrokeWidth       { get; set; } = 1.5f;
        public bool    LineColorOverridden { get; set; }

        // ---- Label styling (state now; richer render deferred) -------------
        // DEFERRED (AppSettings): defaults come from ContourDefaults; SettingsView override is a future pass.
        /// <summary>The iso-line label background: the one set, or the colormap's default until one is.</summary>
        public SKColor LabelBackground
        {
            get => _labelBackground ?? DefaultLabelBackground(ColorMap);
            set => _labelBackground = value;
        }
        private SKColor? _labelBackground;

        /// <summary>The label background a contour starts with on this colormap.</summary>
        public static SKColor DefaultLabelBackground(ContourColorMap map)
            => map == ContourColorMap.Bone ? new SKColor(204, 210, 217) : SKColors.White;

        public double  LabelSpacing    { get; set; } = 30.0;

        // ---- Colormap -------------------------------------------------------
        public ContourColorMap ColorMap { get; set; } = ContourColorMap.Bone;

        // ---- Overlay display toggles -------------------------------------
        public bool    DisplayMxp        { get; set; } = true;
        public bool    DisplayMxe        { get; set; } = true;
        public bool    DisplayGridPoints { get; set; }
        public SKColor GridPointColor    { get; set; } = SKColors.Black;
        public SKColor LabelForeground   { get; set; } = SKColors.Black;

        // ---- Size / font params (§5) ------------------------------------
        public double GridPointSize { get; set; } = 3.0;
        public double LevelFontSize { get; set; } = 9.0;

        // ---- Fade-line-opacity toggle (§7) ------------------------------
        public bool FadeLineOpacity { get; set; }

        // ---- Interp engine params -----------------------------------------
        public RbfKernel InterpKernel { get; set; } = ContourDefaults.Kernel;
        public double    Smoothing    { get; set; } = ContourDefaults.Smoothing;
        public double?   Epsilon      { get; set; } = ContourDefaults.Epsilon;

        // ---- Cached optima coords (set by VM in RebuildContour; renderer reads) ----

        public Complex? MxpCoord { get; set; }
        public Complex? MxeCoord { get; set; }

        // ---- Marker surface-evaluation hooks (non-serialized; set by RebuildContour) ----
        // Both are null until the contour has been fitted. Markers must null-check and
        // fall back to NaN / identity when null (e.g. before first fit, or fit failed).

        /// <summary>Evaluates the contour metric at a coordinate in the fit plane (Γ if Smith/Polar, Z if Rect).
        /// snapped=false → RBF-interpolated surface value (Mode 1); snapped=true → nearest measured node value
        /// (Mode 2). Returns NaN when the surface can't be evaluated. Set by RebuildContour.</summary>
        public Func<Complex, bool, double>? EvaluateMetric { get; set; }

        /// <summary>Maps an arbitrary coordinate (fit plane) to the nearest measured grid-node coordinate,
        /// for Mode-2 glyph snapping. Returns the input unchanged when unavailable. Set by RebuildContour.</summary>
        public Func<Complex, Complex>? NearestNode { get; set; }

        /// <summary>True when the contour lives on a Smith/Polar (Γ) plot; false for Rect (Z) plots.
        /// Non-serialized — set by RebuildContour from the resolved SurfacePlane.</summary>
        public bool GammaPlane { get; set; }

        // ---- Polyline cache ------------------------------------------------

        private IReadOnlyList<IsoPolyline>? _cachedPolylines;
        private SurfaceGrid?                _cacheGrid;
        private ContourLevelSet?            _cacheLevels;

        // ---- Title string ---------------------------------------------------

        /// <summary>Builds a human-readable title for this contour trace (used by Plot.Title default).</summary>
        public string TitleString()
        {
            if (Map is { } map)
                return MapFrequency is { } f ? $"{GammaMap.Label(map)} (dB) at {f / 1e9:G4} GHz" : $"{GammaMap.Label(map)} (dB)";

            string displayName = MetricDisplayName(MetricName);
            string unit        = MetricUnit(MetricName);

            if (ContourConstraintKind == ConstraintKind.Compression)
            {
                string c = FormatCompression(ConstraintValue);
                string q = CompressionGain.Qualifier(CompressionReference, CompressionType);
                return q.Length == 0 ? $"P-{c}dB {displayName} ({unit})" : $"P-{c}dB ({q}) {displayName} ({unit})";
            }
            else
            {
                // §6 defense: if constraint aliases to the same concept as the plotted metric,
                // the title would read "X at Constant X" — fall back to a non-degenerate form.
                if (MetricDisplayName(ConstraintMetricName) == displayName)
                    return $"P-3dB {displayName} ({unit})";

                string otherDisplay = MetricDisplayName(ConstraintMetricName);
                string otherUnit    = MetricUnit(ConstraintMetricName);
                string val          = FormatCompression(ConstraintValue);
                return $"{displayName} ({unit}) at Constant {otherDisplay}={val} {otherUnit}";
            }
        }

        private static string MetricDisplayName(string metric) => metric switch
        {
            "PinInc_dBm"                            => "Pin (incident)",
            "PinDel_dBm"                            => "Pin (delivered)",
            "PavlDbm"                               => "Pavl",
            _ when HarmonicPower(metric) is var (kind, n) && n > 0 => $"{kind} @{n}f0",
            "Pout_dBm" or "Pout_W"                  => "Pout",
            "Gp_dB" or "Gp"                         => "Gp",     // power gain — distinct from transducer gain
            "Gain" or "Gt" or "Gt_dB"               => "Gain",
            "DE" or "PAE" or "Efficiency"           => "Efficiency",
            "AMPM_deg"                              => "AM/PM",
            "IRL_dB"                                => "IRL",
            "IM3L_dBc" or "IM3L_dBm"                => "IM3 lower",
            "IM3U_dBc" or "IM3U_dBm"                => "IM3 upper",
            "OIP3_dBm"                              => "OIP3",
            "Zin_real"                              => "Zin (real)",
            "Zin_imag"                              => "Zin (imag)",
            _                                       => metric,
        };

        private static string MetricUnit(string metric) => metric switch
        {
            "PinInc_dBm" or "PinDel_dBm" or "PavlDbm" => "dBm",
            _ when LoadpullWaves.IsHarmonicPowerMetric(metric) => "dBm",
            "Pout_dBm" or "Pout"                    => "dBm",
            "Pout_W" or "Pdc_W"                     => "W",
            "Gain" or "Gt" or "Gp" or "Gt_dB" or "Gp_dB" => "dB",
            "DE" or "PAE" or "Efficiency"           => "%",
            "AMPM_deg"                              => "deg",
            "IRL_dB"                                => "dB",
            "IM3L_dBc" or "IM3U_dBc"                => "dBc",
            "IM3L_dBm" or "IM3U_dBm" or "OIP3_dBm"  => "dBm",
            "Zin_real" or "Zin_imag"                => "Ω",
            _                                       => "",
        };

        /// <summary>Public display unit for this contour's plotted metric (e.g. "dBm" for Pout,
        /// "%" for efficiency). Empty when the metric has no unit. Used by the marker InfoBox/editor
        /// so the metric readout reads "Pout=12.3 dBm".</summary>
        public string MetricUnitString => MetricUnit(MetricName);

        /// <summary>
        /// The quantity a metric name measures, for the rule that a contour is never held at a constant level of what it
        /// plots: two names in one group pin the plotted metric to itself and draw meaningless lines. Pout in dBm and in
        /// W are one quantity; so are the gains, the efficiencies and the input powers (brief LPW R-lpw-8). The contour
        /// card greys the constraint choices in the plotted metric's group, and <c>ContourResolve</c> draws nothing for a
        /// pair that reaches it anyway (a hand-written or older <c>.cdd</c>).
        /// </summary>
        public static string MetricAliasGroup(string? metric) => metric switch
        {
            "Pout" or "Pout_dBm" or "Pout_W"          => "Pout",
            "Gain" or "Gt" or "Gp" or "Gt_dB" or "Gp_dB" => "Gain",
            "DE" or "PAE" or "Efficiency"             => "Efficiency",
            "PinInc_dBm" or "PinDel_dBm" or "PavlDbm" => "InputPower",
            "IM3L_dBc" or "IM3L_dBm"                  => "IM3L",   // two-tone loadpull: one side, in dBc or dBm
            "IM3U_dBc" or "IM3U_dBm"                  => "IM3U",
            _                                         => metric ?? "",
        };

        /// <summary>
        /// The MEASURED load (a scatter node, in the fit's plane) where the contoured metric is highest or lowest at this
        /// contour's constraint — where the toolbar's Maximum / Minimum marker lands on a contour plot. Null when the
        /// contour has no scatter (nothing drawn).
        /// </summary>
        public System.Numerics.Complex? ExtremeNode(bool maximum)
        {
            if (Scatter is not { } s || s.Values.Length == 0) return null;
            int best = -1;
            for (int i = 0; i < s.Values.Length; i++)
            {
                if (double.IsNaN(s.Values[i])) continue;
                if (best < 0 || (maximum ? s.Values[i] > s.Values[best] : s.Values[i] < s.Values[best])) best = i;
            }
            return best < 0 ? null : s.Coords[best];
        }

        /// <summary>The display unit of any metric name ("dBm", "%", …; "" when it has none).</summary>
        public static string UnitOf(string metric) => MetricUnit(metric);

        /// <summary>("Pout", 2) for <c>Pout_2f0_dBm</c>, ("Pin (delivered)", 3) for <c>PinDel_3f0_dBm</c>; ("", 0) otherwise.</summary>
        private static (string Kind, int N) HarmonicPower(string metric)
        {
            if (!LoadpullWaves.IsHarmonicPowerMetric(metric)) return ("", 0);
            bool pout = metric.StartsWith("Pout_", StringComparison.Ordinal);
            string mid = metric[(pout ? 5 : 7)..^6];
            return (pout ? "Pout" : "Pin (delivered)", int.Parse(mid, System.Globalization.CultureInfo.InvariantCulture));
        }

        private static string FormatCompression(double value)
        {
            string s = value.ToString("G6");
            if (s.Contains('.')) s = s.TrimEnd('0').TrimEnd('.');
            return s;
        }

        /// <summary>
        /// Deep-copy of all authoring and style fields. Computed/cached state
        /// (Grid, Scatter, Levels, MxpCoord, MxeCoord, polyline cache) is left
        /// null so the pasted trace re-fits on first draw.
        /// </summary>
        public ContourData Clone() => new ContourData
        {
            // Grid, FillGrid, Scatter, Levels, MxpCoord, MxeCoord left null — re-built on first draw.
            MetricName            = MetricName,
            ContourConstraintKind = ContourConstraintKind,
            ConstraintMetricName  = ConstraintMetricName,
            ConstraintValue       = ConstraintValue,
            CompressionReference  = CompressionReference,
            CompressionType       = CompressionType,
            FreqIndex             = FreqIndex,
            FreqLink              = FreqLink,
            FreqLinkName          = FreqLinkName,
            LoadpullGroup         = LoadpullGroup,
            Map                   = Map,
            LevelMode             = LevelMode,
            LevelStart            = LevelStart,
            LevelStep             = LevelStep,
            LevelStop             = LevelStop,
            LevelCount            = LevelCount,
            ShowIsoLines          = ShowIsoLines,
            ShowFill              = ShowFill,
            DrawLabels            = DrawLabels,
            SelectedFillKind      = SelectedFillKind,
            LineColor             = LineColor,
            StrokeWidth           = StrokeWidth,
            LineColorOverridden   = LineColorOverridden,
            LabelBackground       = LabelBackground,
            LabelSpacing          = LabelSpacing,
            ColorMap              = ColorMap,
            DisplayMxp            = DisplayMxp,
            DisplayMxe            = DisplayMxe,
            DisplayGridPoints     = DisplayGridPoints,
            GridPointColor        = GridPointColor,
            LabelForeground       = LabelForeground,
            GridPointSize         = GridPointSize,
            LevelFontSize         = LevelFontSize,
            FadeLineOpacity       = FadeLineOpacity,
            InterpKernel          = InterpKernel,
            Smoothing             = Smoothing,
            Epsilon               = Epsilon,
        };

        public IReadOnlyList<IsoPolyline>? GetPolylines()
        {
            var grid = Grid;
            if (grid == null || Levels.Levels.Length == 0) return null;

            if (!ReferenceEquals(grid, _cacheGrid) || !ReferenceEquals(Levels, _cacheLevels))
            {
                _cachedPolylines = ContourExtractor.Extract(grid, Levels);
                _cacheGrid       = grid;
                _cacheLevels     = Levels;
            }
            return _cachedPolylines;
        }
    }

    /// <summary>
    /// Creation-time defaults for contour trace level sets and display settings,
    /// centralised here so a future AppSettings pass can override them in one place.
    /// </summary>
    // DEFERRED (AppSettings): these values will be user-overridable from SettingsView in a future pass.
    public static class ContourDefaults
    {
        /// <summary>
        /// The RBF fit's shipped parameters, in ONE place (owner, 2026-08-18).
        ///
        /// <para>They had three independent copies — the persisted config, the runtime contour, and
        /// the trace card's own view-model — which is three chances for a default to be changed in two
        /// of them.</para>
        ///
        /// <para><b>Smoothing 0.1 with epsilon 0.5 is the owner's own measured working point</b> for
        /// multiquadric on real loadpull response surfaces, replacing scipy's 1e-3 / auto. On the
        /// reference bowl it is the only combination in the sweep with <b>zero</b> overshoot above the
        /// data maximum: a near-interpolating fit (smooth 1e-3) rings +0.07 dB past the data, which is
        /// what puts spurious closed contours just inside the peak. The cost is a deliberately
        /// approximating fit — nodes come back ~1.2 dB off — and for a contour display that is the
        /// right trade, because the surface between the nodes is what is being drawn.</para>
        ///
        /// <para><b>The kernel is thin-plate since 2026-10-07 (owner)</b>: on every loadpull dataset
        /// seen to date it draws visibly smoother contours than multiquadric at the same smoothing.
        /// Thin-plate <c>r²·ln r</c> takes no shape parameter, so <see cref="Epsilon"/> only matters
        /// once a user switches the card to multiquadric or Gaussian; with its linear tail, smoothing
        /// 0.1 measures +0.031 dB overshoot on the reference bowl (<c>Rbf2D.RequiresPolynomialTail</c>).
        /// A saved <c>.cdd</c> writes its kernel explicitly, so a trace saved on multiquadric stays on
        /// it; only a NEW trace, or a file with no kernel field, takes this default.</para>
        /// </summary>
        public const RbfKernel Kernel = RbfKernel.ThinPlate;

        /// <inheritdoc cref="Kernel"/>
        public const double Smoothing = 0.1;

        /// <summary>
        /// The shipped shape parameter, <b>stated rather than left on scipy's auto formula</b>.
        ///
        /// <para>Auto is a function of the node bounding box and the node count, so it moves when the
        /// tuner grid changes — two sweeps of the same device at different densities got different
        /// surfaces. 0.5 is roughly 2.5 × the auto value on a typical Γ grid and sits in the flat part
        /// of the accuracy curve for both multiquadric and Gaussian.</para>
        /// </summary>
        public const double Epsilon = 0.5;

        /// <summary>Returns the recommended (start, step, stop) level-set for a known metric name.
        /// Returns a generic 0:1:10 range for unrecognised metrics.</summary>
        public static (double Start, double Step, double Stop) LevelRange(string metric) => metric switch
        {
            "Pout_dBm" or "Pout"          => (-30.0, 0.5,  60.0),
            "Efficiency" or "DE"          => (  0.0, 5.0, 100.0),
            "PAE"                         => (  0.0, 5.0, 100.0),
            "Gain" or "Gt_dB" or "Gp_dB" or "Gt" or "Gp" => (-10.0, 0.5,  50.0),
            "AMPM_deg" or "AMPM"          => (-200.0, 5.0, 200.0),
            "IRL_dB"                      => (-60.0, 2.0,   0.0),
            "IM3L_dBc" or "IM3U_dBc"      => (-100.0, 1.0,  0.0),
            "IM3L_dBm" or "IM3U_dBm"      => (-100.0, 1.0, 40.0),
            "OIP3_dBm"                    => (-10.0, 0.5,  70.0),
            "PinInc_dBm" or "PinDel_dBm"  => (-30.0, 0.5,  60.0),
            _ when RfCore.Loadpull.LoadpullWaves.IsHarmonicPowerMetric(metric) => (-60.0, 1.0, 60.0),
            _                             => (  0.0, 1.0,  10.0),
        };

        /// <summary>ShowFill is OFF by default on Smith/Polar (Γ-plane), ON for Rect (Z-plane).</summary>
        public static bool ShowFillDefault(SurfacePlane plane) => plane == SurfacePlane.Z;
    }
}

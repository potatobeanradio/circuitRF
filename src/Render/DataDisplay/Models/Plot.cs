// ================================================================
//  Plot.cs  —  Plot model  (pure data + logic, no drawing)
//
//  Ported from splotRF/src/Models/Plot.cs — namespace renamed to
//  CircuitRF.Ui.DataDisplay.  AppSettings.GoldenAspectRatio is
//  inlined as the golden ratio constant (≈ 1.618033988749895).
// ================================================================

using CircuitRF.Design.Smith;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using SkiaSharp;
using System.Text;

namespace CircuitRF.Render.DataDisplay
{
    // ============================================================
    //  FreqUnit
    // ============================================================

    public enum FreqUnit { Hz, kHz, MHz, GHz, THz, ZHz, YHz }

    public static class FreqUnitExtensions
    {
        private static readonly Dictionary<FreqUnit, double> ScaleMap = new()
        {
            { FreqUnit.Hz,  1      },
            { FreqUnit.kHz, 1e-3   },
            { FreqUnit.MHz, 1e-6   },
            { FreqUnit.GHz, 1e-9   },
            { FreqUnit.THz, 1e-12  },
            { FreqUnit.ZHz, 1e-21  },
            { FreqUnit.YHz, 1e-24  }
        };

        /// <summary>Multiply a frequency in Hz by Scale to get the display value.</summary>
        /// <summary>The same seven facts as <see cref="ScaleMap"/>, as DECADE EXPONENTS. Keep the
        /// two tables in step — they are one fact written twice, and this one exists because a
        /// RATIO of two entries of the other is not a power of ten: <c>1e-3 / 1e-6</c> is
        /// 1000.0000000000001, and a window rescaled by that puts its own left-hand sample a
        /// hair outside itself.</summary>
        private static readonly Dictionary<FreqUnit, int> DecadeMap = new()
        {
            { FreqUnit.Hz,   0 },
            { FreqUnit.kHz,  3 },
            { FreqUnit.MHz,  6 },
            { FreqUnit.GHz,  9 },
            { FreqUnit.THz, 12 },
            { FreqUnit.ZHz, 21 },
            { FreqUnit.YHz, 24 }
        };

        public static double Scale(this FreqUnit u) =>
            ScaleMap.TryGetValue(u, out var s) ? s : 1.0;

        /// <summary>
        /// The factor that turns a value written in <paramref name="from"/> into the same value
        /// written in <paramref name="to"/> — exactly, because it is one power of ten rather than
        /// the quotient of two.
        /// </summary>
        public static double ConversionFactor(FreqUnit from, FreqUnit to)
        {
            if (from == to) return 1.0;
            if (!DecadeMap.TryGetValue(from, out int a) || !DecadeMap.TryGetValue(to, out int b))
                return to.Scale() / from.Scale();
            // A value written in a SMALLER unit carries a bigger number: 1 MHz is 1000 kHz, and
            // MHz sits three decades above kHz.
            return Math.Pow(10.0, a - b);
        }

        public static string Description(this FreqUnit u) => u.ToString();
    }

    // ============================================================
    //  PlotType
    // ============================================================

    /// <summary>
    /// <b>Four kinds, and the fourth is why the fifth fits.</b> <see cref="Table"/> has no x axis, no
    /// y axis and no <see cref="Axes.Window"/> in the sense the other three use one, and it has
    /// worked that way since before ANT-10 asked whether a non-2D kind belonged here at all
    /// (brief-antenna-10-pattern-3d.md §2). Every seam a plot kind passes through is an early return
    /// or an additive <c>switch</c> case, and <see cref="PlotTypeExtensions.IsRect"/> and
    /// <see cref="PlotTypeExtensions.IsComplex"/> are POSITIVE predicates over named members, so a
    /// new kind is false for both and needs no third predicate threaded anywhere.
    /// </summary>
    public enum PlotType
    {
        Smith, Polar, Rect, Table,

        /// <summary>ANT-10: a pattern r(θ, φ) in dB over a floor, drawn as a rotatable surface.
        /// <b>Not the default pattern view</b> — the principal-plane cuts of ANT-7 are, and they tell
        /// an engineer more about an antenna than a 3D lobe does.</summary>
        Surface3D,
    }

    /// <summary>Where a plot draws its legend (R-dfr26-6-2): nowhere, in the plot box's top-right
    /// corner, or in a band under the plot.</summary>
    /// <summary>Where a plot's legend is drawn. <see cref="Floating"/> is a box the user dragged out of the plot: it sits on
    /// the Data Display canvas at <see cref="Plot.LegendPos"/>, as a marker info box does. Appended, so a stored name
    /// keeps its meaning.</summary>
    public enum LegendPlacement { Off, Inside, Below, Floating }

    public static class PlotTypeExtensions
    {
        public static string Description(this PlotType t) => t switch
        {
            PlotType.Smith => "Smith Chart",
            PlotType.Polar => "Polar Plot",
            PlotType.Rect  => "Rectangular Plot",
            PlotType.Table  => "Table",
            PlotType.Surface3D => "3D Pattern",
            _              => t.ToString()
        };
        public static bool IsRect   (this PlotType t) => t == PlotType.Rect;

        /// <summary>The 3D pattern surface. Its own predicate rather than an <c>IsPlanar</c> over
        /// the other four, because every call site that needs it is asking "is this the surface",
        /// never "is this planar".</summary>
        public static bool IsSurface(this PlotType t) => t == PlotType.Surface3D;
        public static bool IsComplex(this PlotType t) => t == PlotType.Smith || t == PlotType.Polar;
    }

    // ============================================================
    //  Plot
    // ============================================================

    public class Plot
    {
        // ---- Static layout constants ------------------------------------

        public static double SmithAspect = 1.0;
        // Golden ratio — inlined from AppSettings.GoldenAspectRatio (not ported in 7.1b)
        public static double RectAspect  = 1.618033988749895;
        public static double TableAspect = 1.0;

        // ---- Identity ---------------------------------------------------

        public Guid Id { get; set; } = Guid.NewGuid();

        // ---- Plot type --------------------------------------------------

        public PlotType PlotType { get; private set; } = PlotType.Smith;

        // ---- Frequency units --------------------------------------------

        private FreqUnit _freqUnits = FreqUnit.GHz;

        /// <summary>
        /// The unit the X axis of a frequency plot is DISPLAYED in. Assigning it rebuilds every
        /// trace's path in the new unit — and rescales a PINNED X window to match, which is the half
        /// that was missing.
        ///
        /// <para><b>A pinned window is a range of FREQUENCIES, not a range of numbers</b>
        /// (owner-reported, 2026-09-14). Every point moves by the unit ratio here; the window did
        /// not, so a plot
        /// framed 1…10000 MHz with Autoscale X off became 1…10000 kHz the moment the unit changed —
        /// the same numbers, a thousandth of the span — and seven of the eleven points of a
        /// 1 MHz…2 GHz sweep went off the right edge with nothing said. It was reported as missing
        /// data-point markers, because the points that carried them were no longer on the
        /// picture.</para>
        ///
        /// <para>Only when the X axis actually tracks the unit (see <see cref="XAxisTracksFreqUnit"/>)
        /// — a cube swept in Vgs or Pin does not move at all — and only when the axis is PINNED:
        /// an autoscaled axis is reframed by the <c>Autoscale()</c> below and must not be touched
        /// twice.</para>
        /// </summary>
        public FreqUnit FreqUnits
        {
            get => _freqUnits;
            set
            {
                var from = _freqUnits;
                _freqUnits = value;
                RescalePinnedFrequencyWindow(from, value);
                foreach (var t in Traces) t.BuildPath(PlotType, FreqUnits);
                Autoscale();
            }
        }

        /// <summary>
        /// True when this plot's X axis is a frequency that moves with <see cref="FreqUnits"/> —
        /// every trace that owns an X label, and all of them, since a "plot versus" whose traces
        /// disagree has no single X quantity to rescale.
        /// </summary>
        public bool XAxisTracksFreqUnit
        {
            get
            {
                if (!PlotType.IsRect()) return false;   // Smith/Polar X is Re(Γ); a Table has no window
                var xs = XLabelTraces;
                if (xs.Count == 0) return false;
                foreach (var t in xs) if (!t.XIsFrequency) return false;
                return true;
            }
        }

        /// <summary>The same of the top X axis, whose traces may be of another quantity than X's.</summary>
        public bool X2TracksFreqUnit => X2Traces is { Count: > 0 } top && top.All(t => t.XIsFrequency);

        /// <summary>The trace that says what X is: the first one on it, or the first of all when none is.</summary>
        private Trace? XLeadTrace =>
            (PlotType == PlotType.Rect ? Traces.FirstOrDefault(t => !t.OnX2) : null) ?? Traces.FirstOrDefault();

        private void RescalePinnedFrequencyWindow(FreqUnit from, FreqUnit to)
        {
            if (from == to) return;

            double r = FreqUnitExtensions.ConversionFactor(from, to);
            if (!(r > 0) || !double.IsFinite(r) || r == 1.0) return;

            if (!Axes.X2.Autoscale && X2TracksFreqUnit) Axes.X2.SetRange(Axes.X2.Min * r, Axes.X2.Max * r);
            if (!XAxisTracksFreqUnit) return;

            // A limit area is a range of FREQUENCIES too, autoscaled or not (it is not framing, it is a spec).
            foreach (var a in LimitAreas)
            {
                a.XStart *= r;
                a.XEnd   *= r;
            }
            if (_autoscaleX) return;

            var w = Axes.Window;
            Axes.Window = new PlotRect(w.X * r, w.Y, w.Width * r, w.Height);
            var s = Axes.WindowSecondary;
            Axes.WindowSecondary = new PlotRect(s.X * r, s.Y, s.Width * r, s.Height);
            Axes.WindowState          = Axes.Window;
            Axes.WindowSecondaryState = Axes.WindowSecondary;
        }

        // ---- Axes -------------------------------------------------------

        public Axes Axes { get; set; } = new Axes();

        private Dictionary<PlotType, Axes> _axesStorage = new();

        // ---- Traces -----------------------------------------------------

        // NOT readonly, so RenderSnapshot can give a frame its own stable list — see there.
        private ObservableCollection<Trace> _traces = new();
        public ObservableCollection<Trace> Traces => _traces;

        /// <summary>
        /// Faded copies of <see cref="Traces"/> drawn from a tuning SNAPSHOT (brief-tuneopt-3 R-to3-9),
        /// under the live curves. Session-only by construction: nothing that writes a <c>.cdd</c> or
        /// autoscales, lists a legend or hit-tests reads this list — they all read
        /// <see cref="Traces"/> — and <c>circuitrf render</c> never fills it. See
        /// <see cref="SnapshotGhost"/>.
        /// <para>REPLACED whole, never edited in place, so <see cref="RenderSnapshot"/>'s memberwise
        /// copy hands a frame a list nobody is refilling under it.</para>
        /// </summary>
        public IReadOnlyList<Trace> GhostTraces { get; set; } = [];

        /// <summary>
        /// Traces of <see cref="Traces"/> whose data is older than the rest of the plot — an analysis the
        /// optimizer is not running (brief-tuneopt-10 R-to10-7) — drawn dimmed. Session-only, like
        /// <see cref="GhostTraces"/>, and replaced whole for the same reason.
        /// </summary>
        public IReadOnlySet<Trace> DimmedTraces { get; set; } = new HashSet<Trace>();

        /// <summary>Depth of the <see cref="BeginTraceBatch"/> scopes currently open.</summary>
        private int _traceBatchDepth;

        private void OnTracesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_traceBatchDepth > 0) return;
            SyncAxesInUse();
            SetAxesViewport();
            Autoscale();
        }

        /// <summary>
        /// A scope over a WHOLESALE replacement of <see cref="Traces"/>: the per-item
        /// <c>CollectionChanged</c> work is suppressed until it closes, and the caller decides what
        /// the window ends up being.
        /// </summary>
        /// <remarks>
        /// <b>This exists because a Clear-then-refill is N+1 autoscales, and one of them is of an
        /// EMPTY plot</b> — reported by the owner on 2026-09-19 as a Smith chart trace that glitches
        /// occasionally during a drag, mostly smooth and now and then not.
        /// The Smith Chart rebuilds every trace on every pointer move of a gripper or
        /// a constant-Q drag, and <see cref="OnTracesChanged"/> ran <see cref="Autoscale"/> on each
        /// of those mutations — so the window the user had panned to was re-fitted mid-gesture, from
        /// a trace set that was momentarily half there. It shows up "once in a while" because a fit
        /// only MOVES the window when the geometry's extent crosses what the current one holds.
        ///
        /// <para>Nothing is autoscaled when the scope closes. The two callers that hold one both set
        /// the window themselves afterwards — a refill that wants a fit asks for one.</para>
        /// </remarks>
        public IDisposable BeginTraceBatch()
        {
            _traceBatchDepth++;
            return new TraceBatch(this);
        }

        private sealed class TraceBatch : IDisposable
        {
            private Plot? _plot;
            internal TraceBatch(Plot plot) => _plot = plot;

            public void Dispose()
            {
                if (_plot is not { } p) return;
                _plot = null;
                if (--p._traceBatchDepth > 0) return;

                // What OnTracesChanged does MINUS the autoscale: the secondary axis and the viewport
                // are structural — a trace set that no longer needs a right-hand axis must not keep
                // one — and they cost nothing.
                p.SyncAxesInUse();
                p.SetAxesViewport();
            }
        }

        public bool          NeedsSecondary   => Traces.Any(t => t.UseSecondaryAxis);
        public List<Trace>   LeftAxisTraces   => TracesOn(YAxisId.Y);
        public List<Trace>   RightAxisTraces  => TracesOn(YAxisId.Y2);

        /// <summary>The traces drawn against one Y axis.</summary>
        public List<Trace> TracesOn(YAxisId axis) => Traces.Where(t => t.YAxisId == axis).ToList();

        public bool IsAxisShown(YAxisId axis) => axis switch
        {
            YAxisId.Y2 => Axes.ShowSecondary,
            YAxisId.Y3 => Axes.Y3.Show,
            YAxisId.Y4 => Axes.Y4.Show,
            _          => true,
        };

        /// <summary>The traces drawn against the second X axis.</summary>
        public List<Trace> X2Traces => Traces.Where(t => t.OnX2).ToList();

        /// <summary>The colour an axis is drawn in, or null for the plot's own (<see cref="AxisLook"/>).</summary>
        public SKColor? AxisColor(AxisId id)
        {
            var look = Axes.Look(id);
            if (look.Color is not null || look.From == AxisColorFrom.Plot) return look.Color;
            var on = Traces.Where(t => !t.IsHidden && (id switch
            {
                AxisId.X  => !t.OnX2,
                AxisId.X2 => t.OnX2,
                _         => t.YAxisId.ToString() == id.ToString(),
            })).ToList();
            bool traces = look.From == AxisColorFrom.Trace ? on.Count > 0 : id is AxisId.X2 or AxisId.Y3 or AxisId.Y4 && on.Count == 1;
            return traces ? on[0].Properties.LineColor : null;
        }

        /// <summary>
        /// Shows each axis beyond X and Y exactly while a trace is drawn against it. Y3, Y4 and X2 are a rectangular plot's
        /// alone, so a Smith or polar plot puts their traces on Y, or Y2 from the right.
        /// </summary>
        public void SyncAxesInUse()
        {
            bool rect = PlotType == PlotType.Rect;
            if (PlotType.IsComplex())
                foreach (var t in Traces) t.Slot = t.YAxisId is YAxisId.Y2 or YAxisId.Y4;
            Axes.ShowSecondary = NeedsSecondary;
            Axes.Y3.Show = rect && Traces.Any(t => t.YAxisId == YAxisId.Y3);
            Axes.Y4.Show = rect && Traces.Any(t => t.YAxisId == YAxisId.Y4);
            Axes.X2.Show = rect && Traces.Any(t => t.OnX2);
            Axes.XUnused = Axes.X2.Show && LimitAreas.Count == 0 && Traces.All(t => t.OnX2);
            Axes.YUnused = (Axes.Y3.Show || Axes.Y4.Show) && Traces.All(t => t.YAxisId != YAxisId.Y)
                        && LimitAreas.All(a => a.Axis != YAxisId.Y && IsAxisShown(a.Axis));
        }
        public bool          SupportsComplex  => PlotType != PlotType.Rect;

        // ---- Autoscale flags --------------------------------------------

        private bool _autoscaleX = true;
        public bool AutoscaleX
        {
            get => _autoscaleX;
            set { _autoscaleX = value; if (value) RunAutoscale("x"); }
        }

        private bool _autoscaleY = true;
        public bool AutoscaleY
        {
            get => _autoscaleY;
            set { _autoscaleY = value; if (value) RunAutoscale("y"); }
        }

        private bool _autoscaleRightY = true;
        public bool AutoscaleRightY
        {
            get => _autoscaleRightY;
            set { _autoscaleRightY = value; if (value) RunAutoscale("rightY"); }
        }

        private bool _autoscaleMag = true;
        public bool AutoscaleMag
        {
            get => _autoscaleMag;
            set { _autoscaleMag = value; if (value) RunAutoscale("both"); }
        }

        /// <summary>
        /// Whether autoscale on a complex-plane plot never shows less than the unit circle.
        ///
        /// <para><b>True for a Smith chart and false for a Polar plot, and that difference is the
        /// point.</b> A Smith chart's grid IS the unit disc — a Γ plane whose |Γ| = 1 circle is the
        /// chart, so shrinking inside it would draw a chart with no boundary. A Polar plot carries
        /// whatever the trace is: an impedance in ohms, an admittance in siemens, a loop gain. The
        /// unity floor made every one of those unreadable in one direction — a 1/H0 locus of a few
        /// tens of millisiemens collapsed to a dot at the origin, which is indistinguishable from a
        /// trace that is not being drawn at all.</para>
        /// </summary>
        public bool AutoscaleEnforceUnityMinimum { get; set; } = true;

        /// <summary>The effective floor: the property above, and never on a Polar plot.</summary>
        private bool UnityMinimumApplies
            => AutoscaleEnforceUnityMinimum && PlotType != PlotType.Polar;

        /// <summary>
        /// The <b>admittance grid</b> — the constant-g/constant-b family, mirrored from the
        /// impedance one and drawn in a faded red (owner instruction, 2026-09-19). <b>False by
        /// default</b>, so a <c>.cdd</c> written before this existed draws the picture it always
        /// drew. Ignored on every plot type but <see cref="PlotType.Smith"/>.
        /// </summary>
        /// <remarks>
        /// It lives on the plot rather than on <see cref="Axes"/> for <see cref="ShowPolarAngleLabels"/>'s
        /// reason: a plot keeps one <c>Axes</c> per plot type and swaps the whole object when the
        /// type changes, so a per-type setting would silently revert on a trip through another type
        /// and back. This is a property of the PLOT.
        /// </remarks>
        public bool ShowSmithAdmittanceGrid
        {
            get => SmithLook.Grid != SmithGridFamily.Z;
            set => SmithLook = SmithLook.WithAdmittanceGrid(value);
        }

        /// <summary>
        /// How the Smith chart is drawn: grid families and density, rim rings, rulers and outer |Γ|
        /// (docs/design/smith-chart.md §5.4a). <b>The default is the chart every plot drew before this
        /// existed.</b> A property of the plot for <see cref="ShowSmithAdmittanceGrid"/>'s reason, of which
        /// that flag is now a view; immutable and replaced whole, so <see cref="RenderSnapshot"/>'s copy
        /// is a frame's own. Ignored on every plot type but <see cref="PlotType.Smith"/>.
        /// </summary>
        public SmithChartLook SmithLook { get; set; } = SmithChartLook.Default;

        /// <summary>
        /// Points (Γ) the rulers under a Smith chart mark besides its selected markers — the Smith Chart
        /// tool's load point or selected node. Set by the host on every rebuild; not saved.
        /// </summary>
        public IReadOnlyList<System.Numerics.Complex> SmithRulerCursors { get; set; } = [];

        /// <summary>
        /// The legend — one entry per trace, its line beside its name (R-dfr26-6-2). <b>Off by default
        /// on every plot type</b>: a Rect plot already names its traces on the Y axis, and a Smith or
        /// Polar one on its label strips and the rows under the chart. Drawn on Rect, Smith and Polar.
        /// A property of the plot, for <see cref="ShowSmithAdmittanceGrid"/>'s reason.
        /// </summary>
        public LegendPlacement Legend { get; set; }

        /// <summary>
        /// Where a <see cref="LegendPlacement.Floating"/> legend's box sits, in Data Display LOGICAL coordinates — the
        /// space a plot container's Left/Top and a marker's <see cref="Marker.InfoBoxPos"/> are in — so it stays put
        /// when the plot is moved, exactly as an info box does. NaN for any other placement, and for a floating legend
        /// nobody has placed (a hand-written file), which <see cref="LegendRenderer.DefaultFloatingPosition"/> places.
        /// </summary>
        public PlotPoint LegendPos { get; set; } = new(double.NaN, double.NaN);

        public bool ShowMarkerTable { get; set; }
        public bool MarkerTableShowInfoBoxes { get; set; }
        public PlotPoint MarkerTablePos { get; set; } = new(double.NaN, double.NaN);

        /// <summary>The marker table's own card choice; null follows the plot's <see cref="Card"/>, as a new marker
        /// box does.</summary>
        public bool? MarkerTableCard { get; set; }

        /// <summary>Whether the marker table is drawn on a card.</summary>
        public bool MarkerTableOnCard => MarkerTableCard ?? Card;

        /// <summary>The marker table stays where it is: a drag of the table, or of its plot, leaves it in place.</summary>
        public bool MarkerTablePositionLocked { get; set; }

        /// <summary>
        /// Draw the limits of the goals this plot's traces draw (brief-yield-8 R-ya8-3). <b>Null is the default:
        /// on</b> — a spec line exists only where a trace's source records its goals, which is a yield result — so
        /// the toggle is a way to turn them OFF, or to say ON explicitly. A property of the plot, for
        /// <see cref="ShowSmithAdmittanceGrid"/>'s reason.
        /// </summary>
        public bool? ShowSpecLines { get; set; }

        /// <summary>Whether spec lines are drawn: <see cref="ShowSpecLines"/>, defaulting to on.</summary>
        public bool SpecLinesOn => ShowSpecLines ?? true;

        /// <summary>
        /// The user's hatched limit areas (<see cref="LimitArea"/>), drawn on a Rect plot in its displayed units.
        /// Saved with the plot.
        /// </summary>
        public List<LimitArea> LimitAreas { get; set; } = new();

        /// <summary>
        /// The names a categorical X axis is labelled with (brief-yield-9 R-ya9-5): the labels of the bars a Rect plot
        /// draws over a labelled axis whose values are 1…N — a contribution Pareto's contributors — or null when the
        /// plot's X is a number. Every bar trace on the plot must agree, or the axis stays numeric.
        /// </summary>
        public IReadOnlyList<string>? XCategoryLabels() => XCategories()?.Labels;

        /// <summary>
        /// <see cref="XCategoryLabels"/>, and the X value the first name stands at: name k is drawn at
        /// <c>First + k</c>.
        ///
        /// <para>Bars keep the Pareto's rule exactly — every bar trace labelled, over 1…N, all agreeing — and lines are
        /// not looked at beside them. A plot of LINES only is categorical too when every curve on it is drawn over one
        /// labelled axis of consecutive whole numbers, which is how a quantity "at each node" or "at each stage" comes
        /// out (the RF Chain Budget's levels, over IN and the stages from 0): the names are what that axis means, and
        /// the numbers were only its storage. One unlabelled curve, or two that disagree, and the axis stays numeric,
        /// because a name at a whole number would then be a claim about a curve it does not describe. A trace on X2 is
        /// not on this axis and says nothing about it.</para>
        /// </summary>
        public (IReadOnlyList<string> Labels, double First)? XCategories()
        {
            if (PlotType != PlotType.Rect) return null;

            var onX = Traces.Where(t => !t.OnX2).ToList();
            if (onX.Any(t => t.DrawsBars))
            {
                IReadOnlyList<string>? bars = null;
                foreach (var t in onX)
                {
                    if (!t.DrawsBars) continue;
                    if (t.CubeXLabels is not { Count: > 0 } l || t.CubeXValues is not { } xs || xs.Count != l.Count) return null;
                    for (int k = 0; k < xs.Count; k++) if (xs[k] != k + 1) return null;
                    if (bars is not null && !bars.SequenceEqual(l)) return null;
                    bars = l;
                }
                return bars is null ? null : (bars, 1.0);
            }

            IReadOnlyList<string>? labels = null;
            double first = double.NaN;
            foreach (var t in onX)
            {
                // An annotation, or a curve with nothing to draw yet (a simulated level before its bench has run), says
                // nothing about the axis.
                if (t.IsAnnotation || t.CubeXValues is not { Count: > 0 } xs) continue;
                if (t.CubeXLabels is not { Count: > 0 } l || xs.Count != l.Count) return null;
                if (xs[0] != Math.Round(xs[0])) return null;
                for (int k = 1; k < xs.Count; k++) if (xs[k] != xs[0] + k) return null;
                if (labels is not null && (first != xs[0] || !labels.SequenceEqual(l))) return null;
                (labels, first) = (l, xs[0]);
            }
            return labels is null ? null : (labels, first);
        }

        /// <summary>
        /// Markers on this plot are placed <b>anywhere</b> rather than on a curve — see
        /// <see cref="Marker.FreePosition"/>, which is the per-marker flag this one sets on the
        /// markers the plot creates.
        /// </summary>
        /// <remarks>
        /// <b>Off everywhere but the Smith Chart document</b>, which sets it in
        /// <c>SmithPlotBuilder.Configure</c>. It is deliberately not persisted in a <c>.cdd</c>: it
        /// is a property of the TOOL hosting the plot, not of the picture, and the markers
        /// themselves each carry the flag that actually decides how they are placed.
        /// </remarks>
        public bool FreeMarkers { get; set; }

        // ---- The dB radial mode (ANT-7 §2) ------------------------------

        /// <summary>
        /// How this plot's RADIUS is read. <see cref="PolarRadialMode.Linear"/> is every polar plot
        /// that existed before ANT-7 and stays the default; <see cref="PolarRadialMode.Db"/> makes it
        /// a pattern plot. Ignored on every other plot type.
        /// </summary>
        public PolarRadialMode PolarRadial { get; set; } = PolarRadialMode.Linear;

        /// <summary>
        /// Where the centre of a Db-radial plot is, RELATIVE TO THE OUTER RING — so −40 means the
        /// centre is 40 dB below whatever the outer ring turned out to be, and the control means the
        /// same thing whether the reference is the peak or an absolute value.
        ///
        /// <para>It is a control rather than a constant because a high-directivity pattern and a
        /// near-isotropic one want different ones: 40 dB of disc on a pattern whose whole variation
        /// is 3 dB is a dot at the rim.</para>
        /// </summary>
        public double PolarDbFloor { get; set; } = -40.0;

        /// <summary>Ring spacing in dB. 10 is what a pattern is read on.</summary>
        public double PolarDbRingStep { get; set; } = 10.0;

        /// <summary>Whether the outer ring is the data's own peak or a value the author named.</summary>
        public PolarDbReferenceMode PolarDbReference { get; set; } = PolarDbReferenceMode.Peak;

        /// <summary>The outer-ring value when <see cref="PolarDbReference"/> is
        /// <see cref="PolarDbReferenceMode.Absolute"/>. Ignored otherwise.</summary>
        public double PolarDbReferenceValue { get; set; } = 0.0;

        /// <summary>
        /// The unit the radial numbers are in — "dBi" for a gain pattern, "dB(W/sr)" for radiation
        /// intensity. Empty means "take it from the cube, and fall back to dB": a cube VALUE unit is
        /// not something every source carries, and a bare "dB" is honest where "dBi" would be a claim.
        /// </summary>
        public string PolarDbUnit { get; set; } = "";

        /// <summary>
        /// <b>Bearings around the rim — the numbers a measured pattern plot is read against</b>
        /// (owner request, 2026-09-11). Spokes every 30&#176; with the angle printed OUTSIDE the
        /// boundary ring, which is where an antenna-range plot puts them.
        ///
        /// <para><b>Off by default</b>, so every <c>.cdd</c> written before this draws the picture
        /// it always drew; and it is one switch for BOTH kinds of polar plot, because a locus has a
        /// bearing too — it is just a different one. The label ring follows the plot's own angular
        /// convention rather than imposing one: a PATTERN reads 0&#176; at the top increasing
        /// clockwise (<see cref="PolarPatternAngle.Point"/>'s compass), and a LOCUS reads 0&#176; at
        /// the right increasing counter-clockwise, because there the angle is the PHASE of a complex
        /// number and the plane is the complex plane. Printing one convention's numbers around the
        /// other's plot would be worse than printing none.</para>
        ///
        /// <para>Turning it on shrinks the disc rather than overprinting it —
        /// <see cref="PlotRenderer.ComplexAngleLabelMargin"/> — so the numbers live in a gap that is
        /// part of the layout and a trace at the outer ring still reads cleanly.</para>
        /// </summary>
        public bool ShowPolarAngleLabels { get; set; }

        /// <summary>True when this plot is drawing a pattern rather than a locus.</summary>
        public bool IsPolarPattern => PlotType == PlotType.Polar && PolarRadial == PolarRadialMode.Db;

        /// <summary>
        /// True when this plot carries a <see cref="PatternScale"/> at all — the polar cut in its dB
        /// radial mode, or ANT-10's surface.
        ///
        /// <para><b>The surface has no mode to switch.</b> A 3D pattern IS a radius in dB above a
        /// floor (ANT-10 §1); there is no linear reading of it that means anything, so
        /// <see cref="PolarRadialMode"/> does not apply and is not consulted.</para>
        /// </summary>
        public bool IsPatternPlot => IsPolarPattern || PlotType == PlotType.Surface3D;

        // ---- ANT-10: the 3D pattern surface ------------------------------

        /// <summary>Where the eye is. Persisted with the plot, so a `.cdd` reopens on the view it was
        /// saved from and <c>circuitrf render</c> draws that same view.</summary>
        public PatternCamera SurfaceCamera { get; set; } = PatternCamera.Default;

        /// <summary>
        /// The ramp the surface is coloured by. <b>The contour renderer's own enum</b>, sampled by
        /// its own <c>ContourColormaps.Sample</c> — ANT-10 §7 forbids a third colour ramp and this
        /// is the second, not a new one.
        ///
        /// <para><b>The DEFAULT is not the contour's own <c>Bone</c>, and it was measured rather
        /// than chosen.</b> A contour is drawn INSIDE a framed chart, so a ramp that ends at white
        /// or at black is bounded by the axes whatever the theme. A surface is not: it is a free
        /// shape on the page, and a facet the colour of the background has no edge at all. Of the
        /// thirteen ramps, exactly two — <c>Cool</c> and <c>Winter</c> — have NEITHER end at white
        /// nor near-black, and are therefore legible on both themes; <c>Cool</c> is the one whose
        /// floor (cyan) is also bright enough to read on the dark one. Every other ramp remains
        /// available and is persisted, so an author who wants the conventional black-to-white heat
        /// map has it.</para>
        /// </summary>
        public ContourColorMap SurfaceColorMap { get; set; } = ContourColorMap.Cool;

        /// <summary>
        /// Whether the ground plane is drawn as a disc at θ = 90°. On by default and §4 says why: a
        /// hemisphere floating above nothing reads as a complete, very good antenna.
        /// </summary>
        public bool SurfaceShowGroundDisc { get; set; } = true;

        /// <summary>Whether the scene's x/y/z axes are drawn. On by default — "a pattern with no axes
        /// is a shape" (§3).</summary>
        public bool SurfaceShowAxes { get; set; } = true;

        /// <summary>
        /// <b>Whether the colour bar is drawn — the legend that says what the colours MEAN.</b> On by
        /// default, and it is now drawn at every canvas size.
        ///
        /// <para>Reported 2026-09-11: the legend stopped being drawn once the Data Display was
        /// zoomed out past a threshold, and it was asked to stay at every zoom level. It was gated
        /// on the label font coming out at least 4 px — a rule about whether TEXT is worth drawing,
        /// applied to the whole legend — so a zoomed-out board silently lost the one thing that says
        /// whether a colour is the peak or the floor. The bar is drawn whatever the size and its
        /// numbers take a floor; a small legend is readable when the user zooms back in, and an
        /// absent one is a picture that has changed meaning.</para>
        ///
        /// <para>A SETTING rather than always-on, because it is the one piece of chrome that costs
        /// width: on a narrow plot the scene is what is left after the bar, and a user framing a
        /// figure may want that width back.</para>
        /// </summary>
        public bool SurfaceShowLegend { get; set; } = true;

        /// <summary>The resolved radial scale, or null when this is not a pattern plot. Rebuilt by
        /// <see cref="RefreshPolarPattern"/>; never set from outside.</summary>
        public PolarPatternScale? PatternScale { get; private set; }

        /// <summary>
        /// Resolves the radial scale from EVERY trace on the plot at once and pushes it onto each of
        /// them, rebuilding their paths when it changed.
        ///
        /// <para><b>Why the plot owns this and a trace cannot.</b> A trace builds its own path the
        /// moment its data is set (<c>Trace.SetCubeData</c>), which is before the plot knows what
        /// else is on it — and a normalised reference is a property of the whole plot, not of one
        /// curve. So the scale is resolved here, at the two points every caller already passes
        /// through after resolving traces: <see cref="Autoscale"/> and
        /// <see cref="RestoreAxesFromConfig"/>.</para>
        /// </summary>
        public void RefreshPolarPattern()
        {
            PolarPatternScale? scale = IsPatternPlot ? BuildPatternScale() : null;

            bool changed = !Equals(scale, PatternScale);
            PatternScale = scale;

            foreach (var t in Traces)
            {
                bool traceChanged = !Equals(t.PatternScale, scale);
                t.PatternScale = scale;
                if (changed || traceChanged) t.BuildPath(PlotType, FreqUnits);
            }
        }

        private PolarPatternScale? BuildPatternScale()
        {
            double step = PolarDbRingStep > 0 ? PolarDbRingStep : 10.0;
            // A floor at or above the outer ring is not a disc. Clamped to one ring rather than
            // refused: the control is a spinner and a user dragging it past zero wants the smallest
            // legible scale, not an empty plot.
            double depth = PolarDbFloor < 0 ? -PolarDbFloor : step;

            double peak = double.NegativeInfinity;
            string unit = PolarDbUnit;
            foreach (var t in Traces)
            {
                if (t.IsContourTrace || t.IsSummaryColumn) continue;
                double p = t.PatternPeakDb();
                if (double.IsFinite(p) && p > peak) peak = p;
                if (unit.Length == 0 && t.PatternDbUnit is { Length: > 0 } u) unit = u;
            }

            bool normalised = PolarDbReference == PolarDbReferenceMode.Peak;
            double reference = normalised ? peak : PolarDbReferenceValue;

            // No finite sample anywhere — every trace is empty or unresolved. A plot with no data
            // still needs a grid to say what it WOULD show, so the scale is built on the author's own
            // numbers with the peak standing in at 0.
            if (!double.IsFinite(reference)) reference = 0.0;

            int above = 0;
            if (!normalised)
                foreach (var t in Traces)
                {
                    if (t.IsContourTrace || t.IsSummaryColumn) continue;
                    above += t.PatternCountAbove(reference);
                }

            return new PolarPatternScale
            {
                ReferenceDb         = reference,
                FloorDb             = reference - depth,
                RingStepDb          = step,
                Normalised          = normalised,
                Unit                = unit.Length > 0 ? unit : "dB",
                AboveReferenceCount = above,
            };
        }

        // ---- Display options --------------------------------------------

        public bool   ShowWatermark      { get; set; } = false;
        public string CustomTitle    { get; set; } = "";
        /// <summary>
        /// True where this plot is a READ-OUT its owner controls: the Plot Inspector may restyle it
        /// but not re-aim it.
        /// </summary>
        /// <remarks>
        /// <b>For a plot that is a read-out of a design rather than a document.</b> railRF's |Z|
        /// plot rebuilds every trace from the sweep on each re-solve — which happens on every
        /// committed edit — so anything that changes WHAT IS SHOWN is gone by the next keystroke.
        /// The inspector still opens, because what the user wants from it (the Y unit, the colour,
        /// the line) is presentation and is carried across those rebuilds; what is hidden is the
        /// half that cannot be.
        ///
        /// <para>Hidden rather than disabled, throughout: a permanently grey control is one the user
        /// goes on trying, and several of these are comboboxes that would sit empty taking up the
        /// width of the panel.</para>
        ///
        /// <para><b>What it governs</b> — the plot TYPE (this plot is the kind it is), the trace SET
        /// (no Add, no per-card trash), and each trace's DATA selection (the source combo, the
        /// group and quantity pickers, and <c>vs X</c>). It governs nothing about how a trace looks,
        /// which is the whole point of still opening the panel.</para>
        ///
        /// <para>Plot-wide rather than per-trace, because the rule is about who owns the CONTENT. It
        /// says nothing about any one trace.</para>
        /// </remarks>
        public bool   IsFixedReadout { get; set; } = false;

        /// <summary>
        /// Re-opens the TRACE SET on a fixed read-out: the inspector's <b>Add</b> button and each
        /// card's remove button come back, while the plot TYPE stays the kind it is.
        /// </summary>
        /// <remarks>
        /// <b><see cref="IsFixedReadout"/> means two things and only one of them is wanted here.</b>
        /// The Smith Chart tool rebuilds every trace it DERIVES from the design on each edit, which
        /// is why the flag is set — but a trace the user added in the inspector is reference
        /// material the DOCUMENT can carry, and it survives the rebuild because the document is
        /// harvested and re-resolved. So the two halves come apart: the type stays fixed, the set
        /// opens.
        ///
        /// <para><b>Default false, and it must stay false everywhere else.</b> railRF's
        /// <c>ImpedancePlot</c> and the Match Designer's two response plots set only
        /// <see cref="IsFixedReadout"/>, and neither has anywhere to write a user-added trace down
        /// — one added there would be silently discarded on the next solve, which is exactly the
        /// failure the flag was introduced to prevent.</para>
        ///
        /// <para>It says nothing about which traces are the owner's: that is
        /// <see cref="Trace.ExcludeFromAxisLabels"/>, which the Smith Chart tool already sets on
        /// everything it derives.</para>
        /// </remarks>
        public bool   AllowUserTraces { get; set; } = false;

        public bool   CustomTitleOn  { get; set; } = false;

        /// <summary>Draw the plot on the display's card — the rounded panel controls and marker boxes sit on
        /// (<see cref="CardStyle"/>). Off by default, so a plot looks as it always has.</summary>
        public bool   Card           { get; set; } = false;

        /// <summary>Lock Position: the plot is neither moved nor resized on the canvas; it is still selected, edited,
        /// panned and zoomed. Off by default.</summary>
        public bool   PositionLocked { get; set; } = false;

        /// <summary>Renders <see cref="Title"/> in bold. Defaults false — every existing plot keeps
        /// its regular-weight title; harmonicaRF's Loadline/Power Sweep/Time Domain plots opt in
        /// (<c>HarmonicaPanelRenderer</c>'s own three <c>Build*Plot</c> methods).</summary>
        public bool   CustomTitleBold { get; set; } = false;

        /// <summary>The title's size in percent of its ordinary size, which is about twice the axis labels'.</summary>
        public double TitleSize { get; set; } = 100;

        /// <summary>The title's font size in the axes' own units (<see cref="Axes.FontSizeLabel"/>'s), before the canvas scale.</summary>
        public double TitleFontSize => Axes.FontSizeLabel * 1.4 * TitleSize / 100;

        public string CustomXLabel   { get; set; } = "";
        public bool   CustomXLabelOn { get; set; } = false;
        public string CustomYLabel   { get; set; } = "";
        public bool   CustomYLabelOn { get; set; } = false;
        public string CustomY2Label  { get; set; } = "";
        public bool   CustomY2LabelOn{ get; set; } = false;

        public string Title
        {
            get
            {
                if (CustomTitleOn) return CustomTitle;
                var parts = Traces
                    .Where(t => t.IsContourTrace)
                    .Select(t => t.ContourData!.TitleString())
                    .ToList();
                return parts.Count > 0 ? string.Join(" / ", parts) : "";
            }
        }

        public string YLabel
        {
            get
            {
                if (CustomYLabelOn) return CustomYLabel;
                if (PlotType == PlotType.Rect && Traces.Any(t => t.IsContourTrace))
                    return "Imaginary (Ω)";
                return "";
            }
        }

        public string Y2Label => CustomY2LabelOn ? CustomY2Label : "";

        public string XLabel
        {
            get
            {
                if (CustomXLabelOn) return CustomXLabel;

                // Smith/Polar contour: no freq label.
                if (PlotType.IsComplex() && Traces.Any(t => t.IsContourTrace)) return "";

                // Rect contour (Z-plane): impedance axis labels.
                if (PlotType == PlotType.Rect && Traces.Any(t => t.IsContourTrace))
                    return "Real (Ω)";

                // A trace on the top X axis names that one, not this.
                if (Axes.XUnused) return "";
                if (XLeadTrace is { IsCubeBound: true } lead)
                    return XLabelFor(lead);

                // Network/SNP behavior (unchanged).
                string u = FreqUnits.Description();
                if (Traces.Count == 0 || !SupportsComplex)
                    return $"freq ({u})";
                string min = (FreqUnits.Scale() * Traces[0].MinFreq).ToString($"G{Axes.NumDigitsXAxis}");
                string max = (FreqUnits.Scale() * Traces[0].MaxFreq).ToString($"G{Axes.NumDigitsXAxis}");
                return FreqSpanLabel(min, max, u);
            }
        }

        /// <summary>A frequency span as an axis caption: <c>freq (3 to 5 GHz)</c>, or <c>freq (4 GHz)</c> when the span is one
        /// frequency — a Smith chart drawn at one frequency (brief NZ-2's circles) says which, not "4 to 4".</summary>
        internal static string FreqSpanLabel(string min, string max, string unit)
            => min == max ? $"freq ({min} {unit})" : $"freq ({min} to {max} {unit})";

        /// <summary>
        /// The X-axis label ONE trace would carry — the cube's X-axis name and unit, or the X spec
        /// text for a "plot versus" trace (whose X data is a quantity, not an axis, and therefore
        /// carries no unit: cube VALUES have no unit anywhere in the data model, only axes do).
        /// <para>Per-trace because a plot may legitimately hold traces with DIFFERENT X quantities
        /// once "vs" exists (Gain vs Pout beside Gain vs Pin) — see <see cref="XLabelsDiffer"/>.</para>
        /// </summary>
        public string XLabelFor(Trace t)
        {
            if (!t.IsCubeBound)
            {
                string u = FreqUnits.Description();
                if (!SupportsComplex) return $"freq ({u})";
                string mn = (FreqUnits.Scale() * t.MinFreq).ToString($"G{Axes.NumDigitsXAxis}");
                string mx = (FreqUnits.Scale() * t.MaxFreq).ToString($"G{Axes.NumDigitsXAxis}");
                return FreqSpanLabel(mn, mx, u);
            }

            string axisName = t.CubeXAxisName;
            string? unit    = t.CubeXUnit;
            if (string.IsNullOrEmpty(axisName)) axisName = "x";
            bool isFreq = unit is "Hz" or "kHz" or "MHz" or "GHz";
            // A harmonic axis is frequency only where the trace places each order at its frequency; otherwise its values
            // are orders, and "freq (GHz)" under 0…5 would be wrong.
            bool isHarmonicAxis = t.HarmonicXIsFrequency;
            if (isFreq || isHarmonicAxis)
                return $"freq ({FreqUnits.Description()})";
            // θ and φ, not "theta" and "phi" — the same mapping the trace card's axis rows and the
            // Y-axis label read (AxisSymbols), so a rectangular cut and the polar one beside it
            // cannot name one axis two ways.
            string shown = AxisSymbols.Display(axisName);
            return string.IsNullOrEmpty(unit) ? shown : $"{shown} ({unit})";
        }

        /// <summary>
        /// The unit suffix shown beside the X-axis limits — "(GHz)" for a frequency X, the axis's own
        /// unit for a unit-bearing sweep, and EMPTY when the X quantity has no unit (a versus X, or a
        /// bare sweep variable). It used to be hardcoded to the frequency unit for every Rect plot, so
        /// a Pin sweep's limits were already labelled "(GHz)" before "plot versus" existed.
        /// </summary>
        public string XAxisUnitLabel
        {
            get
            {
                if (!PlotType.IsRect()) return "";
                if (XLeadTrace is not { IsCubeBound: true } lead) return $"({FreqUnits.Description()})";
                string label = XLabelFor(lead);
                int open = label.LastIndexOf('(');
                return open >= 0 && label.EndsWith(")", StringComparison.Ordinal) ? label[open..] : "";
            }
        }

        /// <summary>Non-contour traces, in plot order — the ones that own an X label row.</summary>
        public IReadOnlyList<Trace> XLabelTraces =>
            Traces.Where(t => !t.IsContourTrace && !t.IsSummaryColumn && !(PlotType == PlotType.Rect && t.OnX2)).ToList();

        /// <summary>The top X axis's label: the typed one, else what its traces' X is; two different quantities are both
        /// named.</summary>
        public string X2Label => Axes.X2.LabelOn
            ? Axes.X2.Label
            : string.Join(", ", X2Traces.Select(XLabelFor).Where(l => l.Length > 0).Distinct());

        /// <summary>
        /// True when the traces on this plot do NOT share one X quantity — the case "plot versus"
        /// makes reachable. The Rect renderer then draws ONE X label row per trace, in the trace's
        /// own colour, exactly as the Y labels have always been drawn; with a shared X it keeps the
        /// single centred label.
        /// </summary>
        public bool XLabelsDiffer
        {
            get
            {
                if (CustomXLabelOn) return false;
                var traces = XLabelTraces;
                if (traces.Count < 2) return false;
                string first = XLabelFor(traces[0]);
                for (int i = 1; i < traces.Count; i++)
                    if (!string.Equals(XLabelFor(traces[i]), first, StringComparison.Ordinal)) return true;
                return false;
            }
        }

        // ---- Table view -------------------------------------------------

        public double         ColumnWidth                 { get; set; } = 115;
        public bool           TableViewAscendingSortOrder { get; set; } = true;
        public int            TableViewScrollIndex        { get; set; } = 0;

        // ---- Summary-table state (Phase 7.5) ----------------------------
        // Table-wide controls: which optimum, how metrics are read, and the single shared compression.
        // Only meaningful when PlotType == Table with summary traces; ignored otherwise.
        public TableOptimum  TableOptimum     { get; set; } = TableOptimum.Mxp;
        public TableReadMode TableReadMode    { get; set; } = TableReadMode.Interp;
        public double        TableCompression { get; set; } = 3.0;

        /// <summary>The marker a summary table reads at when <see cref="TableOptimum"/> is <c>AtMarker</c> — its id
        /// (brief-ddl-3 R-ddl3-5). Null otherwise.</summary>
        public string?       TableMarkerLink     { get; set; }
        /// <summary>That marker's name as last seen, for the file and the picker.</summary>
        public string?       TableMarkerLinkName { get; set; }
        /// <summary>The load that marker last gave, set by the link resolution and read by <c>SummaryResolve</c>, so every
        /// rebuild of the table — a compression change, a re-run — reads at it. Never saved.</summary>
        public LinkPosition? TableMarkerPosition { get; set; }

        /// <summary>The gain the summary's compression is measured on: null/<c>Gt_dB</c> (the default) or <c>Gp_dB</c>.</summary>
        public string?       TableCompressionReference { get; set; }
        /// <summary>Where the summary's compression is measured from: the running maximum (default) or the small-signal gain.</summary>
        public RfCore.Loadpull.CompressionType TableCompressionType { get; set; } = RfCore.Loadpull.CompressionType.Gmax;
        /// <summary>Which recognized loadpull analysis group (e.g. "LP1"/"LPP1") the summary reads when the
        /// source carries more than one. Null/empty = the first loadpull view.</summary>
        public string?       SummaryLoadpullGroup { get; set; }

        /// <summary>Per-slice row axis values for a summary Table, set by the VM's RebuildSummary.
        /// Null/empty for non-summary tables. Not persisted (re-derived on load).</summary>
        public double[]? SummaryFreqs { get; set; }

        /// <summary>Name of the summary row axis — "freq" for a frequency-swept loadpull, or the swept
        /// variable name (e.g. "RFfreq", "Vds") for a parametric-swept loadpull/pursuit. Drives the
        /// summary "Freq" anchor-column header. Not persisted (re-derived on load).</summary>
        public string? SummaryAxisName { get; set; }

        /// <summary>Unit of the summary row axis — "Hz" for a frequency sweep (shown in FreqUnits), or the
        /// swept variable's unit otherwise ("V", or "" when unitless). Not persisted.</summary>
        public string? SummaryAxisUnit { get; set; }

        public PrecisionFormat FormatString               { get; set; } = PrecisionFormat.F;
        public int            MaximumFractionDigits       { get; set; } = 3;
        public double         FontSize                 { get; set; } = 12;

        // ---- Derived properties -----------------------------------------

        public PlotRect   Viewport     => Axes.Viewport;
        public double AspectRatio  => Axes.Viewport.Width / Axes.Viewport.Height;

        // ---- Constructors -----------------------------------------------

        public Plot()
        {
            PlotType = PlotType.Smith;
            _traces.CollectionChanged += OnTracesChanged;
        }

        /// <summary>
        /// A newly created plot. <b>Axis panning starts LOCKED</b> — see
        /// <see cref="Axes.LockedPanning"/> for what the two states cost each other.
        /// </summary>
        /// <remarks>
        /// <b>Owner, 2026-08-21:</b> <i>"have all new plots be placed with Lock Axes Panning turned
        /// on. So we get the same behavior as before despite these new changes."</i> A drag inside
        /// an UNLOCKED plot pans its axes, which means it can no longer move or select the plot —
        /// the two gestures are the same gesture, and only one of them can have it. Moving and
        /// selecting are what a user does constantly while arranging a display; panning is
        /// deliberate and occasional. So the default is the one that keeps the display usable, and
        /// panning is opted into per plot from its own context menu.
        ///
        /// <para>The default lives here rather than on <see cref="Axes"/> because
        /// <c>LockedPanning</c> means nothing outside the Data Display's own
        /// <c>PlotControl</c> — harmonicaRF's panels never read it — and a model-wide default of
        /// "locked" would be asserting something about axes in general that is not true.</para>
        /// </remarks>
        public Plot(PlotType plotType, FreqUnit freqUnits)
        {
            PlotType   = plotType;
            _freqUnits = freqUnits;
            Axes.LockedPanning = true;
            SetAxesViewport();
            Autoscale();
            if (PlotType != PlotType.Table)
                _axesStorage[PlotType] = Axes;
            SyncAxesInUse();
            _traces.CollectionChanged += OnTracesChanged;
        }

        public Plot(Plot src, bool initNewTraces = false, bool initNewMarkers = false)
        {
            Axes             = new Axes(src.Axes);
            PlotType         = src.PlotType;
            _freqUnits       = src.FreqUnits;
            _autoscaleRightY = src.AutoscaleRightY;
            _autoscaleY      = src.AutoscaleY;
            _axesStorage     = src._axesStorage;
            ShowWatermark    = src.ShowWatermark;
            ColumnWidth      = src.ColumnWidth;
            ShowMarkerTable = src.ShowMarkerTable;
            MarkerTableShowInfoBoxes = src.MarkerTableShowInfoBoxes;
            MarkerTablePos = src.MarkerTablePos;
            MarkerTableCard = src.MarkerTableCard;
            MarkerTablePositionLocked = src.MarkerTablePositionLocked;

            if (initNewTraces)
            {
                foreach (var trace in src.Traces)
                {
                    var nt = new Trace(trace);
                    nt.BuildPath(PlotType, FreqUnits);
                    _traces.Add(nt);
                }
            }

            _traces.CollectionChanged += OnTracesChanged;
        }

        /// <summary>
        /// A view of this plot for ONE frame, safe to hand to a draw operation: every field is
        /// shared with the live plot except <see cref="Axes"/>, which is a private copy taken at
        /// the moment of the call.
        /// </summary>
        /// <remarks>
        /// <b>A draw operation must not read live, mutable state, and this is what happens when it
        /// does</b> (owner, 2026-08-21: <i>"still glitchy … I even see some ticks leave the world
        /// space and render outside the rect plot's box … I don't see it much if I pan slowly with
        /// mouse. But if I pan fast with the mouse, it becomes way more obvious."</i>).
        ///
        /// <para><c>PlotControl.Render</c> only RECORDS an <c>ICustomDrawOperation</c>; the
        /// compositor executes it afterwards. Handing it the live <c>Plot</c> meant the drawing
        /// code read <c>Axes.Window</c> at execution time, by which point further pointer events
        /// had already moved it — and it reads the window MANY times per frame: once to build the
        /// world→canvas transform, again inside <c>Ticks()</c>, again for the tick-mark and
        /// gridline endpoints. Any pan landing between two of those reads produced a frame whose
        /// tick VALUES came from one window and whose TRANSFORM came from another. Ticks then land
        /// wherever the mismatch puts them, including outside the axes — the reported symptom
        /// exactly.</para>
        ///
        /// <para>It is speed-dependent for the same reason: the artefact is proportional to how far
        /// the window moves between two reads, so a slow drag hides it and a fast one makes it
        /// obvious. That is also why it survived quantizing the pan to whole pixels — quantization
        /// shrinks the per-event delta at low speed, which is precisely where it was already hard
        /// to see.</para>
        ///
        /// <para><c>MemberwiseClone</c> rather than a hand-written field list on purpose: the
        /// renderers read a long tail of plot state (title, custom axis labels, table layout,
        /// format strings), and a copy constructor that forgets one renders the frame WRONG rather
        /// than failing. The traces are deliberately shared — their geometry is rebuilt only on a
        /// structural change, never during a pan — and so is the trace collection, whose
        /// <c>CollectionChanged</c> subscription still belongs to the live plot, so the snapshot
        /// adds no handler and can trigger no autoscale.</para>
        /// </remarks>
        public Marker ResolveMarker(Trace trace, Marker marker)
        {
            if (marker.DeltaTo is not null) return ResolveDeltaReference(trace, marker);
            if (marker.Function is not (MarkerFunction.Minimum or MarkerFunction.Maximum)) return marker;
            var resolved = new Marker(marker) { Id = marker.Id };
            resolved.Unavailable = PlotType != PlotType.Rect ||
                !trace.TrySetVisibleExtremum(resolved, Axes.WindowFor(trace.Slot), marker.Function == MarkerFunction.Maximum);
            return resolved;
        }

        /// <summary>
        /// A marker reading its Δ from another (<see cref="Marker.DeltaTo"/>): a copy, resolved as any marker is, that
        /// carries the reference this plot has under that name — itself resolved, so a Max reference reads the
        /// maximum. No marker of that name (deleted, renamed away) leaves the reference null and the Δ rows out.
        /// </summary>
        private Marker ResolveDeltaReference(Trace trace, Marker marker)
        {
            var resolved = ResolveMarker(trace, new Marker(marker) { DeltaTo = null });
            resolved.DeltaTo = marker.DeltaTo;
            foreach (var t in Traces)
            foreach (var m in t.Markers)
            {
                if (m.Id == marker.Id || m.Name != marker.DeltaTo) continue;
                // Its own Δ is not followed: a reference that names this marker back would never end.
                resolved.DeltaReference = (t, ResolveMarker(t, m.DeltaTo is null ? m : new Marker(m) { DeltaTo = null }), PlotType);
                return resolved;
            }
            return resolved;
        }

        public Plot RenderSnapshot()
        {
            var snapshot = (Plot)MemberwiseClone();
            snapshot.Axes = new Axes(Axes);

            // THE TRACE LIST IS COPIED TOO, for the reason the Axes are — and the paragraph above
            // saying the collection may be shared was true only while "geometry is rebuilt only on a
            // structural change, never during a pan" was. The Smith Chart broke that premise: a
            // gripper drag CLEARS and refills this collection on every pointer move, so a frame the
            // compositor happened to run mid-refill walked a list with some of its traces missing.
            // A shallow copy is a handful of references per frame and makes each frame coherent; the
            // Trace objects themselves are still shared, which is safe because a rebuild replaces
            // them rather than mutating them. No handler is attached, so the snapshot still cannot
            // trigger an autoscale.
            snapshot._traces = new ObservableCollection<Trace>(_traces);
            return snapshot;
        }

        // ---- Axes limit setters -----------------------------------------

        public void SetAxesWindow(PlotRect window, bool secondary = false)
        {
            if (secondary) Axes.WindowSecondary = window;
            else           Axes.Window          = window;
        }

        public void SetAxesLimits(
            bool useSecondary,
            double xMin, double xMax,
            double yMin, double yMax)
        {
            if (!double.IsFinite(xMin) || !double.IsFinite(xMax) ||
                !double.IsFinite(yMin) || !double.IsFinite(yMax)) return;

            var w = new PlotRect(Math.Min(xMin, xMax), Math.Min(yMin, yMax),
                             Math.Abs(xMax - xMin), Math.Abs(yMax - yMin));
            if (useSecondary) Axes.WindowSecondary = w;
            else              Axes.Window          = w;
            Axes.WindowState          = Axes.Window;
            Axes.WindowSecondaryState = Axes.WindowSecondary;
        }

        public void SetAxesToUnity(string which = "both")
        {
            var unity = new PlotRect(-1, -1, 2, 2);
            if (which is "left"  or "both") Axes.Window          = unity;
            if (which is "right" or "both") Axes.WindowSecondary = unity;
            Axes.WindowState          = Axes.Window;
            Axes.WindowSecondaryState = Axes.WindowSecondary;
        }

        /// <summary>Zoom by a scale factor centred on the current window midpoint.</summary>
        public void SetAxesLimits(double mag)
        {
            if (!double.IsFinite(mag) || mag <= 0) return;

            if (SupportsComplex)
            {
                double cX = Axes.Window.X + Axes.Window.Width  / 2;
                double cY = Axes.Window.Y + Axes.Window.Height / 2;
                SetAxesLimits(false, cX - mag, cX + mag, cY - mag, cY + mag);
                SetAxesLimits(true,  cX - mag, cX + mag, cY - mag, cY + mag);
            }
            else
            {
                double iX  = Axes.Window.Width           * (1 - mag) / 2;
                double iY  = Axes.Window.Height          * (1 - mag) / 2;
                double iX2 = Axes.WindowSecondary.Width  * (1 - mag) / 2;
                double iY2 = Axes.WindowSecondary.Height * (1 - mag) / 2;

                var nw  = InflateRect(Axes.Window,          -iX,  -iY);
                var nw2 = InflateRect(Axes.WindowSecondary, -iX2, -iY2);
                SetAxesLimits(false, nw.Left,  nw.Right,  nw.Top,  nw.Bottom);
                SetAxesLimits(true,  nw2.Left, nw2.Right, nw2.Top, nw2.Bottom);
                foreach (var a in new[] { Axes.Y3, Axes.Y4, Axes.X2 })
                {
                    double d = a.Span * (1 - mag) / 2;
                    a.SetRange(a.Min + d, a.Max - d);
                }
                Axes.SnapshotForPan();
            }
        }

        // ---- Viewport layout --------------------------------------------

        /// <summary>
        /// Canvas pixels reserved between a rectangular plot's title and its axes — room for something its owner places
        /// there, such as the Model Composer's marker info boxes, so it covers no data. The title stays centred in the
        /// margin above the band. Zero (the default) reserves nothing; never persisted.
        /// </summary>
        public double TopBandPx { get; set; }

        /// <summary>
        /// On a rectangular plot with a <see cref="TopBandPx"/> band: the title is drawn as the band's first row, left-aligned
        /// over the axes, instead of centred in a margin of its own above the band — so the band and the title share one
        /// strip and the axes get the rest. The row it takes is <c>AxesRenderer.TitleRowPx</c>. Never persisted.
        /// </summary>
        public bool TitleInTopBand { get; set; }

        /// <summary>
        /// On a rectangular plot, every Y-label column beyond the first on each side is drawn OUTSIDE the plot's own
        /// width rather than taken out of its plot box, so adding a trace never shrinks the graph area. Set by the hosts
        /// that widen the canvas to match — the Data Display's container and the headless <c>.cdd</c> render, both through
        /// <see cref="PlotCanvasGeometry.LeftLabelExtraLogical"/>. A host that does not widen its canvas leaves it off and
        /// keeps the margins taken from the box. Never persisted.
        /// </summary>
        public bool LabelColumnsOutside
        {
            get => _labelColumnsOutside;
            set { if (_labelColumnsOutside == value) return; _labelColumnsOutside = value; SetAxesViewport(); }
        }
        private bool _labelColumnsOutside;

        /// <summary>The canvas added to the left of the plot's width for its extra Y-label columns, as a fraction of that
        /// width. Zero unless <see cref="LabelColumnsOutside"/> on a rectangular plot.</summary>
        public double LeftLabelExtraFraction  { get; private set; }

        /// <summary>The right-hand counterpart of <see cref="LeftLabelExtraFraction"/>, for the secondary axis.</summary>
        public double RightLabelExtraFraction { get; private set; }

        /// <summary>A rectangular plot's side margin for <paramref name="columns"/> Y-label columns, as a fraction of the
        /// canvas width; the narrow edge margin when that side has no axis.</summary>
        private static double RectSideMargin(int columns, bool hasAxis)
            => hasAxis ? Math.Min(Math.Max(0.13, 0.10 + columns * 0.05), 0.40) : 0.05;

        /// <summary>What an outer Y axis adds to its side: its numbers and its label columns; nothing while it is not
        /// shown.</summary>
        private double OuterAxisMargin(YAxisId id, ExtraAxis axis)
            => axis.Show ? Math.Min(0.11 + LabelColumns(id) * 0.05, 0.40) : 0;

        /// <summary>The label the user typed for a Y axis; empty when its traces name it.</summary>
        public string YAxisLabel(YAxisId id) => id switch
        {
            YAxisId.Y2 => Y2Label,
            YAxisId.Y3 => Axes.Y3.CustomLabel,
            YAxisId.Y4 => Axes.Y4.CustomLabel,
            _          => YLabel,
        };

        /// <summary>A typed label replaces the traces' own even when it is empty.</summary>
        public bool YAxisLabelOn(YAxisId id) => id switch
        {
            YAxisId.Y2 => CustomY2LabelOn,
            YAxisId.Y3 => Axes.Y3.LabelOn,
            YAxisId.Y4 => Axes.Y4.LabelOn,
            _          => CustomYLabelOn,
        };

        /// <summary>The rotated label columns drawn beside a Y axis: one for a typed label, else one per trace.</summary>
        public int LabelColumns(YAxisId id) =>
            !string.IsNullOrEmpty(YAxisLabel(id)) ? 1
          : YAxisLabelOn(id) ? 0
          : Traces.Count(t => t.YAxisId == id && !t.IsContourTrace);

        /// <summary>The height X2 takes above the plot box, as a fraction of the canvas; zero unless it is there.</summary>
        public double TopAxisBand => PlotType == PlotType.Rect && Axes.X2.Show && !Axes.X2AtBottom ? 0.10 : 0;

        /// <summary>The height X2 takes under X's numbers and label, above a legend that is below the plot. Nothing
        /// more than X's own when nothing is on X.</summary>
        public double BottomAxisBand => PlotType == PlotType.Rect && Axes.X2.Show && Axes.X2AtBottom && !Axes.XUnused ? 0.11 : 0;

        public void SetAxesViewport()
        {
            LeftLabelExtraFraction = RightLabelExtraFraction = 0;
            switch (PlotType)
            {
                case PlotType.Smith:
                case PlotType.Polar:
                {
                    double w = 0.99, h = w / SmithAspect;
                    Axes.Viewport = new PlotRect(0.5 / w - 0.5, 0.5 / h - 0.5, w, h);
                    break;
                }
                case PlotType.Rect:
                {
                    // ── THE MARGIN IS PER LABEL COLUMN, AND A PLOT-WIDE LABEL IS ONE COLUMN ──
                    //
                    // AxesRenderer draws one rotated label PER LEFT-AXIS TRACE only while the plot
                    // has no Y label of its own; with one set it draws exactly one and the per-trace
                    // loop does not run at all. Counting traces regardless charged 5 % of the width
                    // for every label that was never going to be drawn — railRF's |Z| plot carries
                    // thirteen traces of the one quantity, hit the 0.40 clamp at both ends of the
                    // arithmetic below, and left its curves in just over half the panel (owner,
                    // 2026-09-19).
                    int    nl    = string.IsNullOrEmpty(YLabel)  ? LeftAxisTraces.Count  : 1;
                    int    nr    = string.IsNullOrEmpty(Y2Label) ? RightAxisTraces.Count : 1;
                    double left  = RectSideMargin(nl, true);
                    double right = RectSideMargin(nr, Axes.ShowSecondary);
                    // A title drawn in the top band (TitleInTopBand) needs no margin of its own above it.
                    double top = TitleInTopBand && TopBandPx > 0 ? 0.0 : 0.10;
                    // The top X axis's numbers and label stand between the title and the box.
                    if (TopAxisBand > 0) top = Math.Max(top, string.IsNullOrEmpty(Title) ? 0.02 : 0.10) + TopAxisBand;
                    double outerLeft  = OuterAxisMargin(YAxisId.Y3, Axes.Y3);
                    double outerRight = OuterAxisMargin(YAxisId.Y4, Axes.Y4);
                    double bot = 0.15 + BottomAxisBand;
                    if (LabelColumnsOutside)
                    {
                        // The plot box keeps the size a plot with one left label column and no right axis
                        // has; every column beyond that — the right axis's included — is added OUTSIDE it, so
                        // the canvas is (1 + kL + kR) of the plot's width and these fractions are of that
                        // wider canvas (PlotCanvasGeometry.LeftLabelExtraLogical).
                        double left0  = RectSideMargin(1, true);
                        double right0 = RectSideMargin(0, false);
                        left = Math.Max(left, left0);
                        LeftLabelExtraFraction  = Math.Max(0, left  - left0)  + outerLeft;
                        RightLabelExtraFraction = Math.Max(0, right - right0) + outerRight;
                        left += outerLeft;
                        double s = 1.0 + LeftLabelExtraFraction + RightLabelExtraFraction;
                        Axes.Viewport = new PlotRect(left / s, top, (1.0 - left0 - right0) / s, 1.0 - top - bot);
                        break;
                    }
                    LeftLabelExtraFraction = RightLabelExtraFraction = 0;
                    left  += outerLeft;
                    right += outerRight;
                    if (left + right > 0.70)
                    {
                        double s = 0.70 / (left + right);
                        left *= s; right *= s;
                    }
                    Axes.Viewport = new PlotRect(left, top, 1.0 - left - right, 1.0 - top - bot);
                    break;
                }
                case PlotType.Table:
                {
                    double w = 1.0, h = w / TableAspect;
                    Axes.Viewport = new PlotRect(0.5 / w - 0.5 / TableAspect, 0.5 / h - 0.5, w, h);
                    break;
                }
                case PlotType.Surface3D:
                {
                    // The whole canvas. SurfaceRenderer lays out the scene, the colour bar and the
                    // captions from the canvas size directly, exactly as TableRenderer lays out its
                    // columns — there is no world window for a viewport to be a fraction of.
                    Axes.Viewport = new PlotRect(0, 0, 1, 1);
                    break;
                }
            }
        }

        // ---- Autoscale --------------------------------------------------

        public void Autoscale(bool force = false)
        {
            // FIRST, and before the Table return and the per-axis flags: a pattern trace's POINTS
            // depend on the plot-wide radial scale, so they have to be rebuilt even when no axis is
            // being autoscaled at all (a pinned window is the common case on a pattern plot).
            RefreshPolarPattern();

            // Table has no axes, and neither has the 3D surface — its framing is the camera's, and
            // it is resolved per frame from the canvas rather than stored in a window. Both leave
            // AFTER RefreshPolarPattern above, which is the call the surface actually needs.
            if (PlotType is PlotType.Table or PlotType.Surface3D) return;

            if (SupportsComplex)
            {
                if (_autoscaleMag || force) RunAutoscale("both");
            }
            else
            {
                if (_autoscaleX      || force) RunAutoscale("x");
                if (_autoscaleY      || force) RunAutoscale("y");
                if (_autoscaleRightY || force) RunAutoscale("rightY");
                AutoscaleExtras(force);
            }
        }

        /// <summary>Fits Y3, Y4 and X2 to their own traces, each while its Auto is on. X2 with Auto on frames what its
        /// traces hold; typing its limits, or the wheel over its numbers, is what zooms it.</summary>
        private void AutoscaleExtras(bool force)
        {
            if (PlotType != PlotType.Rect) return;
            foreach (var axis in new[] { Axes.Y3, Axes.Y4, Axes.X2 })
                if (axis.Show && (axis.Autoscale || force)) FitExtra(axis);
            Axes.SnapshotForPan();
        }

        /// <summary>Fits one of Y3, Y4 and X2 to its traces; nothing to fit leaves it as it is.</summary>
        public void FitExtra(ExtraAxis axis)
        {
            bool   isX = ReferenceEquals(axis, Axes.X2);
            var    id  = ReferenceEquals(axis, Axes.Y3) ? YAxisId.Y3 : YAxisId.Y4;
            double lo  = double.PositiveInfinity, hi = double.NegativeInfinity;
            bool   log = isX && Axes.XScale == AxisScale.Log;
            foreach (var t in Traces)
            {
                if (t.ExcludeFromAutoscale || (isX ? !t.OnX2 : t.YAxisId != id)) continue;
                if (log)
                {
                    var (a, b, _) = t.PositiveXExtent();
                    if (double.IsFinite(a) && double.IsFinite(b)) { lo = Math.Min(lo, a); hi = Math.Max(hi, b); }
                    continue;
                }
                var box = t.PathBoundingRect();
                if (t.DrawsBars) box = t.BarBounds(box, FreqUnits);
                if (box.Width <= 0 && box.Height <= 0 && !t.HasFinitePoint()) continue;
                var (a0, b0) = isX ? (box.Left, box.Right) : (box.Top, box.Bottom);
                if (!double.IsFinite(a0) || !double.IsFinite(b0)) continue;
                lo = Math.Min(lo, a0);
                hi = Math.Max(hi, b0);
            }
            if (!(lo <= hi)) return;
            if (log)
            {
                lo = Math.Pow(10.0, Math.Floor(Math.Log10(lo)));
                hi = Math.Pow(10.0, Math.Ceiling(Math.Log10(hi)));
                axis.SetRange(lo, hi > lo ? hi : lo * 10);
                return;
            }
            var r = EnsureMinExtent(new PlotRect(lo, lo, hi - lo, hi - lo));
            r = InflateRect(r, r.Width * 0.10, r.Height * 0.10);
            if (isX)
            {
                double left = X2TracksFreqUnit ? Math.Max(0, r.Left) : r.Left;
                axis.SetRange(left, r.Right);
                return;
            }
            double tick = Axes.CalcInterval(r.Height);
            double bottom = Math.Floor(r.Top / tick + 1e-9) * tick;
            axis.SetRange(bottom, Math.Max(bottom + tick, Math.Ceiling(r.Bottom / tick - 1e-9) * tick));
        }

        public void RestoreAxesFromConfig(
            bool autoscaleX, bool autoscaleY, bool autoscaleRightY, bool autoscaleMag,
            PlotRect window, PlotRect windowSecondary)
        {
            _autoscaleX      = autoscaleX;
            _autoscaleY      = autoscaleY;
            _autoscaleRightY = autoscaleRightY;
            _autoscaleMag    = autoscaleMag;

            RefreshPolarPattern();   // see Autoscale — the points, not just the window

            Axes.Window          = window;
            Axes.WindowSecondary = windowSecondary;

            // Only (re)autoscale an axis whose saved window is missing/degenerate — never clobber a
            // valid saved window. A valid window has positive width AND height. This preserves the
            // user's exact saved view and prevents the empty-points Rect autoscale from scrolling
            // the trace off-screen when data resolves after paste/load.
            bool windowValid          = window.Width > 0 && window.Height > 0;
            bool windowSecondaryValid = windowSecondary.Width > 0 && windowSecondary.Height > 0;

            if (SupportsComplex)
            {
                if (!windowValid && _autoscaleMag) RunAutoscale("both");
            }
            else
            {
                if (!windowValid)          { if (_autoscaleX) RunAutoscale("x"); if (_autoscaleY) RunAutoscale("y"); }
                if (!windowSecondaryValid) { if (_autoscaleRightY) RunAutoscale("rightY"); }
            }
            Axes.SnapshotForPan();
        }

        private void RunAutoscale(string axes) => AutoscaleCore(axes);

        private void AutoscaleCore(string axes)
        {
            const double paddingComplex = 0.02;
            const double paddingRect    = 0.10;
            // Rect contour autoscales tight (zero padding) so the surface fills the plot area.
            bool hasRectContour = PlotType == PlotType.Rect && Traces.Any(t => t.IsContourTrace);
            double padX = SupportsComplex ? paddingComplex : (hasRectContour ? 0.0 : paddingRect);
            double padY = SupportsComplex ? paddingComplex : (hasRectContour ? 0.0 : paddingRect);

            var primary   = default(PlotRect);
            var secondary = default(PlotRect);
            bool primarySet   = false;
            bool secondarySet = false;
            // What X must show of the traces on Y3 and Y4, and what Y must show of those on X2, whose X is their own.
            var  bottomX = (Lo: double.PositiveInfinity, Hi: double.NegativeInfinity);
            var  topXOnY = (Lo: double.PositiveInfinity, Hi: double.NegativeInfinity);
            var  topXOnY2 = topXOnY;
            bool rect    = PlotType == PlotType.Rect;
            static (double Lo, double Hi) Grow((double Lo, double Hi) r, double a, double b)
                => (Math.Min(r.Lo, a), Math.Max(r.Hi, b));

            foreach (var t in Traces)
            {
                // A trace drawn TO the window cannot also decide it — see
                // Trace.ExcludeFromAutoscale.
                if (t.ExcludeFromAutoscale) continue;

                var box = t.PathBoundingRect();
                // Bars stand on zero and are a bin wide (brief-yield-8 R-ya8-1), so the frame includes both.
                if (PlotType == PlotType.Rect && t.DrawsBars) box = t.BarBounds(box, FreqUnits);
                // A zero-size box is still a real extent when the trace has exactly one point (a
                // single-carrier ACLR against its one carrier, a one-row sweep): skipping it left
                // the window on whatever it held before and the point off-screen. EnsureMinExtent
                // below opens the degenerate extent around it.
                if (box.Width <= 0 && box.Height <= 0
                    && !(t.HasFinitePoint() && double.IsFinite(box.X) && double.IsFinite(box.Y))) continue;
                // A vertical spec line is a limit on the X axis — a histogram's — and a limit framed out of the picture
                // is a limit nobody sees (brief-yield-16 R-ya16-12). Only an autoscaled axis reaches here; a range the
                // user fixed stays as set, and the line then marks the edge it lies beyond.
                if (PlotType == PlotType.Rect && SpecLinesOn)
                {
                    double scale = t.CubeXDisplayScale(FreqUnits);
                    foreach (var line in t.SpecLines)
                    {
                        double x = line.X0 * scale;
                        if (!line.Vertical || !double.IsFinite(x)) continue;
                        double left = Math.Min(box.Left, x), right = Math.Max(box.Right, x);
                        box = new PlotRect(left, box.Y, right - left, box.Height);
                    }
                }
                if (rect && t.OnX2)
                {
                    if (t.YAxisId == YAxisId.Y)  topXOnY  = Grow(topXOnY,  box.Top, box.Bottom);
                    if (t.YAxisId == YAxisId.Y2) topXOnY2 = Grow(topXOnY2, box.Top, box.Bottom);
                }
                else if (rect && t.YAxisId is YAxisId.Y3 or YAxisId.Y4)
                    bottomX = Grow(bottomX, box.Left, box.Right);
                else if (t.UseSecondaryAxis)
                {
                    secondary    = secondarySet ? secondary.Union(box) : box;
                    secondarySet = true;
                }
                else
                {
                    primary    = primarySet ? primary.Union(box) : box;
                    primarySet = true;
                }
            }

            var defaultWindow = SupportsComplex
                ? new PlotRect(-1, -1, 2, 2)
                : new PlotRect( 0,  0, 2, 2);

            // For Rect: if no trace produced a bounding box, prefer the existing window over the
            // origin fallback (0..2) so data that arrives later doesn't render off-screen.
            // Only fall back to defaultWindow when the existing window is itself degenerate.
            if (!primarySet)
            {
                bool existingValid = !SupportsComplex && Axes.Window.Width > 0 && Axes.Window.Height > 0;
                primary = existingValid ? Axes.Window : defaultWindow;
            }
            if (!secondarySet)
            {
                bool existingValid = !SupportsComplex && Axes.WindowSecondary.Width > 0 && Axes.WindowSecondary.Height > 0;
                secondary = existingValid ? Axes.WindowSecondary : defaultWindow;
            }
            if (rect)
            {
                if (topXOnY.Hi >= topXOnY.Lo)
                {
                    var r = primarySet ? Grow(topXOnY, primary.Top, primary.Bottom) : topXOnY;
                    primary = new PlotRect(primary.X, r.Lo, primary.Width, r.Hi - r.Lo);
                }
                if (topXOnY2.Hi >= topXOnY2.Lo)
                {
                    var r = secondarySet ? Grow(topXOnY2, secondary.Top, secondary.Bottom) : topXOnY2;
                    secondary = new PlotRect(secondary.X, r.Lo, secondary.Width, r.Hi - r.Lo);
                }
                // The numbered X axis is one axis whatever Y its traces are on: with none on Y it frames the others.
                if (!primarySet && secondarySet) bottomX = Grow(bottomX, secondary.Left, secondary.Right);
                if (bottomX.Hi >= bottomX.Lo)
                {
                    var r = primarySet ? Grow(bottomX, primary.Left, primary.Right) : bottomX;
                    primary = new PlotRect(r.Lo, primary.Y, r.Hi - r.Lo, primary.Height);
                }
            }

            if (!SupportsComplex)
            {
                // Frequency (network) X axis is always ≥ 0, so the legacy clamp pins the window to 0.
                // Cube-bound traces plot against a swept variable (Vgs, Vds, Pin, …) that can be
                // negative, so the clamp must NOT apply there or a negative-X sweep is scrolled
                // entirely off-screen (correct X-label, no visible trace).
                bool xIsFrequency = XLeadTrace is not { IsCubeBound: true };

                primary   = EnsureMinExtent(primary);
                secondary = EnsureMinExtent(secondary);
                // A window kept because nothing on it had data is framed already; padding it again grew it at every autoscale.
                bool keptX = !primarySet && !(bottomX.Hi >= bottomX.Lo) && Traces.Count > 0;
                bool keptY = !primarySet && !(topXOnY.Hi >= topXOnY.Lo) && Traces.Count > 0;
                primary   = InflateRect(primary,   keptX ? 0 : primary.Width * padX, keptY ? 0 : primary.Height * padY);
                secondary = InflateRect(secondary, secondary.Width * padX, secondary.Height * padY);

                if (xIsFrequency && primary.X < 0)
                    primary = new PlotRect(0, primary.Y, primary.Right, primary.Height);
                if (LeftAxisTraces.Count > 0 || bottomX.Hi >= bottomX.Lo)
                    secondary = new PlotRect(primary.X, secondary.Y, primary.Width, secondary.Height);
                else if (xIsFrequency && secondary.X < 0)
                    secondary = new PlotRect(0, secondary.Y, secondary.Right, secondary.Height);

                // A log X axis frames ENCLOSING DECADES, not the 1/2/5 lattice above — the padding
                // and the zero clamp it replaces are both meaningless in the ratio, and a decade
                // boundary is where a log axis's own major gridlines are. The extent comes from
                // PositiveXExtent rather than the bounding box because a legal 0 Hz point puts the
                // box's left edge at exactly zero.
                if (Axes.XScale == AxisScale.Log && TryEnclosingDecades(out double dLo, out double dHi))
                {
                    primary   = new PlotRect(dLo, primary.Y,   dHi - dLo, primary.Height);
                    secondary = new PlotRect(dLo, secondary.Y, dHi - dLo, secondary.Height);
                }
                // A log LEFT-Y axis frames the enclosing decades of the left-axis traces' positive Y.
                if (Axes.YScale == AxisScale.Log && TryEnclosingDecadesY(out double yLo, out double yHi))
                    primary = new PlotRect(primary.X, yLo, primary.Width, yHi - yLo);
            }
            else
            {
                if (UnityMinimumApplies)
                {
                    // A COMPRESSED Smith chart's floor is its own rim (SmithChartLook.OuterGamma).
                    double rim   = PlotType == PlotType.Smith ? SmithLook.OuterGamma : 1.0;
                    var    unity = new PlotRect(-rim, -rim, 2 * rim, 2 * rim);
                    // How far out the data reaches, not how wide it is: a few points close together outside the circle are narrow, and were cut off.
                    if (SquareCentredOnOrigin(primary).Width / unity.Width > 1.05)
                    {
                        primary   = primary.Union(unity);
                        secondary = secondary.Union(unity);
                    }
                    else
                    {
                        primary   = unity;
                        secondary = unity;
                    }
                }
                else
                {
                    // Without the unity floor there is nothing else holding the window open, so a
                    // locus gets the same degeneracy guard and the same breathing room a Rect trace
                    // has always had. paddingComplex existed and was never applied to anything —
                    // the floor made it unnecessary, and it is exactly what is wanted here.
                    primary   = InflateRect(EnsureMinExtent(primary),   primary.Width   * padX, primary.Height   * padY);
                    secondary = InflateRect(EnsureMinExtent(secondary), secondary.Width * padX, secondary.Height * padY);
                }

                primary   = SquareCentredOnOrigin(primary);
                secondary = SquareCentredOnOrigin(secondary);

                // A pattern plot's disc IS the scale: the outer ring is the reference and the centre
                // is the floor, both by construction at radius 1 and 0. Framing it on the data would
                // put the peak a little inside the rim on a normalised plot and the rings would stop
                // meaning what they are labelled.
                if (IsPolarPattern)
                {
                    primary   = new PlotRect(-1, -1, 2, 2);
                    secondary = primary;
                }
            }

            double xTick  = Axes.CalcInterval(primary.Width);
            double yTick  = Axes.CalcInterval(primary.Height);
            double y2Tick = Axes.CalcInterval(secondary.Height);
            // A log left axis keeps the enclosing decades framed above; rounding them to a linear step would not.
            if (Axes.YScale == AxisScale.Log && PlotType.IsRect()) yTick = 0;

            switch (axes.ToLowerInvariant())
            {
                case "x":
                    Axes.Window          = new PlotRect(primary.X,   Axes.Window.Y,          primary.Width,   Axes.Window.Height);
                    Axes.WindowSecondary = new PlotRect(secondary.X, Axes.WindowSecondary.Y, secondary.Width, Axes.WindowSecondary.Height);
                    break;
                case "y":
                    Axes.Window = new PlotRect(Axes.Window.X, RoundTo(primary.Y, yTick),   Axes.Window.Width, RoundTo(primary.Height, yTick));
                    break;
                case "righty":
                    Axes.WindowSecondary = new PlotRect(Axes.WindowSecondary.X, RoundTo(secondary.Y, y2Tick), Axes.WindowSecondary.Width, RoundTo(secondary.Height, y2Tick));
                    break;
                case "left":
                    Axes.Window = new PlotRect(primary.X, RoundTo(Axes.Window.Y, yTick), primary.Width, RoundTo(Axes.Window.Height, yTick));
                    break;
                case "right":
                    Axes.WindowSecondary = new PlotRect(secondary.X, RoundTo(secondary.Y, y2Tick), secondary.Width, RoundTo(secondary.Height, y2Tick));
                    break;
                default: // "both"
                    Axes.Window          = primary;
                    Axes.WindowSecondary = secondary;
                    break;
            }

            Axes.WindowState          = Axes.Window;
            Axes.WindowSecondaryState = Axes.WindowSecondary;
        }

        /// <summary>
        /// The smallest decade boundary at or below every trace's smallest positive X, and the
        /// largest at or above their largest — the window a log autoscale frames. False when no
        /// trace has a positive X at all, in which case the caller leaves the window alone and
        /// <see cref="Axes.RepairLogWindow"/> is the backstop.
        /// </summary>
        private bool TryEnclosingDecadesY(out double lo, out double hi)
        {
            double l = double.PositiveInfinity, h = double.NegativeInfinity;
            void Take(double y) { if (y > 0 && double.IsFinite(y)) { if (y < l) l = y; if (y > h) h = y; } }
            foreach (var t in LeftAxisTraces)
            {
                if (t.IsFamily) { foreach (var c in t.FamilyCurves) foreach (var pt in c.Points) Take(pt.Y); }
                else foreach (var pt in t.Points) Take(pt.Y);
            }
            lo = l; hi = h;
            if (!double.IsFinite(lo) || !double.IsFinite(hi)) return false;
            lo = Math.Pow(10.0, Math.Floor(Math.Log10(lo)));
            hi = Math.Pow(10.0, Math.Ceiling(Math.Log10(hi)));
            if (!(hi > lo)) hi = lo * 10.0;
            return true;
        }

        private bool TryEnclosingDecades(out double lo, out double hi)
        {
            lo = double.PositiveInfinity; hi = double.NegativeInfinity;
            foreach (var t in Traces)
            {
                if (t.OnX2) continue;      // it is on an axis of its own (FitExtra)
                var (a, b, _) = t.PositiveXExtent();
                if (double.IsFinite(a) && a < lo) lo = a;
                if (double.IsFinite(b) && b > hi) hi = b;
            }
            if (!double.IsFinite(lo) || !double.IsFinite(hi) || !(lo > 0)) return false;

            lo = Math.Pow(10.0, Math.Floor(Math.Log10(lo)));
            hi = Math.Pow(10.0, Math.Ceiling(Math.Log10(hi)));
            if (!(hi > lo)) hi = lo * 10.0;
            return true;
        }

        /// <summary>
        /// Switches the X axis between linear and logarithmic and RE-FRAMES it, which is the half a
        /// bare property assignment cannot do: the window that was correct in one mode is very often
        /// not a window the other can draw (an autoscaled frequency axis begins at −1e-6, which is
        /// the log map's undefined point), and the two modes want different framings anyway —
        /// enclosing decades versus the 1/2/5 lattice.
        ///
        /// <para>With Autoscale X on it simply re-autoscales. With Autoscale X off the user has
        /// pinned a window and it is kept, repaired only as far as the new mode requires — which for
        /// linear is nothing at all, and for log is <see cref="Axes.RepairLogWindow"/>.</para>
        ///
        /// <para>Rect only: a Smith or Polar X carries Re(Γ), which is signed.</para>
        /// </summary>
        public void SetXScale(AxisScale scale)
        {
            if (!PlotType.IsRect() || Axes.XScale == scale) return;
            Axes.XScale = scale;                  // repairs both windows through their own setters
            if (_autoscaleX) RunAutoscale("x");
            if (Axes.X2.Show && Axes.X2.Autoscale) FitExtra(Axes.X2);
            Axes.SnapshotForPan();
        }

        /// <summary>
        /// Linear or base-10 Log for the LEFT Y axis — <see cref="SetXScale"/> for Y (discussion #52): with Autoscale Y on
        /// it re-autoscales to enclosing decades; with it off the pinned window is kept, repaired only as far as log
        /// needs. The right axis stays linear. Rect only.
        /// </summary>
        public void SetYScale(AxisScale scale)
        {
            if (!PlotType.IsRect() || Axes.YScale == scale) return;
            Axes.YScale = scale;                  // repairs the window through its own setter
            if (_autoscaleY) RunAutoscale("y");
            Axes.WindowState = Axes.Window;
        }

        /// <summary>The Y counterpart of <see cref="LogXHiddenPointNote"/>: the left-axis points at Y ≤ 0 a log left axis
        /// cannot place, said rather than dropped. Null when there are none or the axis is linear.</summary>
        public string? LogYHiddenPointNote
        {
            get
            {
                if (!PlotType.IsRect() || Axes.YScale != AxisScale.Log) return null;
                int hidden = 0;
                foreach (var t in LeftAxisTraces)
                    foreach (var pt in t.IsFamily ? t.FamilyCurves.SelectMany(c => c.Points) : t.Points)
                        if (float.IsFinite(pt.Y) && pt.Y <= 0) hidden++;
                if (hidden == 0) return null;
                return hidden == 1
                    ? "— 1 point at Y ≤ 0 hidden by the log axis"
                    : $"— {hidden} points at Y ≤ 0 hidden by the log axis";
            }
        }

        /// <summary>
        /// The sentence drawn beside the X-axis label when a logarithmic X axis cannot place some of
        /// the data: null when there is nothing to say.
        ///
        /// <para><b>Never silent.</b> A DC point is in the `.sNp` by construction and a log axis has
        /// no answer for it, so the choice is between dropping it visibly and dropping it invisibly.
        /// A point that vanishes without a sentence is the defect this whole axis mode exists to
        /// stop, in a different costume.</para>
        /// </summary>
        public string? LogXHiddenPointNote => HiddenPointNote(onX2: false);

        /// <summary>The same for the traces on X2, said beside that axis's label.</summary>
        public string? LogX2HiddenPointNote => HiddenPointNote(onX2: true);

        private string? HiddenPointNote(bool onX2)
        {
            if (!PlotType.IsRect() || Axes.XScale != AxisScale.Log) return null;
            int hidden = 0;
            foreach (var t in Traces)
                if (t.OnX2 == onX2) hidden += t.PositiveXExtent().Hidden;
            if (hidden == 0) return null;
            return hidden == 1
                ? "— 1 point at X ≤ 0 hidden by the log axis"
                : $"— {hidden} points at X ≤ 0 hidden by the log axis";
        }

        private static double RoundTo(double value, double interval) =>
            interval == 0 ? value : Math.Round(value / interval) * interval;

        private static PlotRect InflateRect(PlotRect r, double dx, double dy) =>
            new PlotRect(r.X - dx, r.Y - dy, r.Width + dx * 2, r.Height + dy * 2);

        /// <summary>
        /// Give a degenerate box enough extent to be mapped to pixels at all.
        ///
        /// <para><b>Both halves of this used to be ABSOLUTE, and that is what made an effective
        /// capacitance unplottable.</b> A 100 nF part's C_eff runs from about 1.00e-7 to 1.02e-7
        /// farads — a real 2 % variation — and a height of 2e-9 is below the old <c>1e-6</c>
        /// threshold, so it was classified as having no extent at all. The window was then replaced
        /// with a FIXED half-unit centred on the data: an axis from −0.25 to +0.25 farads with the
        /// trace as a flat line through the middle. That is exactly the reported symptom, and no
        /// amount of tick formatting could have rescued it.</para>
        ///
        /// <para><b>The degeneracy test is now relative</b>, so real variation at any scale is kept
        /// and padded normally. <b>The fallback extent stays the absolute half-unit</b> wherever
        /// that is a sensible window — which is every quantity the display drew before the passive
        /// readouts existed, so a genuinely flat decibel or magnitude trace frames exactly as it
        /// always did. Only outside the range plain notation can write at all (the same bound
        /// <see cref="EngineeringFormat.ShouldPrefix"/> uses) does it scale to the data, because
        /// ±0.25 F around a picofarad is not a window, it is a blank plot.</para>
        /// </summary>
        private static PlotRect EnsureMinExtent(PlotRect r)
        {
            var (w, x) = Extent(r.Width,  r.X, r.Right);
            var (h, y) = Extent(r.Height, r.Y, r.Bottom);
            return new PlotRect(x, y, w, h);

            static (double Size, double Origin) Extent(double size, double lo, double hi)
            {
                double scale = EngineeringFormat.AxisMagnitude(lo, hi);

                // Relative: 2 % of a hundred nanofarads is variation, not degeneracy.
                double epsilon = scale > 0 ? scale * 1e-9 : 1e-12;
                if (size > epsilon) return (size, lo);

                double fallback = EngineeringFormat.ShouldPrefix(scale) ? scale * 0.5 : 0.5;
                return (fallback, lo - fallback / 2.0);
            }
        }

        /// <summary>
        /// The smallest square, centred at the origin, that contains <paramref name="r"/>. Single
        /// source of truth for "square window" on a complex (Smith/Polar) plot type — used by
        /// <see cref="Autoscale"/> and, since brief-dd-plot-type-integrity.md §3, by the manual
        /// axis-limits dialog (<c>AxesLimitsViewModel</c>) — so a manual edit followed by an
        /// autoscale can never jump between two different notions of "square".
        /// </summary>
        internal static PlotRect SquareCentredOnOrigin(PlotRect r)
        {
            double xMin = new[] { r.Left, r.Right, -r.Left, -r.Right }.Min();
            double yMin = new[] { r.Top,  r.Bottom, -r.Top, -r.Bottom }.Min();
            double w    = 2 * Math.Abs(xMin);
            double h    = 2 * Math.Abs(yMin);
            double s    = Math.Max(w, h);
            if (w > h) yMin -= (w - h) / 2;
            else       xMin -= (h - w) / 2;
            return new PlotRect(xMin, yMin, s, s);
        }

        // ---- Plot-type switching ----------------------------------------

        /// <summary>
        /// Puts the plot type and display unit back as a saved configuration states them, with none of
        /// <see cref="SetPlotType"/>'s or <see cref="FreqUnits"/>' side effects: no trace is remapped,
        /// rebuilt or removed and no window is rescaled.
        /// </summary>
        /// <remarks>
        /// For an undo, which restores the traces and the axes from the same configuration straight
        /// afterwards. A remap there would rewrite traces that are about to be replaced, and a rescale
        /// would move a window that is about to be restored. Each plot type keeps its own axes, as
        /// <see cref="SetPlotType"/> keeps them.
        /// </remarks>
        public void RestoreTypeAndUnit(PlotType type, FreqUnit unit)
        {
            if (type != PlotType)
            {
                bool lockedPanning = Axes.LockedPanning;
                PlotType = type;
                if (_axesStorage.TryGetValue(type, out var saved))
                    Axes = saved;
                else
                {
                    Axes = new Axes();
                    if (type != PlotType.Table) _axesStorage[type] = Axes;
                }
                Axes.LockedPanning = lockedPanning;
            }
            _freqUnits = unit;
            SyncAxesInUse();
            SetAxesViewport();
        }

        public void SetPlotType(PlotType newType)
        {
            if (newType == PlotType) return;

            PlotType oldType = PlotType;
            PlotType = newType;

            // Leaving Table: narrow deletion to what genuinely cannot exist on another plot type
            // (brief-dd-plot-type-integrity.md §1). Everything else survives and is remapped below —
            // this used to clear _plot.Traces wholesale (at the VM layer), taking ordinary traces
            // with it.
            if (oldType == PlotType.Table && newType != PlotType.Table)
            {
                for (int i = _traces.Count - 1; i >= 0; i--)
                {
                    var t = _traces[i];
                    if (t.IsSummaryColumn || (t.IsCubeBound && t.CubeIsScalar))
                        _traces.RemoveAt(i);
                }
            }

            // Network/derived-trace plot-type mutation — unchanged from before this brief except that
            // a network trace's YAxis Phase/Real/Imaginary is now remapped to Complex on entering
            // Smith/Polar instead of being deleted (§1 anchor 3), and MaxGain is no longer deleted
            // either (it joins K/|Δ|/Passivity, which already survived — none of the four have a
            // Γ-plane locus, so they go dormant rather than vanish; the reverse switch restores them).
            // Table on EITHER side is a pure no-op here ("Anything ↔ Table: no transform change at
            // all" — a Table renders complex and scalar cells alike); cube-bound traces are instead
            // handled uniformly below by Trace.RemapForPlotType, regardless of this switch.
            if (oldType != PlotType.Table && newType != PlotType.Table)
            {
                switch (newType)
                {
                    case PlotType.Smith:
                    case PlotType.Polar:
                        if (!oldType.IsComplex())
                        {
                            foreach (var t in _traces)
                            {
                                if (t.IsCubeBound) continue;
                                if (!t.IsDerived) t.YAxis = DependentVarFormat.Complex;
                                if (t.Derived == DerivedParameters.MuPrime) t.Derived = DerivedParameters.SourceStabilityCircle;
                                if (t.Derived == DerivedParameters.Mu) t.Derived = DerivedParameters.LoadStabilityCircle;
                                t.UseSecondaryAxis = false;
                            }
                        }
                        break;

                    case PlotType.Rect:
                        if (oldType.IsComplex())
                        {
                            var originals = _traces.ToList();
                            int added = 0;
                            for (int idx = 0; idx < originals.Count; idx++)
                            {
                                var t = originals[idx];
                                if (t.IsCubeBound) continue;
                                if (t.YAxis == DependentVarFormat.Complex && !t.IsDerived)
                                {
                                    var phaseTrace = new Trace(t, incrementColorBy: originals.Count, false)
                                    {
                                        YAxis            = DependentVarFormat.Phase,
                                        UseSecondaryAxis = true
                                    };
                                    t.YAxis = DependentVarFormat.Db;
                                    _traces.Insert(idx + 1 + added, phaseTrace);
                                    added++;
                                }
                                else if (t.YAxis == DependentVarFormat.Phase) t.UseSecondaryAxis = true;
                                else if (t.Derived == DerivedParameters.LoadStabilityCircle) t.Derived = DerivedParameters.Mu;
                                else if (t.Derived == DerivedParameters.SourceStabilityCircle) t.Derived = DerivedParameters.MuPrime;
                            }
                        }
                        break;
                }
            }

            if (newType is PlotType.Smith or PlotType.Polar)
                foreach (var t in _traces)
                    foreach (var mk in t.Markers)
                    { mk.IsMulti = false; mk.IsDelta = false; }

            // Cube-bound remap — single source of truth for what a plot-type change does to a cube
            // trace's Transform/Expression. No-op for network/derived/contour traces and whenever
            // Table is on either side (handled above).
            foreach (var t in _traces)
                t.RemapForPlotType(oldType, newType);

            foreach (var t in _traces) t.BuildPath(PlotType, FreqUnits);

            // Each plot type keeps its own axes, so switching type swaps the whole Axes object —
            // and a type visited for the first time gets a brand-new one. Panning locked/unlocked
            // is a property of the PLOT the user is working with, not of the type they happen to be
            // viewing it as, so it is carried across rather than silently reverting to the Axes
            // default (which would leave a locked plot suddenly undraggable after a type change).
            bool lockedPanning = Axes.LockedPanning;
            if (_axesStorage.TryGetValue(newType, out var saved))
                Axes = saved;
            else
            {
                Axes = new Axes();
                _axesStorage[newType] = Axes;
            }
            Axes.LockedPanning = lockedPanning;

            SyncAxesInUse();
            SetAxesViewport();
            Autoscale(force: true);
        }

        // ---- Nearest-trace search (delegate to Trace) -------------------

        public (Trace? Trace, int FreqIndex, double Distance, System.Numerics.Vector2 NearestPoint)?
            FindNearestTraceData(System.Numerics.Vector2 queryPoint)
        {
            double best = double.PositiveInfinity;
            (Trace?, int, double, System.Numerics.Vector2)? result = null;

            foreach (var t in Traces)
            {
                var r = t.FindNearestTraceData(queryPoint, Axes.XScale == AxisScale.Log && PlotType.IsRect());
                if (r.HasValue && r.Value.Distance < best)
                {
                    best   = r.Value.Distance;
                    result = (t, r.Value.FreqIndex, r.Value.Distance, r.Value.NearestPoint);
                }
            }
            return result;
        }

        // ---- Copy data as tab-delimited text ----------------------------

        public string CopyDataString(double[]? freq = null, string fmt = "G12")
        {
            var allFreq = freq
                ?? Traces.SelectMany(t => t.Data.Frequencies)
                         .Distinct().OrderBy(f => f).ToArray();

            var sb = new StringBuilder();
            sb.Append($"freq ({FreqUnits})");
            foreach (var t in Traces) sb.Append($"\t{t.Description}");
            sb.AppendLine();

            foreach (var f in allFreq)
            {
                sb.Append((f * FreqUnits.Scale()).ToString(fmt));
                foreach (var t in Traces)
                    sb.Append('\t' + t.DataPoint(f).ToString());
                sb.AppendLine();
            }
            return sb.ToString();
        }

        // ---- Equality ---------------------------------------------------

        public override bool Equals(object? obj) => obj is Plot p && p.Id == Id;
        public override int  GetHashCode()        => Id.GetHashCode();
    }
}

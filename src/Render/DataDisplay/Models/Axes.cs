// ================================================================
//  Axes.cs  —  Axis state and tick calculation  (pure model, no drawing)
//
//  Ported from splotRF/src/Models/Axes.cs — namespace renamed to
//  CircuitRF.Ui.DataDisplay.
// ================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay
{
    // ============================================================
    //  AxesColor  —  per-axis color overrides
    // ============================================================

    public class AxesColor
    {
        public SKColor YAxisColor  { get; set; } = TraceProperties.ColorLUT[0];   // Black
        public SKColor Y2AxisColor { get; set; } = TraceProperties.ColorLUT[0];   // Black

        public void SetColor(int index, SKColor color)
        {
            if      (index == 0) YAxisColor  = color;
            else if (index == 1) Y2AxisColor = color;
        }
    }

    // ============================================================
    //  AxisScale  —  how an axis maps world to canvas
    // ============================================================

    /// <summary>
    /// The X axis's mapping. <see cref="Linear"/> is the affine map the display has always had;
    /// <see cref="Log"/> is base-10 logarithmic, for the decade-spanning sweeps circuitRF's own EM
    /// kernel writes by default (a <c>.cem</c> whose <c>Frequency.Kind</c> is <c>Log</c>).
    ///
    /// <para><b>It is an AXIS property, never a trace one.</b> Two traces on one axis cannot
    /// disagree about its scale.</para>
    ///
    /// <para><b>X only, and Rect only.</b> The Y axis is already logarithmic where it matters
    /// (<c>YAxis: Db</c>), and a Smith or Polar X carries Re(Γ), which is signed —
    /// <c>PlotRenderer.BuildTransforms</c> engages the log map on Rect alone, so no other plot kind
    /// can reach it even if an <see cref="Axes"/> were handed the mode directly.</para>
    /// </summary>
    public enum AxisScale { Linear, Log }

    // ============================================================
    //  TickSet  —  pre-calculated tick positions in world coords
    // ============================================================

    public struct TickSet
    {
        public List<double>                             MajorX;
        public List<(double Primary, double Secondary)> MajorY;
        public List<double>                             MinorX;
        public List<double>                             MinorY;
        public List<double>                             MinorY2;
    }

    // ============================================================
    //  Axes
    // ============================================================

    public class Axes
    {
        // ---- Minor tick spacing -----------------------------------------

        private double _xTick = 6;
        public double XTick
        {
            get => _xTick;
            set => _xTick = value == 0 ? _xTick : value;
        }

        private double _yTick = 6;
        public double YTick
        {
            get => _yTick;
            set => _yTick = value == 0 ? _yTick : value;
        }

        private double _y2Tick = 10;
        public double Y2Tick
        {
            get => _y2Tick;
            set => _y2Tick = value == 0 ? _y2Tick : value;
        }

        // ---- Major-tick multipliers -------------------------------------

        /// <summary>
        /// The spacing of the X axis's MAJOR grid lines (and so its numbered ticks), in the axis's own units — set in
        /// Axes Limits. Zero, the default, is automatic: the interval <see cref="CalcInterval"/> picks for the window.
        /// Linear axes only; a step that would draw more than <see cref="MaxUserSteps"/> lines over the window is
        /// ignored rather than drawn. Persisted in the <c>.cdd</c>.
        /// </summary>
        public double XStep  { get => _xStep;  set { _xStep  = ValidStep(value); SetTicks(); } }
        /// <summary>The left Y axis's <see cref="XStep"/>.</summary>
        public double YStep  { get => _yStep;  set { _yStep  = ValidStep(value); SetTicks(); } }
        /// <summary>The right (secondary) Y axis's <see cref="XStep"/>; typed, it gives the
        /// axis numbers of its own instead of the left axis's grid lines (<see cref="Y2OwnTicks"/>).</summary>
        public double Y2Step { get => _y2Step; set { _y2Step = ValidStep(value); SetTicks(); } }
        private double _xStep, _yStep, _y2Step;

        /// <summary>The most major lines a typed step may draw over one window; past it the automatic interval is used,
        /// so a step left over from a wider window cannot fill the plot with lines.</summary>
        public const int MaxUserSteps = 200;

        private static double ValidStep(double v) => double.IsFinite(v) && v > 0 ? v : 0;

        /// <summary>One major vertical grid line per MajorX minor ticks.</summary>
        public double MajorX { get; set; } = 2;

        /// <summary><see cref="MajorX"/> before X's own count of minor ticks: what a log axis numbered linearly uses, since
        /// that count is not a log axis's, nor Y's.</summary>
        private double _autoMajorX = 2;

        /// <summary>One major horizontal grid line per MajorY minor ticks.</summary>
        public double MajorY { get; set; } = 2;

        // ---- Panning ----------------------------------------------------

        public bool LockedPanning { get; set; } = false;

        // ---- Equal scale ------------------------------------------------

        /// <summary>
        /// A rectangular plot draws one world unit as the same number of pixels along X and Y (brief NZ-8): the plot box is
        /// narrowed, centred, in whichever direction has the more pixels per unit, so a circle of error is a circle on a
        /// constellation. The window is untouched — the ticks are the ones the window gives. Off by default; ignored on a
        /// log axis, where X and Y are not in the same units.
        /// </summary>
        public bool EqualAspect { get; set; }

        // ---- Appearance scalars (read by renderers) ----------------------

        public double Ticksize                { get; set; } = 0.015;
        public double MinorTransparencyScale  { get; set; } = 0.5;
        public double TickThicknessFactor     { get; set; } = 0.5;
        public double GridThicknessFactor     { get; set; } = 0.5;
        public bool   Box                     { get; set; } = false;

        // ---- Label formatting (read by renderers) -----------------------

        public double FontSizeTicks   { get; set; } = 6;
        public double FontSizeLabel   { get; set; } = 8;
        public int    NumDigitsLeftY  { get; set; } = 3;
        public int    NumDigitsRightY { get; set; } = 3;
        public int    NumDigitsXAxis  { get; set; } = 5;

        // ---- Derived tick lengths in world coordinates ------------------

        public double TickLengthX => Ticksize * Window.Width;
        public double TickLengthY => Ticksize * Window.Height;

        // ---- Drag-start snapshots for panning ---------------------------

        public PlotRect WindowState          { get; set; } = default;
        public PlotRect WindowSecondaryState { get; set; } = default;

        // ---- X axis scale ------------------------------------------------

        private AxisScale _xScale = AxisScale.Linear;

        /// <summary>
        /// Linear (the default, and every axis this display has ever drawn) or base-10 Log.
        /// Assigning it re-runs the window through its own setter, because the two modes disagree
        /// about what a legal window is — see <see cref="Window"/>.
        /// </summary>
        public AxisScale XScale
        {
            get => _xScale;
            set
            {
                if (_xScale == value) return;
                _xScale = value;
                Window          = _window;            // re-runs the mode-dependent repair below
                WindowSecondary = _windowSecondary;
                X2.Log = value == AxisScale.Log;
                X2.SetRange(X2.Min, X2.Max);
            }
        }

        // ---- Left-Y axis scale --------------------------------------------

        private AxisScale _yScale = AxisScale.Linear;

        /// <summary>
        /// Linear (the default) or base-10 Log for the PRIMARY (left) Y axis — a probability that spans
        /// decades (a CCDF) is unreadable on a linear one. The secondary Y axis stays linear, and a log
        /// left axis does not drive it through a shared grid. Set from the Axes Limits flyout and the
        /// plot inspector (Plot.SetYScale), and saved in the `.cdd` when it is Log.
        /// </summary>
        public AxisScale YScale
        {
            get => _yScale;
            set
            {
                if (_yScale == value) return;
                _yScale = value;
                Window = _window;                    // re-runs the mode-dependent repair below
            }
        }

        /// <summary>The Y analogue of <see cref="RepairLogWindow"/>: a positive bottom edge four decades
        /// below the top when the window carries none.</summary>
        internal static PlotRect RepairLogWindowY(PlotRect w)
        {
            if (w.Y > 0 && w.Height > 0) return w;
            double top = w.Y + w.Height;
            if (!(top > 0) || !double.IsFinite(top)) return new PlotRect(w.X, 1, w.Width, 9);
            double bottom = top * 1e-4;
            return new PlotRect(w.X, bottom, w.Width, top - bottom);
        }

        // ---- Primary window (world coordinates) -------------------------

        private PlotRect _window = new PlotRect(-50, -50, 150, 150);

        /// <summary>
        /// Primary axis world-coordinate window (freq × left-Y).
        /// Recalculates tick intervals on every assignment.
        ///
        /// <para><b>The two modes repair a left edge differently, and the linear arithmetic is
        /// untouched.</b> On a LINEAR axis a left edge of exactly 0 is nudged to −1e-6 so that the
        /// zero grid line renders correctly — a cosmetic nudge, and the behaviour every existing
        /// document depends on. On a LOG axis that nudge produces the one point the map has no
        /// answer for, and it arrives by DEFAULT: an autoscaled frequency window literally begins
        /// at −1e-6. So the log path never reaches it; see <see cref="RepairLogWindow"/>.</para>
        /// </summary>
        public PlotRect Window
        {
            get => _window;
            set
            {
                if (_xScale == AxisScale.Log)
                    value = RepairLogWindow(value);
                else if (value.X == 0)
                    value = new PlotRect(-1e-6, value.Y, value.Width + 1e-6, value.Height);
                if (_yScale == AxisScale.Log)
                    value = RepairLogWindowY(value);
                _window = value;
                SetTicks();
            }
        }

        // ---- Secondary (right Y) window ---------------------------------

        private PlotRect _windowSecondary = new PlotRect(0, 0, 150, 150);

        public PlotRect WindowSecondary
        {
            get => _windowSecondary;
            set
            {
                if (_xScale == AxisScale.Log)
                    value = RepairLogWindow(value);
                else if (value.X == 0)
                    value = new PlotRect(-1e-6, value.Y, value.Width + 1e-6, value.Height);
                _windowSecondary = value;
                SetTicks();
            }
        }

        /// <summary>
        /// A window whose X extent a base-10 log map can actually draw.
        ///
        /// <para>This is a BACKSTOP, not the normal path: a log autoscale frames enclosing decades,
        /// a log pan and a log zoom are multiplicative and cannot walk a positive edge down to zero,
        /// and the Axes Limits flyout refuses a non-positive minimum rather than coercing one. What
        /// reaches it is a window authored while the axis was LINEAR — the moment the user flips the
        /// mode — plus any caller that assigns a window directly.</para>
        ///
        /// <para>The RIGHT edge is kept and the left is placed four decades below it, because the
        /// right edge is the half a linear frequency window always has right; when the right edge is
        /// not positive either the window carries no positive extent at all and a single decade
        /// 1…10 is substituted, which is drawable and visibly wrong rather than silently blank.</para>
        /// </summary>
        internal static PlotRect RepairLogWindow(PlotRect w)
        {
            if (w.X > 0 && w.Width > 0) return w;
            double right = w.X + w.Width;
            if (!(right > 0) || !double.IsFinite(right)) return new PlotRect(1, w.Y, 9, w.Height);
            double left = right * 1e-4;
            return new PlotRect(left, w.Y, right - left, w.Height);
        }

        /// <summary>
        /// The world X that sits <paramref name="factor"/> tick-lengths from <paramref name="x"/>
        /// along the axis — the Y-axis tick nubs' inboard ends, which are the one place the grid
        /// renderer measures a distance ALONG X rather than mapping a point.
        ///
        /// <para>On a linear axis this is exactly <c>x + TickLengthX * factor</c>, written that way
        /// so the existing expressions keep their bit pattern (multiplying by 1.0 and by 0.5, and
        /// adding a negated value, are all exact). On a log axis a tick nub is a fraction of the
        /// axis's LENGTH IN DECADES, which is a ratio, not a difference.</para>
        /// </summary>
        public double XPlusTickLength(double x, double factor)
        {
            if (_xScale != AxisScale.Log) return x + TickLengthX * factor;
            double right = Window.Right;
            if (!(x > 0) || !(Window.Left > 0) || !(right > Window.Left)) return x;
            double decades = Math.Log10(right) - Math.Log10(Window.Left);
            return x * Math.Pow(10.0, Ticksize * decades * factor);
        }

        /// <summary>The world Y that sits <paramref name="factor"/> tick-lengths from <paramref name="y"/> —
        /// <see cref="XPlusTickLength"/>'s twin for the X ticks' nubs. Linear: exactly the old expression.</summary>
        public double YPlusTickLength(double y, double factor)
        {
            if (_yScale != AxisScale.Log) return y + TickLengthY * factor;
            double top = Window.Bottom;
            if (!(y > 0) || !(Window.Top > 0) || !(top > Window.Top)) return y;
            double decades = Math.Log10(top) - Math.Log10(Window.Top);
            return y * Math.Pow(10.0, Ticksize * decades * factor);
        }

        public bool SecondaryShareGrid { get; set; } = true;
        public bool ShowSecondary      { get; set; } = false;

        /// <summary>Y2's numbers stand on its own spacing rather than on the left axis's grid lines: a step typed for it
        /// says so.</summary>
        public bool Y2OwnTicks => !SecondaryShareGrid || (_y2Step > 0 && WindowSecondary.Height / _y2Step <= MaxUserSteps);

        /// <summary>Nothing is read against Y while Y3 or Y4 is: its grid stays and its numbers, which would name no
        /// trace, are not drawn. Kept by <c>Plot.SyncAxesInUse</c>.</summary>
        public bool YUnused            { get; set; }

        /// <summary>The same of X, while every trace is on X2, whose grid is drawn instead.</summary>
        public bool XUnused            { get; set; }

        // ---- The axes beyond X, Y and Y2 (discussion #144) ----------------

        /// <summary>The outer left Y axis.</summary>
        public ExtraAxis Y3 { get; private set; } = new();
        /// <summary>The outer right Y axis.</summary>
        public ExtraAxis Y4 { get; private set; } = new();
        /// <summary>The second X axis, mapped linear or log as <see cref="XScale"/> says.</summary>
        public ExtraAxis X2 { get; private set; } = new();

        /// <summary>X2 is drawn under X rather than along the top.</summary>
        public bool X2AtBottom { get; set; }

        /// <summary>How much of the plot box's width X2 takes, and how far from its left edge it starts, each a fraction of
        /// that width. Traces on X2 are drawn inside that part alone, so data at a far-off X can stand beside the rest.</summary>
        public double X2Width  { get => _x2Width;  set => _x2Width  = double.IsFinite(value) ? Math.Clamp(value, MinX2Width, 1) : 1; }
        public double X2Offset { get => _x2Offset; set => _x2Offset = double.IsFinite(value) ? Math.Clamp(value, 0, 1 - MinX2Width) : 0; }
        private double _x2Width = 1, _x2Offset;
        public const double MinX2Width = 0.05;

        /// <summary>X2's part of the box, from left to right as fractions: a width that runs past the right edge stops there.</summary>
        public (double From, double To) X2Part => (_x2Offset, Math.Min(1, _x2Offset + _x2Width));

        /// <summary>Puts X2's part where a drag of <paramref name="grip"/> by <paramref name="by"/> (a fraction of the box's
        /// width) takes it from <paramref name="start"/>. What moves lands on a whole per cent; what does not, stays.</summary>
        public void DragX2(X2Grip grip, (double From, double To) start, double by)
        {
            var (from, to) = start;
            double width = to - from;
            switch (grip)
            {
                case X2Grip.Left:  from = Math.Clamp(Math.Round(from + by, 2), 0, to - MinX2Width); break;
                case X2Grip.Right: to   = Math.Clamp(Math.Round(to + by, 2), from + MinX2Width, 1); break;
                case X2Grip.Move:  from = Math.Clamp(Math.Round(from + by, 2), 0, 1 - width); to = from + width; break;
                default: return;
            }
            X2Offset = Math.Round(from, 4);
            X2Width  = Math.Round(to - from, 4);
        }

        /// <summary>The range X2 would have if it ran the whole width of the box at its own scale: what maps it to the canvas.</summary>
        public (double Min, double Max) X2BoxRange
        {
            get
            {
                var (from, to) = X2Part;
                if (from == 0 && to == 1) return (X2.Min, X2.Max);
                bool log = _xScale == AxisScale.Log && X2.Min > 0;
                double a = log ? Math.Log10(X2.Min) : X2.Min, b = log ? Math.Log10(X2.Max) : X2.Max;
                double box = (b - a) / (to - from), left = a - from * box;
                return log ? (Math.Pow(10, left), Math.Pow(10, left + box)) : (left, left + box);
            }
        }

        private readonly AxisLook[] _looks = new AxisLook[Enum.GetValues<AxisId>().Length];

        /// <summary>An axis's colour and minor ticks.</summary>
        public AxisLook Look(AxisId id) => _looks[(int)id];

        public void SetLook(AxisId id, AxisLook look)
        {
            if (look.MinorTicks is < 0 or > AxisLook.MaxMinorTicks) look = look with { MinorTicks = null };
            if (look.Color is not null) look = look with { From = AxisColorFrom.Auto };
            _looks[(int)id] = look;
            SetTicks();
        }

        /// <summary>Every range a pan or a zoom moves. Setting it also restarts the pan snapshots.</summary>
        public AxesRanges Ranges
        {
            get => new(Window, WindowSecondary, (Y3.Min, Y3.Max), (Y4.Min, Y4.Max), (X2.Min, X2.Max));
            set
            {
                Window          = value.Window;
                WindowSecondary = value.WindowSecondary;
                Y3.SetRange(value.Y3.Min, value.Y3.Max);
                Y4.SetRange(value.Y4.Min, value.Y4.Max);
                X2.SetRange(value.X2.Min, value.X2.Max);
                SnapshotForPan();
            }
        }

        /// <summary>Marks where every axis is as the start of a pan.</summary>
        public void SnapshotForPan()
        {
            WindowState          = Window;
            WindowSecondaryState = WindowSecondary;
            Y3.SnapshotState();
            Y4.SnapshotState();
            X2.SnapshotState();
        }

        /// <summary>The range of a slot's X axis.</summary>
        public (double Min, double Max) XRange(AxisSlot slot) =>
            slot.X2 ? (X2.Min, X2.Max)
          : slot.Y == YAxisId.Y2 ? (WindowSecondary.Left, WindowSecondary.Right)
          : (Window.Left, Window.Right);

        /// <summary>The window a trace on <paramref name="slot"/> is seen through.</summary>
        public PlotRect WindowFor(AxisSlot slot)
        {
            var (x0, x1) = XRange(slot);
            var (y0, y1) = YRange(slot);
            return new PlotRect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>The range of a slot's Y axis.</summary>
        public (double Min, double Max) YRange(AxisSlot slot) => slot.Y switch
        {
            YAxisId.Y2 => (WindowSecondary.Top, WindowSecondary.Bottom),
            YAxisId.Y3 => (Y3.Min, Y3.Max),
            YAxisId.Y4 => (Y4.Min, Y4.Max),
            _          => (Window.Top, Window.Bottom),
        };

        /// <summary>The numbered ticks of an extra axis and the spacing they fall on (zero on a log X2, whose ticks are
        /// its decades).</summary>
        public (List<double> Ticks, double Step) ExtraTicks(ExtraAxis axis)
        {
            if (ReferenceEquals(axis, X2) && _xScale == AxisScale.Log)
                return (LogLattice(axis.Min, axis.Max, major: true), 0);
            double step;
            if (axis.Step > 0 && axis.Span / axis.Step <= MaxUserSteps) step = axis.Step;
            else
            {
                // In a part of the width there is room for that part of the numbers, but never fewer than about two.
                double part = ReferenceEquals(axis, X2) ? X2Part.To - X2Part.From : 1;
                do { step = NiceStep(axis.Span / part); part *= 1.3; } while (axis.Span / step < 2 && part < 1);
            }
            return (Lattice(axis.Min, axis.Max, step), step);
        }

        /// <summary>The unnumbered ticks between an extra axis's <see cref="ExtraTicks"/>: one, or as many as its look says.</summary>
        public List<double> ExtraMinorTicks(ExtraAxis axis)
        {
            if (ReferenceEquals(axis, X2) && _xScale == AxisScale.Log)
                return LogLattice(axis.Min, axis.Max, major: false);
            var id  = ReferenceEquals(axis, X2) ? AxisId.X2 : ReferenceEquals(axis, Y3) ? AxisId.Y3 : AxisId.Y4;
            int per = (Look(id).MinorTicks ?? 1) + 1;
            return Lattice(axis.Min, axis.Max, ExtraTicks(axis).Step / per, skipEvery: per);
        }

        /// <summary>1, 2 or 5 times a power of ten giving four to nine intervals over <paramref name="range"/>.</summary>
        private static double NiceStep(double range)
        {
            double x = Math.Pow(10.0, Math.Floor(Math.Log10(range)));
            double n = range / x;                                     // 1 … 10
            return n >= 5 ? x : n >= 2 ? x / 2 : x / 5;
        }

        // ---- Viewport (fractional sub-region of the canvas) -------------

        public PlotRect Viewport { get; set; } = new PlotRect(0.15, 0.05, 0.80, 0.88);

        // ---- Constructors -----------------------------------------------

        public Axes() { }

        /// <summary>Deep-copy constructor.</summary>
        public Axes(Axes src)
        {
            // FIRST, and it has to be: Window's setter repairs its value differently in each mode,
            // so a copy that took the windows before the mode would run a log window through the
            // linear zero-nudge.
            _xScale                = src._xScale;
            _yScale                = src._yScale;
            Box                    = src.Box;
            FontSizeLabel          = src.FontSizeLabel;
            FontSizeTicks          = src.FontSizeTicks;
            NumDigitsLeftY         = src.NumDigitsLeftY;
            NumDigitsRightY        = src.NumDigitsRightY;
            NumDigitsXAxis         = src.NumDigitsXAxis;
            Window                 = src.Window;
            WindowSecondary        = src.WindowSecondary;
            Viewport               = src.Viewport;
            WindowState            = src.WindowState;
            WindowSecondaryState   = src.WindowSecondaryState;
            LockedPanning          = src.LockedPanning;
            EqualAspect            = src.EqualAspect;
            XTick                  = src.XTick;
            YTick                  = src.YTick;
            Y2Tick                 = src.Y2Tick;
            ShowSecondary          = src.ShowSecondary;
            YUnused                = src.YUnused;
            XUnused                = src.XUnused;
            SecondaryShareGrid     = src.SecondaryShareGrid;
            GridThicknessFactor    = src.GridThicknessFactor;
            TickThicknessFactor    = src.TickThicknessFactor;
            MinorTransparencyScale = src.MinorTransparencyScale;
            Ticksize               = src.Ticksize;
            MajorX                 = src.MajorX;
            _autoMajorX            = src._autoMajorX;
            MajorY                 = src.MajorY;
            _xStep                 = src._xStep;
            _yStep                 = src._yStep;
            _y2Step                = src._y2Step;
            Y3                     = src.Y3.Clone();
            Y4                     = src.Y4.Clone();
            X2                     = src.X2.Clone();
            X2AtBottom             = src.X2AtBottom;
            _x2Width               = src._x2Width;
            _x2Offset              = src._x2Offset;
            src._looks.CopyTo(_looks, 0);
        }

        // ---- Panning helpers --------------------------------------------

        /// <summary>
        /// Pans the primary window by a world delta.
        ///
        /// <para><b>On a log axis <paramref name="dx"/> is a number of DECADES, not a frequency
        /// difference</b>, and the window slides multiplicatively. That is not a special case bolted
        /// on: the only caller that produces a world dx is
        /// <see cref="TranslateFromPointer"/>, which divides a pixel delta by the axis's own
        /// <c>XScale</c> — and in log mode that scale is px per decade, so the quotient is already
        /// in the right units. A difference applied to a log axis walks the left edge through zero
        /// and out the other side.</para>
        /// </summary>
        /// <param name="evenIfLocked">A pan asked for explicitly (Ctrl/Cmd-drag on a Data Display), which moves a locked
        /// window too.</param>
        public void Translate(double dx, double dy, bool evenIfLocked = false)
        {
            if (LockedPanning && !evenIfLocked) return;
            // A log left Y slides by decades the same way (discussion #52): dy is decades there too.
            double y = WindowState.Y - dy, h = Window.Height;
            if (_yScale == AxisScale.Log) { double g = Math.Pow(10.0, -dy); y = WindowState.Y * g; h = WindowState.Height * g; }
            if (_xScale == AxisScale.Log)
            {
                double f = Math.Pow(10.0, -dx);
                Window = new PlotRect(WindowState.X * f, y,
                                      WindowState.Width * f, h);
                return;
            }
            Window = new PlotRect(WindowState.X - dx, y,
                              Window.Width, h);
        }

        public void TranslateSecondary(double dx, double dy, bool evenIfLocked = false)
        {
            if (LockedPanning && !evenIfLocked) return;
            if (_xScale == AxisScale.Log)
            {
                double f = Math.Pow(10.0, -dx);
                WindowSecondary = new PlotRect(
                    WindowSecondaryState.X * f,
                    WindowSecondaryState.Y - dy,
                    WindowSecondaryState.Width * f,
                    WindowSecondary.Height);
                return;
            }
            WindowSecondary = new PlotRect(
                WindowSecondaryState.X - dx,
                WindowSecondaryState.Y - dy,
                WindowSecondary.Width,
                WindowSecondary.Height);
        }

        /// <summary>
        /// Pans BOTH windows by a pointer delta measured in canvas pixels, converting that delta
        /// through EACH axis's own world→canvas scale. Call once per pointer-move with the deltas
        /// accumulated since <see cref="WindowState"/>/<see cref="WindowSecondaryState"/> were
        /// snapshotted; a no-op while <see cref="LockedPanning"/> is set.
        /// </summary>
        /// <remarks>
        /// <b>The two axes do not share a scale.</b> A drag of N pixels is a different world
        /// distance on the left axis than on the right one whenever their windows differ — which is
        /// the normal case, not an edge case: Match Designer's magnitude plot puts |S11| and |S21|
        /// on separate dB ranges, and its phase plot puts degrees against group delay. Converting
        /// the pointer delta once, with the PRIMARY scale, and applying that world number to the
        /// secondary window is what made right-axis traces shear away from the pointer and off the
        /// plot as soon as the user turned Lock Axes Panning off (owner, 2026-08-21). Both
        /// conversions live here so a caller cannot pass one axis's scale to the other again.
        ///
        /// <para><b>The delta is quantized to whole canvas pixels, and that is load-bearing</b>
        /// (owner, 2026-08-21: <i>"as I pan left or right in an axis, the y-axis and right y-axis
        /// numbers and the ticks wiggle/glitch slightly … same with x-axis when I pan up or
        /// down"</i>). A pointer delta is a fractional number of pixels, and nobody drags along an
        /// exact axis: a horizontal drag still carries a few tenths of a pixel of Y. Unrounded,
        /// that repainted the entire Y tick column at a new sub-pixel phase on EVERY pointer event
        /// — measured at ~700 changed pixels on the left axis and ~900 on the right for jitter
        /// under half a pixel — which is the shimmer. Rounding fixes both halves at once:</para>
        /// <list type="bullet">
        /// <item>the orthogonal axis stops moving at all until the pointer has crossed a whole
        /// pixel, so an axis-aligned drag leaves it pixel-identical; and</item>
        /// <item>the axis being panned translates by an EXACT integer — a tick's canvas position
        /// works out to <c>before + delta</c> exactly, since the offset term absorbs the shift —
        /// so every glyph keeps its sub-pixel phase and simply slides.</item>
        /// </list>
        /// <para>The right axis was the worse of the two because <see cref="SecondaryShareGrid"/>
        /// derives its tick VALUES from <c>(y − Window.Top) / Window.Height</c>: a sub-pixel change
        /// in <c>Window.Top</c> re-numbers it, rather than merely re-placing it.</para>
        /// <para>Rounding the accumulated drag-start delta (not a per-event increment) is what
        /// keeps this a clean staircase with no accumulated drift.</para>
        /// </remarks>
        public void TranslateFromPointer(
            double dxPx,           double dyPx,
            double primaryXScale,  double primaryYScale,
            double secondaryXScale, double secondaryYScale, bool evenIfLocked = false)
        {
            dxPx = Math.Round(dxPx);
            dyPx = Math.Round(dyPx);

            Translate(dxPx / primaryXScale, dyPx / primaryYScale, evenIfLocked);
            if (ShowSecondary)
                TranslateSecondary(dxPx / secondaryXScale, dyPx / secondaryYScale, evenIfLocked);
        }

        /// <summary>
        /// The Y3, Y4 and X2 half of <see cref="TranslateFromPointer"/>, on the same terms: whole pixels, each axis through
        /// its own scale. With <paramref name="only"/>, that one axis alone moves (a drag over its numbers).
        /// </summary>
        public void TranslateExtrasFromPointer(double dxPx, double dyPx, TransformSet tf, bool evenIfLocked = false,
                                               ExtraAxis? only = null)
        {
            if (LockedPanning && !evenIfLocked) return;
            dxPx = Math.Round(dxPx);
            dyPx = Math.Round(dyPx);
            void Slide(ExtraAxis a, double d, bool log)
            {
                if (!a.Show || only is not null && !ReferenceEquals(only, a)) return;
                if (log)
                {
                    double f = Math.Pow(10.0, -d), ratio = a.Max / a.Min;
                    a.SetRange(a.MinState * f, a.MinState * f * ratio);
                }
                else a.SetRange(a.MinState - d, a.MinState - d + a.Span);
            }
            Slide(Y3, dyPx / tf.Y3.Scale, false);
            Slide(Y4, dyPx / tf.Y4.Scale, false);
            Slide(X2, dxPx / tf.X2.Scale, tf.XLog);
        }

        /// <summary>
        /// The right-button drag, which pans the SECONDARY Y axis alone. Same whole-pixel
        /// quantization as <see cref="TranslateFromPointer"/>, for the same reason — the right
        /// axis's own numbers shimmer under a sub-pixel delta just as readily.
        /// </summary>
        public void TranslateSecondaryFromPointer(double dyPx, double secondaryYScale)
            => TranslateSecondary(0, Math.Round(dyPx) / secondaryYScale);

        // ---- Tick interval calculation ----------------------------------

        /// <summary>
        /// Returns a nice minor-tick interval for the given data range,
        /// targeting roughly 10–20 ticks across the range.
        /// </summary>
        public double CalcInterval(double range)
        {
            if (range <= 0) return 1;
            double x = Math.Pow(10.0, Math.Floor(Math.Log10(range)));
            if (range / (x / 2.0) >= 10) return x / 2.0;
            if (range / (x / 5.0) >= 10) return x / 5.0;
            return x / 10.0;
        }

        private void SetTicks()
        {
            XTick  = CalcInterval(Window.Width);
            YTick  = CalcInterval(Window.Height);
            Y2Tick = CalcInterval(WindowSecondary.Height);

            double numXTicks = Math.Round(Window.Width / XTick);
            int    wInt      = (int)Window.Width;

            MajorX = wInt switch
            {
                0 => numXTicks < 15 ? 2 : 5,
                1 => 2,
                2 => 2,
                3 => 5,
                4 => numXTicks < 15 ? 2 : 5,
                5 => numXTicks < 15 ? 2 : 5,
                _ => 2
            };
            _autoMajorX = MajorX;

            // A typed step replaces the automatic MAJOR spacing; the minor ticks split it in MajorX/MajorY.
            if (_xStep > 0 && _xScale != AxisScale.Log && Window.Width / _xStep <= MaxUserSteps)
                XTick = _xStep / MajorStep(MajorX);
            MajorY = 2;
            if (_yStep > 0 && _yScale != AxisScale.Log && Window.Height / _yStep <= MaxUserSteps)
                YTick = _yStep / MajorStep(MajorY);
            if (_y2Step > 0 && WindowSecondary.Height / _y2Step <= MaxUserSteps)
                Y2Tick = _y2Step / MajorStep(MajorY);

            // A typed count of minor ticks splits the same major spacing into that many more parts.
            if (Look(AxisId.X).MinorTicks is { } nx)
            {
                XTick *= MajorStep(MajorX) / (nx + 1.0);
                MajorX = nx + 1;
            }
            if (Look(AxisId.Y).MinorTicks is { } ny)
            {
                YTick  *= MajorStep(MajorY) / (ny + 1.0);
                Y2Tick *= MajorStep(MajorY) / (ny + 1.0);       // Y2's major spacing is MajorY of them too
                MajorY  = ny + 1;
            }
        }

        // ---- Tick position calculation ----------------------------------

        /// <summary>
        /// Returns all tick positions in world coordinates for both axes.
        /// </summary>
        public TickSet Ticks(bool minorTicks)
        {
            int majX = MajorStep(MajorX);
            int majY = MajorStep(MajorY);

            double dmx = XTick * majX;
            double dmy = YTick * majY;
            if (dmx <= 0) dmx = 0.05;
            if (dmy <= 0) dmy = 0.05;

            var majorXTicks = _xScale == AxisScale.Log
                ? LogLattice(Window.Left, Window.Right, major: true)
                : Lattice(Window.Left, Window.Right,  dmx);
            if (XUnused) majorXTicks = ExtraTicks(X2).Ticks.ConvertAll(XUnderX2);
            var majorYTicks = _yScale == AxisScale.Log
                ? LogLattice(Window.Top, Window.Bottom, major: true)
                : Lattice(Window.Top,  Window.Bottom, dmy);

            // Secondary Y major ticks
            var majorY2Ticks = new List<double>();
            if (!Y2OwnTicks)
            {
                foreach (var y in majorYTicks)
                {
                    double frac = (y - Window.Top) / Window.Height;
                    majorY2Ticks.Add(WindowSecondary.Top + frac * WindowSecondary.Height);
                }
            }
            else
            {
                double dmy2 = Y2Tick * majY;
                if (dmy2 <= 0) dmy2 = 0.05;
                majorY2Ticks = Lattice(WindowSecondary.Top, WindowSecondary.Bottom, dmy2);
            }

            // Ensure equal-length lists before Zip
            while (majorY2Ticks.Count < majorYTicks.Count)  majorY2Ticks.Add(double.NaN);
            while (majorYTicks.Count  < majorY2Ticks.Count) majorYTicks.Add(double.NaN);

            var minorX  = new List<double>();
            var minorY  = new List<double>();
            var minorY2 = new List<double>();

            if (minorTicks)
            {
                minorX = _xScale == AxisScale.Log
                    ? LogLattice(Window.Left, Window.Right, major: false)
                    : Lattice(Window.Left, Window.Right,  XTick, skipEvery: majX);
                if (XUnused) minorX = ExtraMinorTicks(X2).ConvertAll(XUnderX2);
                minorY = _yScale == AxisScale.Log
                    ? LogLattice(Window.Top, Window.Bottom, major: false)
                    : Lattice(Window.Top,  Window.Bottom, YTick, skipEvery: majY);

                // Y2's own count splits its major spacing wherever that falls: on the shared grid it starts from where the
                // left axis's zero lies on the right one.
                if (ShowSecondary && Look(AxisId.Y2).MinorTicks is { } n2 && (Y2OwnTicks || _yScale != AxisScale.Log))
                {
                    double ratio = WindowSecondary.Height / Window.Height;
                    double major = Y2OwnTicks ? Y2Tick * majY : dmy * ratio;
                    double zero  = Y2OwnTicks ? 0 : WindowSecondary.Top - Window.Top * ratio;
                    minorY2 = Lattice(WindowSecondary.Top - zero, WindowSecondary.Bottom - zero, major / (n2 + 1), skipEvery: n2 + 1)
                              .ConvertAll(v => v + zero);
                }
                else if (ShowSecondary)
                {
                    if (!Y2OwnTicks)
                    {
                        foreach (var y in minorY)
                        {
                            double frac = (y - Window.Top) / Window.Height;
                            minorY2.Add(WindowSecondary.Top + frac * WindowSecondary.Height);
                        }
                    }
                    else
                    {
                        minorY2 = Lattice(WindowSecondary.Top, WindowSecondary.Bottom,
                                          Y2Tick, skipEvery: majY);
                    }
                }
            }

            return new TickSet
            {
                MajorX  = majorXTicks,
                MajorY  = majorYTicks.Zip(majorY2Ticks,
                              (p, s) => (Primary: p, Secondary: s)).ToList(),
                MinorX  = minorX,
                MinorY  = minorY,
                MinorY2 = minorY2
            };
        }

        // ---- Private helpers --------------------------------------------

        /// <summary>The X value drawn where X2 has <paramref name="v"/>: with nothing on X, the grid is X2's.</summary>
        private double XUnderX2(double v)
        {
            var (min, max) = X2BoxRange;
            if (_xScale != AxisScale.Log)
                return Window.Left + (v - min) / (max - min) * Window.Width;
            double f = Math.Log(v / min) / Math.Log(max / min);
            return Window.Left * Math.Pow(Window.Right / Window.Left, f);
        }

        /// <summary>Hard cap on how many ticks one axis may generate, so a degenerate interval
        /// (a hand-set tick spacing orders of magnitude below the range) cannot allocate without
        /// bound. Well above what <see cref="CalcInterval"/> ever produces — it targets 10–20.</summary>
        private const int MaxTicksPerAxis = 5000;

        /// <summary>The major-tick multiplier as the whole number it always is (2 or 5 from
        /// <see cref="SetTicks"/>), floored at 1 so a zeroed value cannot divide by nothing.</summary>
        private static int MajorStep(double major)
        {
            int m = (int)Math.Round(major);
            return m < 1 ? 1 : m;
        }

        /// <summary>
        /// The ticks of the lattice <c>{n·step}</c> lying within <c>[from, to]</c>, in ascending
        /// order. With <paramref name="skipEvery"/> &gt; 0, every <paramref name="skipEvery"/>-th
        /// lattice point is omitted — which is exactly the set of MAJOR ticks when the caller
        /// passes the minor spacing and the major multiplier, so this one method yields both the
        /// major ticks and the minor ticks that are not also major.
        /// </summary>
        /// <remarks>
        /// <b>Two things here are load-bearing, both learned from a real panning artefact
        /// (owner, 2026-08-21: "still glitchy … I even see some ticks leave the world space and
        /// render outside the rect plot's box").</b>
        ///
        /// <para><b>1. Values are <c>n · step</c>, never an accumulated <c>v += step</c>.</b> The
        /// old code walked the axis by repeated addition, so a tick's value depended on how many
        /// additions it took to get there — and that count changes as you pan, since the starting
        /// index moves. Multiplying by the index makes a given grid line's value identical at every
        /// pan offset, which is what a grid line is supposed to be.</para>
        ///
        /// <para><b>2. Minor-vs-major is separated by INDEX, not by comparing the values.</b> The
        /// old code built a <c>HashSet&lt;double&gt;</c> of the major values and dropped any minor
        /// that matched exactly — and with a tick spacing of 0.2 (which <see cref="CalcInterval"/>
        /// returns constantly, and which has no exact binary representation) five accumulated 0.2s
        /// are NOT bit-equal to one accumulated 1.0, so the dedup silently failed. The minor grid
        /// line was then painted over the major one — same pixel, lighter paint, drawn second—-so
        /// three of every four major gridlines rendered in the WRONG SHADE. Worse, which ones
        /// failed changed as the window moved (measured over a 400 px pan: `.XXX` → `..XX` →
        /// `X.XX` → `.X.X` → `XXXX`), so the gridlines visibly flickered between shades while
        /// dragging. A major tick is the lattice point whose index is a multiple of the major
        /// multiplier; that is an integer fact and cannot round off.</para>
        ///
        /// <para>The Y axis never showed it, which is why it went unnoticed: its spacings came out
        /// as 2 and 4, and doubling a power of two IS exact.</para>
        /// </remarks>
        /// <summary>
        /// The X ticks of a base-10 log axis: the MAJOR set (which carries the labels) or the MINOR
        /// set, which is everything in the sub-decade lattice that is not major.
        ///
        /// <para><b>Three tiers, because a decade lattice stops existing as you zoom in.</b> The
        /// brief's rule — majors are the decades, minors the 2…9 within each — is right for the
        /// span this feature exists for and produces NO tick at all on a window of 1…2 GHz. An
        /// unlabelled axis is a worse defect than the one being fixed, so:</para>
        /// <list type="number">
        /// <item>two decades or more in view: majors are 10ⁿ, minors are {2…9}·10ⁿ;</item>
        /// <item>less than that: majors are {1,2,5}·10ⁿ, minors the remaining {3,4,6,7,8,9}·10ⁿ —
        /// the sub-decade marks a reader already looks for;</item>
        /// <item>narrower than even that lattice can populate (fewer than three majors — two is the
        /// window's own two edges and leaves the interior unlabelled), the axis is
        /// effectively linear over the window and is ticked linearly, by the SAME
        /// <see cref="CalcInterval"/>/<see cref="Lattice"/> pair the linear axis uses. The mapping
        /// stays logarithmic; only the choice of where to put the marks changes.</item>
        /// </list>
        ///
        /// <para>Values are <c>m · 10ⁿ</c> computed from the integers, never accumulated — the same
        /// property <see cref="Lattice"/>'s own remarks are about, and the reason a decade line's
        /// value is identical at every pan offset.</para>
        /// </summary>
        private List<double> LogLattice(double lo, double hi, bool major)
        {
            var list = new List<double>();
            if (!(lo > 0) || !(hi > lo) || !double.IsFinite(hi)) return list;

            double lgLo = Math.Log10(lo), lgHi = Math.Log10(hi);
            if (lgHi - lgLo > MaxLogDecades) return list;

            int[] mant = lgHi - lgLo >= 2.0
                ? (major ? [1] : [2, 3, 4, 5, 6, 7, 8, 9])
                : (major ? [1, 2, 5] : [3, 4, 6, 7, 8, 9]);

            int e0 = (int)Math.Floor(lgLo), e1 = (int)Math.Floor(lgHi);
            double eps = 1e-10;
            for (int e = e0; e <= e1; e++)
            {
                double decade = Math.Pow(10.0, e);
                foreach (int m in mant)
                {
                    double v = m * decade;
                    if (v >= lo * (1 - eps) && v <= hi * (1 + eps)) list.Add(v);
                }
            }
            list.Sort();

            // Tier 3: the sub-decade lattice did not populate the window either. Fall back to the
            // linear tick lattice over the same window — at this zoom the log map differs from an
            // affine one by less than a pixel, and a labelled axis is the point.
            if (list.Count < 3 && lgHi - lgLo < 2.0)
            {
                double step = CalcInterval(hi - lo);
                int    majX = MajorStep(_autoMajorX);
                return major ? Lattice(lo, hi, step * majX)
                             : Lattice(lo, hi, step, skipEvery: majX);
            }
            return list;
        }

        /// <summary>Hard cap on a log axis's span, so a window whose left edge has collapsed toward
        /// zero cannot ask for an unbounded number of decades. Twenty-four decades is wider than
        /// any physical frequency axis and still finite.</summary>
        private const int MaxLogDecades = 24;

        private static List<double> Lattice(double from, double to, double step, int skipEvery = 0)
        {
            var list = new List<double>();
            if (!(step > 0) || !(to >= from)) return list;

            double eps = 1e-10 * Math.Abs(to == 0 ? 1 : to);
            double qLo = from / step;
            double qHi = (to + eps) / step;
            if (double.IsNaN(qLo) || double.IsNaN(qHi)) return list;
            if (qHi - qLo > MaxTicksPerAxis) return list;

            long first = (long)Math.Ceiling(qLo);
            long last  = (long)Math.Floor(qHi);
            for (long n = first; n <= last; n++)
            {
                if (skipEvery > 0 && n % skipEvery == 0) continue;
                list.Add(n * step);
            }
            return list;
        }
    }
}

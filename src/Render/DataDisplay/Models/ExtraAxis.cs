// ================================================================
//  ExtraAxis.cs  —  the axes of a rectangular plot beyond X, Y and Y2
//
//  Y3 stands outside Y on the left, Y4 outside Y2 on the right, and X2
//  along the top or under X. Each exists while a trace is drawn against it, as Y2
//  does (Plot.SyncAxesInUse). All three are linear, except that X2 maps as
//  X does. They carry their own numbered ticks and draw no grid lines.
// ================================================================

using System;
using SkiaSharp;

namespace CircuitRF.Render.DataDisplay
{
    /// <summary>A rectangular plot's Y axes, from the one a trace is on by default. Saved by name.</summary>
    public enum YAxisId
    {
        /// <summary>The left axis.</summary>
        Y,
        /// <summary>The right axis (<see cref="Axes.WindowSecondary"/>).</summary>
        Y2,
        /// <summary>The outer left axis (<see cref="Axes.Y3"/>).</summary>
        Y3,
        /// <summary>The outer right axis (<see cref="Axes.Y4"/>).</summary>
        Y4,
    }

    /// <summary>Every axis of a rectangular plot. Saved by name.</summary>
    public enum AxisId { X, X2, Y, Y2, Y3, Y4 }

    /// <summary>What a drag of X2's line moves: an end of it, or all of it.</summary>
    public enum X2Grip { None, Left, Right, Move }

    /// <summary>Whose colour an axis is drawn in when none was picked for it.</summary>
    public enum AxisColorFrom
    {
        /// <summary>An extra axis with one trace takes that trace's; any other takes the plot's.</summary>
        Auto,
        /// <summary>The plot's own: its frame, ticks and text.</summary>
        Plot,
        /// <summary>The first trace's on the axis.</summary>
        Trace,
    }

    /// <summary>How one axis is drawn. A null <paramref name="Color"/> is taken from what <paramref name="From"/> says, and
    /// null <paramref name="MinorTicks"/> are spaced by the plot.</summary>
    public readonly record struct AxisLook(SKColor? Color, int? MinorTicks, AxisColorFrom From = AxisColorFrom.Auto)
    {
        /// <summary>The most minor ticks between two numbered ones.</summary>
        public const int MaxMinorTicks = 20;
    }

    /// <summary>The pair of axes a trace is drawn against.</summary>
    public readonly record struct AxisSlot(YAxisId Y, bool X2 = false)
    {
        /// <summary>The two-axis spelling: false is X and Y, true X and Y2.</summary>
        public static implicit operator AxisSlot(bool secondary) => new(secondary ? YAxisId.Y2 : YAxisId.Y);
    }

    /// <summary>One of <see cref="Axes.Y3"/>, <see cref="Axes.Y4"/> and <see cref="Axes.X2"/>: its range and settings.</summary>
    public sealed class ExtraAxis
    {
        /// <summary>A trace is drawn against this axis, so it is drawn.</summary>
        public bool Show { get; set; }

        public double Min { get; private set; }
        public double Max { get; private set; } = 1;
        public double Span => Max - Min;

        /// <summary><see cref="Min"/> when the current pan began.</summary>
        public double MinState { get; set; }

        /// <summary>Fitted to its traces after every run and every edit.</summary>
        public bool Autoscale { get; set; } = true;

        /// <summary>The typed spacing of the numbered ticks; zero is automatic.</summary>
        public double Step { get => _step; set => _step = double.IsFinite(value) && value > 0 ? value : 0; }
        private double _step;

        /// <summary>The typed label and whether it replaces the traces' own.</summary>
        public string Label   { get; set; } = "";
        public bool   LabelOn { get; set; }
        /// <summary>The label drawn in place of the traces' own; empty when there is none.</summary>
        public string CustomLabel => LabelOn ? Label : "";

        /// <summary>It is mapped in decades, so its range starts above 0. X2 alone, as <see cref="Axes.XScale"/> says.</summary>
        internal bool Log { get; set; }

        /// <summary>Sets the range; a degenerate or non-finite one is refused. One that a log axis cannot draw is repaired as
        /// X's is (<see cref="Axes.RepairLogWindow"/>).</summary>
        public bool SetRange(double min, double max)
        {
            if (!double.IsFinite(min) || !double.IsFinite(max) || !(max > min)) return false;
            if (Log && min <= 0)
            {
                var r = Axes.RepairLogWindow(new PlotRect(min, 0, max - min, 1));
                (min, max) = (r.Left, r.Right);
            }
            Min = min;
            Max = max;
            return true;
        }

        public void SnapshotState() => MinState = Min;

        public ExtraAxis Clone() => (ExtraAxis)MemberwiseClone();
    }

    /// <summary>Every range a pan or a zoom moves, as one value: what an undo step restores.</summary>
    public readonly record struct AxesRanges(
        PlotRect Window, PlotRect WindowSecondary,
        (double Min, double Max) Y3, (double Min, double Max) Y4, (double Min, double Max) X2);
}

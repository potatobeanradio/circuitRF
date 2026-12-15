// ================================================================
//  Marker.cs  —  Frequency marker value object
//
//  Ported from splotRF/src/Models/Marker.cs — namespace renamed to
//  CircuitRF.Ui.DataDisplay.  ComplexStringHelper.Format (splotRF
//  ViewModel type not ported) is inlined in Format().
// ================================================================

using System;
using System.Numerics;
using RfCore;

namespace CircuitRF.Render.DataDisplay
{
    // ============================================================
    //  MarkerStyle
    // ============================================================

    public enum MarkerStyle { Small, Medium, Large, XLarge }

    public enum MarkerKind { Polyline, Spectrum, StabilityCircle, Table, Contour }

    public enum MarkerFunction { Normal, Minimum, Maximum, Vertical }

    /// <summary>
    /// What a reflection marker's impedance row is read against (issue #100). The curve does not move: only the
    /// number in the box changes. <b>Append only</b> — a <c>.cdd</c> stores the member name.
    /// </summary>
    public enum MarkerImpedanceReference
    {
        /// <summary>The port's own reference, as the trace plots Γ: the true input impedance,
        /// (Z0* + Z0·Γ)/(1 − Γ). With <see cref="Marker.ImpedanceReferencePort"/> set, that port's reference instead.</summary>
        Port,
        /// <summary>Normalised, z = (1 + Γ)/(1 − Γ): what the chart's grid shows under the point.</summary>
        Chart,
        /// <summary>A chosen impedance Zv: Zv·(1 + Γ)/(1 − Γ).</summary>
        Value,
    }

    /// <summary>The extra rows a reflection marker can show. Stored in a <c>.cdd</c> only when one is set.</summary>
    [Flags]
    public enum MarkerReadouts { None = 0, Vswr = 1, ReturnLoss = 2, MismatchLoss = 4, Q = 8 }

    public static class MarkerStyleExtensions
    {
        public static string Description(this MarkerStyle s) => s switch
        {
            MarkerStyle.Small  => "Small",
            MarkerStyle.Medium => "Medium",
            MarkerStyle.Large  => "Large",
            MarkerStyle.XLarge => "X-Large",
            _                  => s.ToString()
        };

        public static string ShortDescription(this MarkerStyle s) => s switch
        {
            MarkerStyle.Small  => "S",
            MarkerStyle.Medium => "M",
            MarkerStyle.Large  => "L",
            MarkerStyle.XLarge => "XL",
            _                  => s.ToString()
        };

        /// <summary>Multiplier applied to the base font-size in the renderer.</summary>
        public static double FontScale(this MarkerStyle s) => s switch
        {
            MarkerStyle.Small  => 0.5,
            MarkerStyle.Medium => 1.0,
            MarkerStyle.Large  => 1.5,
            MarkerStyle.XLarge => 2.0,
            _                  => 1.0
        };
    }

    // ============================================================
    //  Marker
    // ============================================================

    public class Marker
    {
        // ---- Identity ---------------------------------------------------

        public Guid Id { get; set; } = Guid.NewGuid();

        // ---- Core state -------------------------------------------------

        private string _name = "m1";
        public string Name
        {
            get => _name;
            set => _name = string.IsNullOrEmpty(value) ? $"m{Index}" : value;
        }

        public int            Index                  { get; set; }
        public double         Freq                   { get; set; }
        public FreqUnit       FreqUnits              { get; set; } = FreqUnit.GHz;
        public MatrixFormat   MatrixFormat           { get; set; } = MatrixFormat.MA;
        public MatrixFormat   MatrixFormatImpedance  { get; set; } = MatrixFormat.RI;
        /// <summary>The Norm Z switch from before <see cref="ImpedanceReference"/>. <b>Stored, never read for the
        /// readout</b>: a <c>.cdd</c> and a <c>.csmith</c> carry it, and <see cref="NormZReference"/> turns it into a
        /// reference when a file is loaded.</summary>
        public bool           UseNormalizedImpedance { get; set; }
        public bool           IsMulti                { get; set; }
        public bool           IsDelta                { get; set; }
        public MarkerStyle    Style                  { get; set; } = MarkerStyle.Medium;
        public int            MaximumFractionDigits  { get; set; } = 4;
        public PrecisionFormat FormatString          { get; set; } = PrecisionFormat.G;
        public MarkerKind     MarkerKind             { get; set; } = MarkerKind.Polyline;
        public MarkerFunction Function               { get; set; } = MarkerFunction.Normal;
        public bool           Unavailable            { get; set; }
        public bool           ShowInfoBox            { get; set; } = true;

        /// <summary>
        /// The info box sits on the display's card: true draws the card, false the text alone. Null — a marker from a
        /// file written before — keeps the application's Marker Box setting (a border, filled or not).
        /// </summary>
        public bool?          InfoBoxCard            { get; set; }
        public bool           ContourSnapped         { get; set; }
        public bool           VswrEnabled            { get; set; }
        public double         VswrValue              { get; set; } = 2.0;

        /// <summary>
        /// Info-box position in screen pixels relative to the PlotContainerView top-left.
        /// NaN means "not placed yet".
        /// </summary>
        public PlotPoint InfoBoxPos { get; set; } = new(double.NaN, double.NaN);

        /// <summary>
        /// For stability-circle markers: the snapped perimeter point
        /// in world coordinates.
        /// </summary>
        public System.Numerics.Vector2 PositionStatic { get; set; }

        /// <summary>
        /// <b>This marker is placed where it was put, not on a curve</b> —
        /// <see cref="PositionStatic"/> IS its world position and nothing resolves it against a
        /// trace (owner instruction, 2026-09-19: markers were stuck on the traces and should be
        /// placeable anywhere on the Smith chart).
        /// </summary>
        /// <remarks>
        /// <b>Set by <see cref="Plot.FreeMarkers"/>, which today only the Smith Chart document turns
        /// on.</b> A marker on an ordinary Data Display trace is a reading OF that trace at a
        /// frequency — it steps with the arrow keys, it reports S₂₁ at that point, and cutting it
        /// loose would make all of that meaningless. On a matching chart the marker is a TARGET the
        /// user is aiming the network at, which is a position and not a sample. So the two
        /// behaviours coexist and the plot says which it is.
        ///
        /// <para>The marker still belongs to a trace's <c>Markers</c> list, because that is where
        /// markers live; what changes is that the list is storage rather than meaning. Holding shift
        /// while dragging snaps the position onto the nearest curve on the plot, which is how a free
        /// marker is put exactly on a stability circle or on the load locus.</para>
        /// </remarks>
        public bool FreePosition { get; set; }

        /// <summary>
        /// A free marker that is currently sitting ON a curve, because a shift-drag put it there
        /// (owner instruction, 2026-09-19).
        /// </summary>
        /// <remarks>
        /// <b>It changes the GLYPH and nothing else.</b> A free marker reads as a filled ring — the
        /// loadpull contour marker's own glyph, which is the one this application already uses for
        /// "a reading that is not a sample of a swept curve" — and a snapped one reads as the
        /// ordinary triangle, which is what every marker that IS a reading of a trace looks like.
        /// So the picture says which of the two a marker is, rather than the user having to
        /// remember whether they were holding shift.
        ///
        /// <para><b>It is cleared by anything that takes the marker off the curve</b>: an
        /// un-shifted drag, and re-pointing the marker at another trace from its context menu. Both
        /// leave it where it is and neither can know that it is still on anything, so the honest
        /// answer is "floating" and the glyph goes back to the ring.</para>
        ///
        /// <para>Meaningless unless <see cref="FreePosition"/> is set, and read nowhere else: a
        /// marker that is a reading of its trace is already on its curve by construction.</para>
        /// </remarks>
        public bool SnappedToCurve { get; set; }

        // ---- Impedance reference and reflection readouts (issue #100) ----

        /// <summary>What the impedance row is read against. <see cref="MarkerImpedanceReference.Port"/>, the default, is
        /// the true input impedance; the trace's Z0 Override is a different thing (it renormalises S and moves the
        /// curve), and this only changes the readout.</summary>
        public MarkerImpedanceReference ImpedanceReference { get; set; }

        /// <summary>Zv for <see cref="MarkerImpedanceReference.Value"/>; 50 Ω until chosen.</summary>
        public Complex ImpedanceReferenceValue { get; set; } = new(50, 0);

        /// <summary>For <see cref="MarkerImpedanceReference.Port"/>: the number of the port whose reference the row is
        /// read against. 0, the default, is the marker's own port.</summary>
        public int ImpedanceReferencePort { get; set; }

        /// <summary>The row reads the admittance, Y = 1/Z, in the same reference.</summary>
        public bool ReadAdmittance { get; set; }

        /// <summary>VSWR, return loss and mismatch loss of the plotted Γ, and the Q of the row's impedance.</summary>
        public MarkerReadouts Readouts { get; set; }

        /// <summary>
        /// The reference a stored Norm Z switch stands for: on is <see cref="MarkerImpedanceReference.Chart"/>, which
        /// equals the old normalised row whenever the port's reference is real. <b>Only a reflection marker ever read
        /// the switch</b> — a free marker and one on a contour always printed ohms — so for them it means Port, whatever
        /// the file says.
        /// </summary>
        public static MarkerImpedanceReference NormZReference(Marker m, bool onContour) =>
            m.UseNormalizedImpedance && !m.FreePosition && !onContour
                ? MarkerImpedanceReference.Chart
                : MarkerImpedanceReference.Port;

        // ---- Delta to a reference marker (discussion #52) ---------------

        /// <summary>
        /// The NAME of another marker on the same plot this one reads its difference from — Δfrequency and Δvalue in
        /// this marker's format — or null for none. By name, as a user picks it; renaming the reference follows it,
        /// and a name no marker on the plot has any more turns the delta off without a word.
        /// </summary>
        public string? DeltaTo { get; set; }

        /// <summary>
        /// The marker <see cref="DeltaTo"/> names and its trace, as <see cref="Plot.ResolveMarker"/> found them for one
        /// readout, and the plot's type, which a network trace does not keep. Never saved; null when there is no
        /// reference or it is gone.
        /// </summary>
        public (Trace Trace, Marker Marker, PlotType PlotType)? DeltaReference { get; set; }

        // ---- At another marker's frequency (discussion #125) -------------

        /// <summary>
        /// The id of the marker this one takes its frequency from, or null for none. <see cref="MarkerFollow"/> puts it at
        /// its own trace's nearest sample on every link pass; an id no marker has any more leaves it where it is. A
        /// hand-written <c>.cdd</c> may give the marker's name, which the first pass turns into its id.
        /// </summary>
        public string? FreqFrom { get; set; }

        private string? _followedName;

        /// <summary>The name of the marker this one is following now, for its box's <c>freq=</c> row; null when it follows
        /// none, or the one it names is gone. Never saved.</summary>
        public string? FollowedName { get => FreqFrom is null ? null : _followedName; set => _followedName = value; }

        /// <summary>The user moved this marker themselves: it keeps the place they gave it.</summary>
        public void StopFollowing() => (FreqFrom, _followedName) = (null, null);

        // ---- Display strings (no Trace access needed) -------------------

        public string MarkerString => Name;

        public string FreqString =>
            $"freq={(Freq * FreqUnits.Scale()).ToString($"G{MaximumFractionDigits}")} {FreqUnits.Description()}";

        // ---- Constructors -----------------------------------------------

        /// <summary>
        /// Creates a marker pinned to <paramref name="freq"/> on the given trace.
        /// The trace is used only for initialising MatrixFormat — it is not stored.
        /// </summary>
        public Marker(
            Trace   trace,
            double  freq,
            bool    isMulti,
            bool    isDelta,
            int     index,
            FreqUnit freqUnit = FreqUnit.GHz)
        {
            Index     = index;
            Name      = $"m{index}";
            Freq      = freq;
            IsMulti   = isMulti;
            IsDelta   = isDelta;
            FreqUnits = freqUnit;
            MatrixFormat = trace.IsStabilityCircle ? MatrixFormat.MA
                : trace.YAxis == DependentVarFormat.Db ? MatrixFormat.DB
                : MatrixFormat.MA;
        }

        /// <summary>Copy constructor.</summary>
        /// <remarks>
        /// <b>It carries <see cref="Id"/></b> (brief-ddl-1 R-ddl1-1): a link names its source by id, so a copy that
        /// silently took a new one would orphan every link to the marker it copies. Code that makes a genuinely NEW
        /// marker from an old one (a paste, a duplicated plot or tab) assigns a fresh id itself.
        /// </remarks>
        public Marker(Marker src)
        {
            Id                     = src.Id;
            DeltaTo                = src.DeltaTo;
            FreqFrom               = src.FreqFrom;
            FollowedName           = src.FollowedName;
            Name                   = src.Name;
            Index                  = src.Index;
            Freq                   = src.Freq;
            FreqUnits              = src.FreqUnits;
            MatrixFormat           = src.MatrixFormat;
            MatrixFormatImpedance  = src.MatrixFormatImpedance;
            IsMulti                = src.IsMulti;
            IsDelta                = src.IsDelta;
            InfoBoxPos             = src.InfoBoxPos;
            PositionStatic         = src.PositionStatic;
            FreePosition           = src.FreePosition;
            SnappedToCurve         = src.SnappedToCurve;
            UseNormalizedImpedance = src.UseNormalizedImpedance;
            ImpedanceReference     = src.ImpedanceReference;
            ImpedanceReferenceValue= src.ImpedanceReferenceValue;
            ImpedanceReferencePort = src.ImpedanceReferencePort;
            ReadAdmittance         = src.ReadAdmittance;
            Readouts               = src.Readouts;
            FormatString           = src.FormatString;
            Style                  = src.Style;
            MaximumFractionDigits  = src.MaximumFractionDigits;
            MarkerKind             = src.MarkerKind;
            Function               = src.Function;
            Unavailable            = src.Unavailable;
            ShowInfoBox            = src.ShowInfoBox;
            InfoBoxCard            = src.InfoBoxCard;
            ContourSnapped         = src.ContourSnapped;
            VswrEnabled            = src.VswrEnabled;
            VswrValue              = src.VswrValue;
        }

        // ---- Interaction ------------------------------------------------

        /// <summary>Moves the info-box by a pixel delta in container coordinates.</summary>
        public void TranslateInfoBox(double dx, double dy) =>
            InfoBoxPos = new PlotPoint(InfoBoxPos.X + dx, InfoBoxPos.Y + dy);

        // ---- Format helper (pure, no Trace access) ----------------------

        // Every number goes through PrecisionFormat.Format: concatenating the enum into a .NET format string threw
        // for Engineering ("S4" is not a specifier).
        private string Num(double v) => FormatString.Format(v, MaximumFractionDigits);

        private string Db(double db) =>
            DbFloor.IsAtFloor(db) ? DbFloor.FlooredPrefix + Num(DbFloor.FloorDb) : Num(db);

        public string FormatComplex(Complex c) => Format(c, MatrixFormat);

        /// <summary>
        /// Formats an IMPEDANCE. Reads in rectangular ohms (R+jX) rather than in the marker's
        /// Γ/S-parameter format, because a termination written "133.3∠26.6°" is not the number that
        /// goes into a matching network — and it is the same spelling the marker editor's Impedance
        /// field uses, so the info box and the popup agree. Honours <see cref="MatrixFormatImpedance"/>,
        /// which was carried and copied but never read until this readout existed.
        /// </summary>
        public string FormatImpedanceComplex(Complex c) => Format(c, MatrixFormatImpedance);

        private string Format(Complex c, MatrixFormat format) => format switch
        {
            MatrixFormat.MA => $"{Num(c.Magnitude)}∠{Num(c.Phase * 180 / Math.PI)}°",
            MatrixFormat.DB => $"{Db(DbFloor.Db20(c.Magnitude))} dB ∠{Num(c.Phase * 180 / Math.PI)}°",
            // Inlined from splotRF.ViewModels.ComplexStringHelper.Format.
            // Engineering convention: j precedes the (unsigned) imaginary magnitude, e.g.
            // "50+j5" / "50-j5" (not "50+5j").
            _ => $"{Num(c.Real)}{(c.Imaginary >= 0 ? "+" : "-")}j{Num(Math.Abs(c.Imaginary))}",
        };

        // ---- Equality ---------------------------------------------------

        public override bool Equals(object? obj) => obj is Marker m && m.Id == Id;
        public override int  GetHashCode()        => Id.GetHashCode();
    }
}

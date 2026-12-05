// The Smith Chart tool's document model (docs/design/smith-chart.md §3, §7;
// brief-smith-1-document.md R-smith1-1).
//
// NAMING, decided here to avoid a collision discovered late (R-smith1-1a): the MODEL is
// `SmithDesign`, mirroring `MatchDesign`, and brief 4's Dock document is `SmithChartDocument`,
// mirroring `DataDisplayDocument`. `SmithDocument` is used for NEITHER — it is the obvious name for
// both, and whichever one took it would make the other one's name read as a mistake.
//
// NUMBERS ARE IN BASE SI and carry their display scale nowhere near them: hertz, henries, farads,
// ohms. That is the sweep-unit trap recorded in src/Engine/RESOLVED.md — a mark read without its
// scale once produced a run at 2 Hz that looked entirely normal — and it is worth restating for a
// tool whose inputs are all picohenries and gigahertz. THE ONE DELIBERATE EXCEPTION is electrical
// length, stored in degrees in a field NAMED `…Deg`, on RailTarget's millivolts precedent: the rule
// base SI protects is "a number must not be readable at the wrong scale", and a field whose name
// carries its unit satisfies it. Radians would match the letter and disagree with TLIN's own `E`,
// the schematic, the UI and every textbook, at four conversion sites.
//
// NOTHING HERE DRAWS AND NOTHING HERE EVALUATES. The cascade, the trajectories and the gripper
// inverse are briefs 2 and 3, beside this file; the window is brief 4, above the firewall.

using System.Numerics;
using System.Text.Json;
using CircuitRF.Design.Matching;

namespace CircuitRF.Design.Smith;

// ── the element vocabulary ───────────────────────────────────────────────────

/// <summary>
/// What one element in the cascade IS. <b>The list is closed, and it is closed because every member
/// maps one to one onto a component <c>ComponentTypeRegistry</c> already declares</b> — see
/// <see cref="SmithComponentMap"/>, which is the single place that mapping is written down.
///
/// <para>That is a scope statement rather than a convenience (overview §1g): a new device type would
/// need a factory registration and a golden-reference test, and this tool needs neither. An element
/// that cannot be spelled as an existing component is an element that does not go in — and it is
/// what makes brief 2's engine oracle and brief 7's paste-into-a-real-schematic possible at all.</para>
/// </summary>
public enum SmithElementKind
{
    R,
    L,
    C,

    /// <summary>Series R-L-C in one part (engine <c>SRLC</c>) — a real capacitor with its ESR and
    /// ESL, rather than three components wired together.</summary>
    Srlc,

    /// <summary>Parallel R-L-C in one part (engine <c>PRLC</c>) — a tank.</summary>
    Prlc,

    // ── The six two-element members of the same family (owner, 2026-09-20) ───────────
    // Added to circuitRF's own library in the same round, and therefore admissible here by this
    // enum's own rule: each is a component ComponentTypeRegistry already declares, so nothing new
    // needs a factory registration or a golden-reference test. They are the parts a real bill of
    // materials is made of — a lossy coil, a leaky capacitor, a trap — and entering one as an SRLC
    // with a third value nobody meant puts a number on the chart that has to be read and dismissed.

    /// <summary>Series R + L (engine <c>SRL</c>) — a lossy inductor as one part.</summary>
    Srl,

    /// <summary>Series R + C (engine <c>SRC</c>) — a lossy capacitor, or a series RC damper.</summary>
    Src,

    /// <summary>Series L + C (engine <c>SLC</c>) — the lossless series trap.</summary>
    Slc,

    /// <summary>Parallel R ∥ L (engine <c>PRL</c>) — the shunt form of a lossy coil.</summary>
    Prl,

    /// <summary>Parallel R ∥ C (engine <c>PRC</c>) — a leaky capacitor, or a shunt RC.</summary>
    Prc,

    /// <summary>Parallel L ∥ C (engine <c>PLC</c>) — the lossless tank.</summary>
    Plc,

    /// <summary>A complex impedance, constant over frequency (engine <c>Z_Port</c>, one port). The
    /// frequency independence is the point of it.</summary>
    Z1P,

    /// <summary>A one-port Touchstone file (engine <c>SnP</c>, <c>NumPorts=1</c>).</summary>
    S1P,

    /// <summary>A two-port Touchstone file (engine <c>SnP</c>, <c>NumPorts=2</c>). <b>Series
    /// only</b> — see <see cref="SmithComponentMap.AllowedPlacement"/>.</summary>
    S2P,

    /// <summary>An ideal transmission line in the through path (engine <c>TLIN</c>). Series
    /// only.</summary>
    Tline,

    /// <summary>The same line as a stub with its far end OPEN. Shunt only.</summary>
    StubOpen,

    /// <summary>The same line as a stub with its far end GROUNDED. Shunt only.</summary>
    StubShorted,
}

/// <summary>Where an element sits: in the through path, or from the through path to ground. There
/// are no other placements, no branches and no nesting (§3.2) — that constraint is what makes a
/// per-element trajectory <i>mean</i> something, because a walk across a chart has to be a walk.</summary>
public enum SmithPlacement
{
    Series,
    Shunt,
}

/// <summary>
/// One settable number on an element — what a slider adjusts and what a gripper drag inverts to.
///
/// <para><c>ReferenceFrequency</c> is deliberately absent: a TLIN's F_ref is an editable FIELD on the
/// element's row, not a slider and never a gripper's parameter, because a line whose reference
/// frequency moved under a drag would be a different physical line at every sample (§3.3).</para>
/// </summary>
public enum SmithParameter
{
    /// <summary>No draggable parameter — S1P and S2P, whose value is a file.</summary>
    None,

    R,
    L,
    C,

    /// <summary>A TLIN's characteristic impedance. On a Smith chart it sets WHICH CIRCLE the
    /// rotation happens on, which is why a tool that fixed it at 50 Ω could not draw the most common
    /// move there is (§3.3).</summary>
    Z0,

    /// <summary>A TLIN's electrical length, in DEGREES at its own reference frequency.</summary>
    ElectricalLength,

    /// <summary>The real part of a <see cref="SmithElementKind.Z1P"/>'s impedance.</summary>
    ImpedanceReal,

    /// <summary>The imaginary part of a <see cref="SmithElementKind.Z1P"/>'s impedance.</summary>
    ImpedanceImag,
}

/// <summary>What a slider spans for one parameter. Both ends in the parameter's own base SI unit —
/// or degrees, for <see cref="SmithParameter.ElectricalLength"/>.</summary>
public sealed class SmithSliderRange
{
    public double Min { get; set; }
    public double Max { get; set; }

    public SmithSliderRange() { }
    public SmithSliderRange(double min, double max) { Min = min; Max = max; }
}

/// <summary>
/// Every value any element can carry, in ONE flat record.
///
/// <para><b>Deliberately not a per-kind class hierarchy</b> (R-smith1-1a). The window's slider panel,
/// the <c>.csmith</c> reader and brief 7's paste recognizer all have to ask "does this element have
/// an <c>L</c>?", and a polymorphic answer to that question turns three call sites into nine. Which
/// fields a given kind actually USES is <see cref="SmithComponentMap.Parameters"/>'s answer, in one
/// place, and the unused ones are simply not read.</para>
/// </summary>
public sealed class SmithElementValues
{
    /// <summary>Resistance, OHMS.</summary>
    public double ROhm { get; set; }

    /// <summary>Inductance, HENRIES. A picohenry is <c>1e-12</c>, not <c>1</c>.</summary>
    public double LHenry { get; set; }

    /// <summary>Capacitance, FARADS. A picofarad is <c>1e-12</c>, not <c>1</c>.</summary>
    public double CFarad { get; set; }

    /// <summary>A TLIN's characteristic impedance, OHMS.</summary>
    public double Z0Ohm { get; set; } = 50.0;

    /// <summary>A TLIN's electrical length, DEGREES at <see cref="ReferenceFrequencyHz"/>. The one
    /// named exception to base SI — see this file's header.</summary>
    public double ElectricalLengthDeg { get; set; }

    /// <summary>
    /// The frequency a TLIN's length is quoted at, HERTZ, so that θ(f) = (π/180)·E·f/F_ref.
    ///
    /// <para><b>It does not follow the design frequency.</b> It defaults to it at the moment the
    /// element is placed and stays put: a line that silently re-specified itself whenever the user
    /// retuned the chart would be a different physical line each time, and the load points would
    /// stop meaning anything (§3.3).</para>
    /// </summary>
    public double ReferenceFrequencyHz { get; set; }

    /// <summary>A <see cref="SmithElementKind.Z1P"/>'s impedance, OHMS — a complex constant with no
    /// frequency dependence.</summary>
    public Complex ImpedanceOhm { get; set; }
}

/// <summary>One element of the cascade. Index 0 is nearest the generator (§3.2).</summary>
public sealed class SmithElement
{
    public SmithElementKind Kind { get; set; } = SmithElementKind.C;

    public SmithPlacement Placement { get; set; } = SmithPlacement.Series;

    /// <summary>The instance name — unique within the design, and the name every refusal and every
    /// undo entry says.</summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Whether it contributes. <b>A disabled element is not a deleted one</b>: it draws no
    /// trajectory, contributes nothing, and keeps its values and its place (§3.2). One boolean, and
    /// it is the difference between trying something and losing it.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Which parameter this element's gripper drags. <see cref="SmithParameter.None"/> on
    /// the two file-valued kinds, which have no gripper at all.</summary>
    public SmithParameter ActiveParameter { get; set; } = SmithParameter.None;

    public SmithElementValues Values { get; set; } = new();

    /// <summary>
    /// The Touchstone file, <b>relative to the document</b> — S1P and S2P only, and nothing else
    /// carries one (<see cref="SmithDesign.Refusal"/>).
    ///
    /// <para>This is the opposite choice from the GENERATOR's <see cref="SmithGenerator.SourcePath"/>
    /// and deliberately so: a file element IS its file, the way a `.cdd` trace is its source, while
    /// the generator's import copies values in and keeps the path as provenance only (§3.1).</para>
    /// </summary>
    public string? FileRef { get; set; }

    /// <summary>What each of this element's sliders spans. Absent for a parameter nobody has
    /// re-ranged; the window then picks a range from the value, which is brief 6's business.</summary>
    public IDictionary<SmithParameter, SmithSliderRange> SliderRange { get; }
        = new Dictionary<SmithParameter, SmithSliderRange>();

    /// <summary>
    /// This element's own half of <see cref="SmithDesign.Refusal"/> — the first thing wrong with it,
    /// naming it, or null.
    ///
    /// <para><b>The placement rule is checked GENERALLY, not just for the shunt S2P the brief names.</b>
    /// R-smith1-2's reason — <i>a 2-port with its second port grounded is a different component than
    /// the one the user placed</i> — is exactly as true of a TLIN in shunt and of an open stub in
    /// series, and both of those are documents <c>SmithCascade</c> has no formula for. One rule
    /// reading <see cref="SmithComponentMap.AllowedPlacement"/> closes all three and cannot fall out
    /// of step with the table brief 6 draws from.</para>
    /// </summary>
    public string? Refusal()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "An element has no name — a name is what every refusal, every slider and every "
                 + "undo entry says about it.";

        if (SmithComponentMap.AllowedPlacement(Kind) is { } only && only != Placement)
            return $"'{Name}' is {Kind} in {Placement}, and a {Kind} goes in {only} only — "
                 + (Kind == SmithElementKind.S2P
                        ? "a 2-port with its second port grounded is a different component than the "
                        + "one you placed, and a shunt one-port is what S1P and Z1P are for."
                        : "the stub kinds are the shunt spelling of a line and Tline is the series "
                        + "one.");

        bool wantsFile = SmithComponentMap.UsesFile(Kind);
        if (wantsFile && string.IsNullOrWhiteSpace(FileRef))
            return $"'{Name}' is a {Kind} and names no file — a file element IS its file.";
        if (!wantsFile && !string.IsNullOrWhiteSpace(FileRef))
            return $"'{Name}' is a {Kind} and carries a file reference ('{FileRef}') — only S1P and "
                 + "S2P read a file, and a reference nothing resolves is one nobody would ever be "
                 + "told had gone stale.";

        // R, L and C are non-negative wherever a kind actually USES them. Checking the whole flat
        // Values bag instead would refuse a document over a number the element does not read —
        // SmithElementValues is one record on purpose (R-smith1-1a), and the price of that is that
        // which fields matter is SmithComponentMap's answer rather than the record's own shape.
        foreach (var p in SmithComponentMap.Parameters(Kind))
        {
            double v = p switch
            {
                SmithParameter.R => Values.ROhm,
                SmithParameter.L => Values.LHenry,
                SmithParameter.C => Values.CFarad,
                _                => 0.0,
            };

            if (p is SmithParameter.R or SmithParameter.L or SmithParameter.C && !(v >= 0))
                return $"'{Name}' has {p} = {SmithDesign.FmtOf(p, v)} — a negative or undefined "
                     + $"{(p == SmithParameter.R ? "resistance" : p == SmithParameter.L ? "inductance" : "capacitance")} "
                     + "is not a component anyone can build, and the trajectory it would draw is a "
                     + "true picture of a nonsensical question.";
        }

        if (SmithComponentMap.IsLine(Kind))
        {
            if (!(Values.Z0Ohm > 0))
                return $"'{Name}' has Z0 = {SmithDesign.FmtOhm(Values.Z0Ohm)} — a line's "
                     + "characteristic impedance is what sets which circle the rotation happens on, "
                     + "so it has to be positive.";

            if (!(Values.ElectricalLengthDeg >= 0))
                return $"'{Name}' has an electrical length of "
                     + $"{SmithDesign.FmtOf(SmithParameter.ElectricalLength, Values.ElectricalLengthDeg)} — a line has a non-negative "
                     + "length, and a negative one is a shorter line pointing the other way.";

            if (!(Values.ReferenceFrequencyHz > 0))
                return $"'{Name}' quotes its electrical length at "
                     + $"{SmithDesign.FmtHz(Values.ReferenceFrequencyHz)} — the length scales as "
                     + "f/F_ref, so F_ref has to be a positive frequency.";
        }

        return null;
    }
}

// ── the generator ────────────────────────────────────────────────────────────

/// <summary>One row of the generator table: a frequency and a complex impedance (§3.1).</summary>
public sealed class SmithGeneratorRow
{
    /// <summary>HERTZ.</summary>
    public double FrequencyHz { get; set; }

    /// <summary>OHMS.</summary>
    public double ResistanceOhm { get; set; }

    /// <summary>OHMS.</summary>
    public double ReactanceOhm { get; set; }

    public SmithGeneratorRow() { }

    public SmithGeneratorRow(double frequencyHz, double resistanceOhm, double reactanceOhm)
    {
        FrequencyHz   = frequencyHz;
        ResistanceOhm = resistanceOhm;
        ReactanceOhm  = reactanceOhm;
    }

    /// <summary>The row as an impedance.</summary>
    public Complex Impedance => new(ResistanceOhm, ReactanceOhm);
}

/// <summary>
/// The generator — <b>an impedance and nothing else</b> (§3.1). No available power, no dBm: every
/// quantity in this tool is a linear immittance, and a "gain" readout would be inventing a quantity
/// the model does not have.
/// </summary>
public sealed class SmithGenerator
{
    /// <summary>At least one row, sorted by frequency, frequencies unique. A single row is the
    /// ordinary case ("50 Ω at 2 GHz"); a table is what makes the per-frequency load points
    /// interesting.</summary>
    public IList<SmithGeneratorRow> Rows { get; } = new List<SmithGeneratorRow>();

    /// <summary>
    /// Where the rows were imported from, <b>for display and for a Re-import button — provenance
    /// only, and nothing resolves it at load</b> (§3.1, R-smith1-7).
    ///
    /// <para>The import copies the VALUES in, so a `.csmith` is portable on its own and an archived
    /// or moved workspace cannot break it. This is the opposite of both
    /// <see cref="SmithElement.FileRef"/> and the overlays, and deliberately: an overlay is
    /// reference material the user is comparing against, while the generator is part of the design,
    /// and a design that stops opening because a file moved is a design that was never
    /// portable.</para>
    /// </summary>
    public string? SourcePath { get; set; }

    /// <summary>
    /// Negate every row's reactance, in place.
    ///
    /// <para><b>A one-shot edit, never a persistent flag</b> (§3.1). A flag would mean the number in
    /// the table and the number the tool uses disagree, and there is no way to display that which
    /// does not eventually mislead someone. Brief 4 makes it an undo entry; here it is a method and
    /// applying it twice is the identity.</para>
    /// </summary>
    public void Conjugate()
    {
        foreach (var row in Rows) row.ReactanceOhm = -row.ReactanceOhm;
    }

    /// <summary>The table's span, or null when there are no rows. Rows are sorted, so this is the
    /// first and the last — and it is what a design-frequency refusal names.</summary>
    public (double StartHz, double StopHz)? Span
        => Rows.Count == 0 ? null : (Rows[0].FrequencyHz, Rows[^1].FrequencyHz);

    /// <summary>
    /// The generator's own half of <see cref="SmithDesign.Refusal"/>: at least one row, sorted, and
    /// frequencies unique.
    ///
    /// <para><b>A duplicate frequency is a refusal naming the frequency, never a silent
    /// last-wins</b> (§3.1). Two rows at one frequency are two different answers to the question the
    /// interpolator asks, and picking either of them quietly is how a design comes to be tuned
    /// against a number nobody typed.</para>
    /// </summary>
    public string? Refusal()
    {
        if (Rows.Count == 0)
            return "The generator table is empty — this tool starts from an impedance, so it needs "
                 + "at least one row of one.";

        for (int i = 1; i < Rows.Count; i++)
        {
            double previousHz = Rows[i - 1].FrequencyHz;
            double thisHz     = Rows[i].FrequencyHz;

            if (thisHz == previousHz)
                return $"The generator table has two rows at {SmithDesign.FmtHz(thisHz)} — one "
                     + "frequency is one impedance, and two answers there is not something this "
                     + "tool may pick between on its own.";

            if (thisHz < previousHz)
                return $"The generator table is out of order: {SmithDesign.FmtHz(thisHz)} follows "
                     + $"{SmithDesign.FmtHz(previousHz)}. Rows are sorted by frequency, which is "
                     + "what makes the span an interpolator can be asked about.";
        }

        return null;
    }
}

// ── the chart, the sweep, the arcs, the view ─────────────────────────────────

/// <summary>The Γ extents the chart opens on, or null for "fit". In Γ, which is dimensionless — the
/// ordinary Smith square is (−1,−1)…(1,1).</summary>
public sealed class SmithWindow
{
    public double MinX { get; set; } = -1.0;
    public double MinY { get; set; } = -1.0;
    public double MaxX { get; set; } =  1.0;
    public double MaxY { get; set; } =  1.0;
}

/// <summary>What the chart is, and what is drawn on it.</summary>
public sealed class SmithChartSettings
{
    /// <summary>
    /// <b>A single, real, document-wide reference impedance</b> (§3.4, owner decision), default
    /// 50 Ω. Γ = (Z − Z₀)/(Z + Z₀), the grid is the ordinary fixed Smith grid, and every overlay is
    /// renormalized to this on the way in.
    ///
    /// <para>A generator-referenced, moving normalization was considered and rejected: it makes the
    /// grid's meaning change under the user's hands whenever the generator or the design frequency
    /// is edited. What it would have bought is bought instead by the conjugate-match TARGET glyphs
    /// (<see cref="ShowTargets"/>), at none of that cost.</para>
    /// </summary>
    public double Z0Ohm { get; set; } = 50.0;

    /// <summary>Where the chart is scrolled and zoomed to, or null for "fit".</summary>
    public SmithWindow? Window { get; set; }

    public bool ShowGrippers { get; set; } = true;

    /// <summary>The faint, un-selectable conjugate-match glyphs at Γ(conj(Z_gen(f))) — one per
    /// generator-table row. Landing a frequency's load point on its target IS the conjugate
    /// match (§3.4).</summary>
    public bool ShowTargets { get; set; } = true;

    /// <summary>The per-frequency load-point label boxes.</summary>
    public bool ShowLabels { get; set; } = true;

    /// <summary>
    /// The <b>admittance grid</b> — the constant-g/constant-b family mirrored from the impedance one
    /// and drawn in a faded red (owner instruction, 2026-09-19). <b>Off by default.</b>
    /// </summary>
    /// <remarks>
    /// It is a <c>Plot</c> setting (<c>Plot.ShowSmithAdmittanceGrid</c>) and is carried here so a
    /// <c>.csmith</c> reopens with it, exactly as a <c>.cdd</c> does. The toggle is the chart's own
    /// context menu, which is generic: every Smith chart in circuitRF has it, and this document is
    /// one of them rather than a second implementation of one. <b>It is a view of <see cref="Look"/></b>
    /// now — on is a Y grid drawn — and the file keeps writing it, which is how ZY is stored.
    /// </remarks>
    public bool ShowAdmittanceGrid
    {
        get => Look.Grid != SmithGridFamily.Z;
        set => Look = Look.WithAdmittanceGrid(value);
    }

    /// <summary>
    /// How the chart is drawn — grid and density, rim rings, rulers, outer |Γ| (§5.4a). The same record
    /// a Data Display Smith plot carries; <c>SmithPlotBuilder.Fill</c> copies it onto the plot.
    /// </summary>
    public SmithChartLook Look { get; set; } = SmithChartLook.Default;

    /// <summary>
    /// The λ rays: for each line and stub, rays from the centre through the two ends of its curve and
    /// its electrical length in wavelengths, boxed (§5.4a). <b>Off by default.</b>
    /// </summary>
    public bool ShowLambdaRays { get; set; }

    /// <summary>The impedance callout at each node of the cascade (<c>SmithNodeCallouts</c> in the
    /// render layer). <b>Off by default</b>, and stored only when on, so a document written before
    /// callouts existed opens and re-saves unchanged.</summary>
    public SmithNodeCallout Callouts { get; set; }

    /// <summary>Callouts in ohms and siemens rather than normalised to <see cref="Z0Ohm"/>.</summary>
    public bool CalloutsInOhms { get; set; }
}

/// <summary>What a node callout says: nothing, the impedance, or the impedance and the admittance.</summary>
public enum SmithNodeCallout { Off, Z, ZAndY }

/// <summary>The constant-Q arc pair (§4.4). <c>Q</c> is |x|/r on the drawn samples.</summary>
/// <summary>
/// The ladder a discrete-value Smith design snaps L and C onto — see
/// <see cref="SmithDesign.DiscreteSeries"/>. A file names a member by its name.
/// </summary>
public enum SmithDiscreteSeries
{
    /// <summary>The user's own preferences ladder (<c>SmithPreferredValues</c>'s shipped E12 until
    /// edited).</summary>
    Preferred,
    E6,
    E12,
    E24,
    E48,
    E96,
}

public sealed class SmithConstantQ
{
    public bool   Enabled { get; set; }
    public double Q       { get; set; } = 1.0;
}

/// <summary>Where the window was left. Nothing here changes what the design MEANS — it is the
/// `.cdd`'s own convention, and a document opened on another machine simply opens where it was
/// saved.</summary>
public sealed class SmithView
{
    /// <summary>The chart / network splitter, as a fraction of the window.</summary>
    public double SplitterMain { get; set; } = 0.65;

    /// <summary>
    /// The generator panel's share of the top region — <b>the chart takes the rest</b>.
    /// </summary>
    /// <remarks>
    /// <b>This is the number the panel's width actually comes from, and the AXAML's is not</b> (owner
    /// instruction, 2026-09-19, twice). <c>SmithChartView.ApplySplitFractions</c> writes both column
    /// definitions from this on every load, so the <c>ColumnDefinition</c>'s own <c>Width</c> is the
    /// value the designer sees and nothing a user ever does — the first round's narrowing was set
    /// there, took effect on no document at all, and was reported again as "further reduce it".
    ///
    /// <para>The default is small on purpose: the space it gives back is the chart's, and the chart
    /// is where the marker info boxes are parked. What made that affordable is that three things
    /// left the column — the Design f row (the generator table's median now), the whole Swept band
    /// card (the table's own span now), and the two full-width generator buttons (square toolbar
    /// buttons on the header row). The column's own <c>MinWidth</c> is what stops the three table
    /// cells clipping on a narrow window, and a document that stored its own fraction keeps it: a
    /// splitter position is the user's.</para>
    /// </remarks>
    public double SplitterSide { get; set; } = 0.08;

    public double NetworkScrollX { get; set; }
    public double NetworkScrollY { get; set; }
    public double NetworkZoom    { get; set; } = 1.0;

    /// <summary>
    /// Draw the network right-to-left, so the generator sits on the RIGHT (owner instruction, §5.5).
    ///
    /// <para><b>It is a flag and a sign, not geometry work</b> (overview §1c): brief 6 negates the
    /// direction the projection's x-cursor advances and sets <c>MirrorX</c> on each component, which
    /// <c>SchematicGeometry.LocalToWorld</c> already honours for pin coordinates as well as for the
    /// glyph. It is view-only and changes no value in this document.</para>
    /// </summary>
    public bool MirrorNetwork { get; set; }
}

// ── overlays and markers ─────────────────────────────────────────────────────

/// <summary>Where a LEGACY overlay's data comes from — see <see cref="SmithOverlayRef"/>.</summary>
public enum SmithOverlaySource
{
    /// <summary>A Touchstone file, by a path RELATIVE TO THE DOCUMENT — the `.cdd` convention, and
    /// the one that survives an archived or moved workspace.</summary>
    TouchstoneFile,

    /// <summary>A cube in an open <c>DataSet</c>, referenced the way a Data Display trace card
    /// references one.</summary>
    Cube,
}

/// <summary>
/// <b>A brief-8 overlay row, read from an older `.csmith` and never written to a new one</b> — the
/// shape the file used before overlays became ordinary Data Display trace configs
/// (<c>brief-smith-12-overlays-via-the-inspector.md</c> <c>R-smith12-4c</c>).
/// </summary>
/// <remarks>
/// <b>It could not hold what a trace card authors.</b> Seven properties, against the card's thirty:
/// no line width or type, no marker glyph, size or colour, no complex Z₀, no matrix format or
/// precision, no cube name or slice, no expression, no <i>plot versus</i> X spec, no markers of its
/// own. Storing seven of thirty and silently dropping the rest is worse than the panel it belonged
/// to was, which is why <see cref="SmithDesign.Overlays"/> now carries the card's own config.
///
/// <para><b>Rows in this shape MIGRATE on read and the block is dropped on write.</b> Nothing
/// shipped carries an overlay, so this is cheap insurance rather than a feature — and the
/// alternative is a user's own `.csmith` quietly losing its reference data. The mapping lives where
/// <c>TraceConfig</c> is visible, which is not this project.</para>
/// </remarks>
public sealed class SmithOverlayRef
{
    public SmithOverlaySource SourceKind { get; set; } = SmithOverlaySource.TouchstoneFile;

    /// <summary>The relative path, or the cube reference.</summary>
    public string Source { get; set; } = "";

    /// <summary>A raw S-parameter (<c>S11</c>, <c>S22</c>, …) or a virtual Z/Y spelling. Empty when
    /// <see cref="Derived"/> carries the answer instead.</summary>
    public string Quantity { get; set; } = "";

    /// <summary>A <c>DerivedParameters</c> member name — <c>SourceStabilityCircle</c> and
    /// <c>LoadStabilityCircle</c> are the two this tool was asked for by name. <c>None</c> means the
    /// raw <see cref="Quantity"/>.</summary>
    public string Derived { get; set; } = "None";

    /// <summary>Renormalize to <see cref="SmithChartSettings.Z0Ohm"/> on the way in (§3.4). True for
    /// everything the chart draws; false is a deliberate "show me the file's own numbers".</summary>
    public bool Renormalize { get; set; } = true;

    public bool Visible { get; set; } = true;

    /// <summary>Excluded from the chart's autoscale unless this says otherwise (§5.7).</summary>
    public bool IncludeInAutoscale { get; set; }

    /// <summary><c>#rrggbb</c>, or null for the palette's next colour.</summary>
    public string? ColorHex { get; set; }

    public bool Dashed { get; set; }
}

/// <summary>
/// One marker on the chart.
///
/// <para><b>This is the Data Display's own <c>MarkerConfig</c> shape, field for field and default for
/// default</b> (§7). It is a separate type only because <c>MarkerConfig</c> lives in
/// <c>src/Render</c>, which this project is below — so the four enums are held as their own member
/// NAMES, which is exactly what a `.cdd` writes for them under
/// <c>JsonStringEnumConverter</c>. The bytes a `.csmith` puts on disk for a marker are therefore the
/// bytes a `.cdd` puts on disk for the same marker, and brief 8's mapping is one
/// <c>Enum.Parse</c> per field rather than a translation.</para>
///
/// <para><b>A marker is a reading somebody took, and a reading is worth keeping</b> — the same
/// reason <c>RailMarker</c> exists.</para>
/// </summary>
public sealed class SmithMarker
{
    /// <summary>
    /// <b>Which curve this marker is a reading ON</b> — the trace's LABEL, which is an element's
    /// name for a trajectory, <c>load</c> for the load points, or an overlay's file and quantity.
    ///
    /// <para>The one field <c>MarkerConfig</c> does not have, and it is not an invention: a `.cdd`
    /// nests its markers under their trace, so the association is that file's own structure. A
    /// `.csmith` has no trace list to nest them in — every trace on this chart is DERIVED and is
    /// rebuilt from the design on each edit — so the association has to be written down, and it is
    /// written as the label rather than as an index because an index moves when an element is
    /// deleted and a marker that silently jumped to the next curve would be a reading reported
    /// against the wrong thing. Empty means the first curve on the chart.</para>
    /// </summary>
    public string TraceName { get; set; } = "";

    public string Name  { get; set; } = "m0";
    public int    Index { get; set; }

    /// <summary>The marker's frequency, in the unit <see cref="FreqUnits"/> names — the Data
    /// Display's own convention for <c>Marker.Freq</c>, kept verbatim rather than converted, because
    /// a converted copy would be a second spelling of one number.</summary>
    public double Freq { get; set; }

    /// <summary>A <c>FreqUnit</c> member name.</summary>
    public string FreqUnits { get; set; } = "GHz";

    /// <summary>A <c>MatrixFormat</c> member name — how the Γ/S value is spelled.</summary>
    public string MatrixFormat { get; set; } = "MA";

    /// <summary>A <c>MatrixFormat</c> member name — how the IMPEDANCE row is spelled, independently
    /// of <see cref="MatrixFormat"/>.</summary>
    public string MatrixFormatImpedance { get; set; } = "RI";

    /// <summary>A <c>MarkerStyle</c> member name.</summary>
    public string Style { get; set; } = "Medium";

    public bool UseNormalizedImpedance { get; set; } = true;
    public int  MaximumFractionDigits  { get; set; } = 4;

    /// <summary>Info-box position in logical pixels relative to the plot container.</summary>
    public double InfoBoxX { get; set; }
    public double InfoBoxY { get; set; }

    public bool IsMulti { get; set; }
    public bool IsDelta { get; set; }

    public float PositionStaticX { get; set; }
    public float PositionStaticY { get; set; }

    /// <summary>A freely-placed marker — its position IS <see cref="PositionStaticX"/>/
    /// <see cref="PositionStaticY"/> rather than a point on the trace it is stored against
    /// (<c>Marker.FreePosition</c>). Every marker this tool places is one.</summary>
    public bool FreePosition { get; set; }

    /// <summary>A free marker a shift-drag has landed ON a curve (<c>Marker.SnappedToCurve</c>) —
    /// which is what makes it draw as a triangle rather than as a ring. Absent is floating, which is
    /// what a marker stored before the two glyphs existed was.</summary>
    public bool SnappedToCurve { get; set; }

    /// <summary>A <c>MarkerKind</c> member name.</summary>
    public string MarkerKind { get; set; } = "Polyline";

    public bool   ShowInfoBox    { get; set; } = true;
    public bool   ContourSnapped { get; set; }

    /// <summary>The constant-VSWR circle about this marker. <b>Not centred on the marker</b> unless
    /// the marker is at Γ = 0 — the correction <c>vswr-locus-gamma-plane.md</c> records, repeated
    /// here because this tool invites the same mistake.</summary>
    public bool   VswrEnabled { get; set; }
    public double VswrValue   { get; set; } = 2.0;

    // Issue #100: what the impedance row is read against and the extra reflection rows — Marker's
    // ImpedanceReference (a member name), ImpedanceReferenceValue ("75", "57+j19"), ReadAdmittance and Readouts.
    // Null and false are the defaults, and are not written.
    public string? ImpedanceReference      { get; set; }
    public string? ImpedanceReferenceValue { get; set; }
    public bool    ReadAdmittance          { get; set; }
    public string? Readouts                { get; set; }
}

// ── the document ─────────────────────────────────────────────────────────────

/// <summary>
/// A `.csmith` — a generator impedance and an ordered cascade of two-pin elements, plus what the
/// chart is normalized to and what is drawn on it.
///
/// <para><b>Nothing here evaluates anything.</b> <c>SmithCascade</c> (brief 2) takes one of these and
/// returns impedances; this type is the document and its well-formedness.</para>
/// </summary>
public sealed class SmithDesign
{
    public string Name { get; set; } = "";

    public SmithChartSettings Chart     { get; set; } = new();
    public SmithGenerator     Generator { get; set; } = new();

    /// <summary>The cascade, index 0 nearest the generator.</summary>
    public IList<SmithElement> Elements { get; } = new List<SmithElement>();

    public SmithConstantQ ConstantQ { get; set; } = new();

    /// <summary>
    /// Restrict every inductance and capacitance in the cascade to a ladder of buyable values
    /// (<see cref="SmithPreferredValues"/>; §5.6a). <b>Off by default.</b>
    /// </summary>
    /// <remarks>
    /// <b>It constrains what an EDIT produces, and it is not a lens over the numbers.</b> A design
    /// with this on holds ladder values, full stop — the file, the chart, the readout and brief 7's
    /// copy into a real schematic all see the same number, and turning the toggle back off leaves
    /// them exactly where they are. The alternative, storing a continuous value and drawing a
    /// snapped one, would make the picture and the document disagree about what the circuit is, and
    /// the disagreement would only surface in whatever read the file next.
    ///
    /// <para><b>The ladder itself is NOT in this document</b>, deliberately. It is what a user's
    /// parts drawer holds rather than what this design is, so it is per-user state that every
    /// `.csmith` they open is measured against — see the editor in <c>src/Ui/Smith</c>, and
    /// <see cref="SmithPreferredValues.ShippedCapacitorsFarad"/> for what ships. A `.csmith` that
    /// carried its own copy would open on someone else's machine snapping to a ladder they never
    /// chose, and there would be no way to tell it from their own.</para>
    /// </remarks>
    public bool SnapToPreferredValues { get; set; }

    /// <summary>
    /// Which ladder <see cref="SnapToPreferredValues"/> snaps onto: the user's preferences ladder (the
    /// default), or an IEC 60063 series — the same choice a tune line's <c>discrete=</c> offers.
    /// </summary>
    /// <remarks>
    /// <b>Unlike the preferences ladder, an E series IS in the document</b>: it is a published
    /// standard rather than somebody's parts drawer, so <c>E24</c> means the same rungs on every
    /// machine the `.csmith` is opened on.
    /// </remarks>
    public SmithDiscreteSeries DiscreteSeries { get; set; } = SmithDiscreteSeries.Preferred;

    // ── the design frequency, DERIVED (owner instruction, 2026-09-19) ────────

    /// <summary>
    /// What the trajectories are drawn at, what the sliders' reactances are computed at, and what
    /// the readout strip reports — <b>the generator row NEAREST the table's median frequency, and
    /// never a stored field</b>.
    /// </summary>
    /// <remarks>
    /// <b>It used to be a number of its own, typed into the panel and written into the file, and
    /// that is exactly one number too many.</b> The table is the set of frequencies the design is
    /// about; a second frequency beside it could be anywhere, had to be checked against the table's
    /// span on every edit, turned a field red when it was not, and refused the whole document when
    /// it was saved that way. A row of the table is inside the span by construction, so the rule,
    /// the red field and the refusal all go with it.
    ///
    /// <para><b>It is always a ROW</b> (owner instruction, 2026-09-19), which the first version was
    /// not: an even-count table averaged its two middle rows, so a two-row {1.8, 2.2} GHz design was
    /// drawn at 2.0 GHz — a frequency the table does not contain, whose Z_gen is interpolated, and
    /// whose load point is not one of the drawn ones. Snapping to a row makes the design frequency's
    /// load point one of the labelled load points, which is what makes the picture readable.</para>
    ///
    /// <para><b><see cref="DesignFrequencyOverrideHz"/> is the one way past it</b> and it exists for
    /// <c>circuitrf smith --at</c>, which asks what this document does at a frequency the table
    /// merely spans. It is a transient of a run: nothing writes it to a `.csmith`, and no window
    /// sets it.</para>
    /// </remarks>
    public double DesignFrequencyHz => DesignFrequencyOverrideHz ?? MedianGeneratorFrequencyHz;

    /// <summary>
    /// A one-shot replacement for <see cref="DesignFrequencyHz"/> — <c>circuitrf smith --at</c>'s,
    /// and nothing else's. Never serialized.
    /// </summary>
    /// <remarks>
    /// It is the only design frequency <see cref="Refusal"/> still has anything to say about: a
    /// caller may ask about a frequency the table spans, and may not ask about one outside it,
    /// because Z_gen is interpolated between rows and never extrapolated past them (§3.6).
    /// </remarks>
    public double? DesignFrequencyOverrideHz { get; set; }

    /// <summary>
    /// The generator row nearest the table's median frequency, or 0 for an empty table (which is
    /// <see cref="SmithGenerator.Refusal"/>'s own case and is reported there).
    /// </summary>
    /// <remarks>
    /// The rows are kept sorted — <see cref="SmithGenerator.Refusal"/> says so and every surface
    /// that edits the table re-sorts it — so this is an index rather than a sort, and it reads the
    /// table exactly as <see cref="SmithGenerator.Span"/> does.
    ///
    /// <para><b>Why the rule collapses to one index.</b> An odd table's median IS its middle row, at
    /// <c>n/2</c>. An even table's median is the midpoint of rows <c>n/2 - 1</c> and <c>n/2</c>: no
    /// other row can be nearer to it, because every other row lies outside the interval those two
    /// bracket — so the nearest row is always one of that pair, and the two are exactly equidistant.
    /// The owner's tie rule is the UPPER of them, which is <c>n/2</c> again.</para>
    ///
    /// <para><b>Indexed rather than computed, and that is not a shortcut.</b> Evaluating
    /// <c>0.5·(a + b)</c> and then comparing distances would decide that exact tie on whichever side
    /// double rounding happened to fall — the same table could take either row depending on the
    /// magnitude of its own frequencies, with nothing to see. The index is the rule, stated
    /// exactly.</para>
    /// </remarks>
    public double MedianGeneratorFrequencyHz
    {
        get
        {
            int n = Generator.Rows.Count;
            return n == 0 ? 0.0 : Generator.Rows[n / 2].FrequencyHz;
        }
    }

    /// <summary>
    /// The reference material drawn under the work — <b>one Data Display <c>TraceConfig</c> per
    /// overlay, as opaque JSON</b> (<c>R-smith12-4b</c>).
    /// </summary>
    /// <remarks>
    /// <b>Opaque on purpose, and this is the one place in the document that is.</b>
    /// <see cref="SmithMarker"/> is a hand-written mirror of the Data Display's <c>MarkerConfig</c>,
    /// field for field, because that type lives in <c>src/Render</c> and this project is below it —
    /// and that works because a marker's shape is settled. <c>TraceConfig</c>'s is not: it pulls in
    /// five more config types and it GROWS whenever the Data Display gains a per-trace setting, and
    /// a mirror would fall out of step in silence. The symptom would be a setting that survives in a
    /// `.cdd` and vanishes from a `.csmith`.
    ///
    /// <para>So the `.csmith` still contains ordinary readable JSON — the same keys a `.cdd` writes
    /// for the same trace — and what it no longer does is give that JSON a type in a project that
    /// must not know about traces. <c>src/Ui</c> and <c>src/Cli</c> read and write it with the
    /// <b>same</b> <c>JsonSerializerOptions</c> the `.cdd` uses, so there is one spelling.</para>
    /// </remarks>
    public IList<JsonElement> Overlays { get; } = new List<JsonElement>();

    /// <summary>
    /// Overlay rows read from a `.csmith` written before <see cref="Overlays"/> carried trace
    /// configs. <b>Populated by the reader, migrated by the caller, and never written.</b>
    /// </summary>
    /// <remarks>
    /// The migration needs <c>TraceConfig</c>, which this project cannot see, so it cannot happen in
    /// the reader — see <see cref="SmithOverlayRef"/>. A caller that does not migrate simply draws
    /// no overlays and writes none; a caller that does migrates once, and the next write is in the
    /// new shape.
    /// </remarks>
    public IList<SmithOverlayRef> LegacyOverlays { get; } = new List<SmithOverlayRef>();

    public IList<SmithMarker>     Markers  { get; } = new List<SmithMarker>();

    public SmithView View { get; set; } = new();

    /// <summary>
    /// <b>The first thing wrong with this document, as a sentence naming the offending object, or
    /// null.</b> <c>RailDocument.Refusal</c>'s pattern, and <see cref="SmithDesignIo.Serialize"/>
    /// throws on it rather than writing: §7 — <i>a document that cannot be read back is a document
    /// that was never written</i>, and the alternative is a file on the user's disk whose only
    /// symptom is that it refuses to open next week.
    ///
    /// <para><b>Order is not arbitrary.</b> The generator table is checked first because the design
    /// frequency's rule is stated against its span, and an element's rules are checked in cascade
    /// order so that the first refusal names the first element a reader would reach.</para>
    /// </summary>
    public string? Refusal()
    {
        if (Generator.Refusal() is { } g) return g;

        // THE DESIGN FREQUENCY ITSELF CANNOT BE WRONG ANY MORE — it is the table's own median (see
        // DesignFrequencyHz), which is inside the span by construction. What can still be wrong is
        // an OVERRIDE somebody asked for: Z_gen is INTERPOLATED and never extrapolated (§3.6). One
        // row is the stated exception: one row means one impedance, flat, and every frequency is
        // legal against it.
        if (DesignFrequencyOverrideHz is { } at && Generator.Rows.Count > 1)
        {
            var (startHz, stopHz) = Generator.Span!.Value;
            if (!(at >= startHz && at <= stopHz))
                return $"The design frequency {FmtHz(at)} is outside the "
                     + $"generator table's span {FmtHz(startHz)} to {FmtHz(stopHz)} — the "
                     + "generator impedance is interpolated between rows, never extrapolated past "
                     + "them.";
        }

        // CASE-INSENSITIVELY, which is the same rule the two surfaces that MAKE names already use:
        // SmithElementFactory.NextName will not hand out a name that differs from an existing one
        // only in case, and the strip's rename field refuses one. Comparing ordinally here left the
        // document accepting a pair those two would never produce — and brief 7 copies these names
        // out as schematic instance names, where 'L1' and 'l1' are one part.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in Elements)
        {
            if (e.Refusal() is { } r) return r;

            if (!seen.Add(e.Name))
                return $"Two elements are both called '{e.Name}' — an element name is what every "
                     + "refusal, every slider and every undo entry says, so it has to name one of "
                     + "them.";
        }

        if (ConstantQ.Enabled && !(double.IsFinite(ConstantQ.Q) && ConstantQ.Q > 0))
            return $"The constant-Q arcs are on at Q = {Fmt(ConstantQ.Q)}; Q is |x|/r and has to be "
                 + "a finite positive number.";

        return null;
    }

    /// <summary>
    /// The house number spelling for a refusal: enough digits to identify the value the user typed,
    /// and <b>never scientific notation for an ordinary one</b>.
    /// </summary>
    /// <remarks>
    /// <b>This used to be <c>"G6"</c>, which is the one format that cannot keep that promise</b>
    /// (R-smith11-4). .NET's <c>G</c> switches to exponential the moment the decimal exponent
    /// reaches the precision, so every frequency in this tool crossed over: a user who typed
    /// <c>2.9 GHz</c> was refused with <i>"the design frequency 2.9E+09 Hz is outside …"</i>, and a
    /// drag that pinned an inductor reported <c>1.97E-09 H</c>. It is the same defect
    /// <see cref="MatchValueFormat.Significant"/>'s own remarks record from the Match Designer's
    /// value grid, one project along, so the fix is to call that rather than to write a third
    /// spelling of it.
    ///
    /// <para>Use this one only for a <b>dimensionless</b> number or for degrees — a ratio, an angle,
    /// a point count. Anything carrying an SI unit goes through <see cref="FmtHz"/>,
    /// <see cref="FmtOhm"/> or <see cref="FmtOf"/>, which pick the prefix as well, so the refusal
    /// says <c>2.9 GHz</c> exactly as the field the user typed it into does.</para>
    /// </remarks>
    internal static string Fmt(double v) => MatchValueFormat.Significant(v, 6);

    /// <summary>A frequency, with its own prefix — <c>2.45 GHz</c>, never <c>2.45E+09 Hz</c>.</summary>
    internal static string FmtHz(double hz)
        => MatchValueFormat.FormatWithUnit(hz, MatchQuantity.Frequency, MatchValueFormat.AutoUnit, 6);

    /// <summary>An impedance, with its unit.</summary>
    internal static string FmtOhm(double ohm)
        => MatchValueFormat.FormatWithUnit(ohm, MatchQuantity.Resistance, MatchValueFormat.AutoUnit, 6);

    /// <summary>
    /// One settable parameter's value with its own unit — <c>1.97 nH</c>, <c>2.98 pF</c>,
    /// <c>50 Ω</c>, <c>45°</c>.
    /// </summary>
    /// <remarks>
    /// <b>The degree case is why this takes the parameter rather than a <see cref="MatchQuantity"/>.</b>
    /// An electrical length is the one value in this document that is not base SI (see this file's
    /// header), it has no SI ladder, and putting it through one would offer to call 45° "45 m°".
    /// </remarks>
    internal static string FmtOf(SmithParameter p, double v) => p switch
    {
        SmithParameter.L => MatchValueFormat.FormatWithUnit(v, MatchQuantity.Inductance,  MatchValueFormat.AutoUnit, 6),
        SmithParameter.C => MatchValueFormat.FormatWithUnit(v, MatchQuantity.Capacitance, MatchValueFormat.AutoUnit, 6),
        SmithParameter.R or SmithParameter.Z0
            or SmithParameter.ImpedanceReal or SmithParameter.ImpedanceImag => FmtOhm(v),
        SmithParameter.ElectricalLength => Fmt(v) + "°",
        _                               => Fmt(v),
    };
}

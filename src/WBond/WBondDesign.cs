namespace CircuitRF.WBond;

/// <summary>
/// A point in 3D space, in integer nanometres (DBU), z measured from the ground plane.
/// Integer storage is what makes unit switching lossless (<see cref="WBondUnits"/>).
/// </summary>
public readonly record struct Point3(long X, long Y, long Z)
{
    public static Point3 FromMetres(double x, double y, double z) =>
        new(WBondUnits.FromMetres(x), WBondUnits.FromMetres(y), WBondUnits.FromMetres(z));

    /// <summary>Convenience for authoring and tests: a point in mils.</summary>
    public static Point3 Mils(double x, double y, double z) => new(
        WBondUnits.ToNm(x, WBondUnit.Mil),
        WBondUnits.ToNm(y, WBondUnit.Mil),
        WBondUnits.ToNm(z, WBondUnit.Mil));
}

/// <summary>
/// A wire's cross-section in a 3D model (brief-em3d-4 R-em3d4-1a, em-3d.md §6.6). <b>Kernel W never
/// reads it</b> — it models every wire as a filament with a radius.
/// </summary>
public enum WireCrossSection
{
    /// <summary>The default: a flat-topped, flat-bottomed hexagon with the round wire's perimeter,
    /// so a foot lands on its pad face to face.</summary>
    Hexagon,

    /// <summary>A circle of the wire's diameter.</summary>
    Round,
}

/// <summary>
/// How one END of a wire is bonded (brief-em3d-4 R-em3d4-1a, em-3d.md §6.6). A wedge end has a foot
/// lying on its pad; a ball end lands vertically on a flattened ball. <b>Kernel W never reads it</b>.
/// </summary>
public enum BondStyle
{
    /// <summary>The default, and the dominant case.</summary>
    Wedge,

    Ball,
}

/// <summary>
/// One bond wire: a polyline of at least two points, with a diameter and a metal.
///
/// <para><b><see cref="Points"/> is the truth, and now the ONLY truth (D1 / WB2).</b> A wire is
/// always a 3D polyline — that is what the solver consumes and what <c>.wBond</c> stores. Nothing
/// records which shape a wire was generated from: loop profiles, the ball/wedge designation and the
/// binding between them were removed on 2026-08-18 (see <see cref="LoopShape"/>), because a shared
/// bindable shape is not something anyone wanted and per-wire freedom is.</para>
///
/// <para><b>Direction is data, not a rendering convention (D2 / WB3).</b> <c>Points[0]</c> is the
/// input — current enters there — and <c>Points[^1]</c> is the output. The sign of every mutual
/// inductance depends on it, so reversing a wire negates that wire's off-diagonal row and column of
/// the inductance matrix. Direction is never silently re-inferred; only an explicit reverse
/// changes it.</para>
/// </summary>
public sealed class Wire
{
    /// <summary>The polyline, input end first. At least two points.</summary>
    public List<Point3> Points { get; init; } = [];

    /// <summary>Wire diameter in nanometres. The shipped default is 1 mil.</summary>
    public long DiameterNm { get; set; } = WBondUnits.ToNm(1.0, WBondUnit.Mil);

    /// <summary>The metal, by <see cref="WireMaterial.Name"/>. Defaults to gold (D7).</summary>
    public string Material { get; set; } = WireMaterials.Default.Name;

    public bool Locked { get; set; }

    // ── The 3D model's fields (brief-em3d-4 R-em3d4-1) ──────────────────────────────────────────
    //
    // Null is the default and is what the file omits: Hexagon, wedge at both ends, the foot length
    // the array or the assembly process states. The ball/wedge designation was removed on 2026-08-18
    // because nothing read it (LoopShape's header); it returns because the 3D generator reads it.
    // KERNEL W STILL DOES NOT — a source scan outside WBondDesign/WBondIo holds that, so kernel W
    // starting to branch on bond style is a decision, never drift.

    /// <summary>The 3D model's cross-section; null means <see cref="WireCrossSection.Hexagon"/>.</summary>
    public WireCrossSection? CrossSection { get; set; }

    /// <summary>How <c>Points[0]</c> is bonded; null means <see cref="BondStyle.Wedge"/>.</summary>
    public BondStyle? StartBond { get; set; }

    /// <summary>How <c>Points[^1]</c> is bonded; null means <see cref="BondStyle.Wedge"/>.</summary>
    public BondStyle? EndBond { get; set; }

    /// <summary>This wire's wedge-foot length in nanometres; null defers to the array, then to the
    /// assembly process (<c>WireBondProcess.Resolve</c> is the one place that chain is walked).</summary>
    public long? FootLengthNm { get; set; }

    /// <summary>The bond pad <c>Points[0]</c> is stuck to, or null: the foot follows that pad when it moves
    /// (<see cref="PadBond"/>). Derived from where the foot is whenever the wire is edited; never typed.</summary>
    public PadBond? StartPad { get; set; }

    /// <summary>The bond pad <c>Points[^1]</c> is stuck to, or null. See <see cref="StartPad"/>.</summary>
    public PadBond? EndPad { get; set; }

    /// <summary>Copies the per-wire 3D fields — what a duplicate or a paste carries with the shape.</summary>
    public void Copy3DFieldsFrom(Wire source)
    {
        CrossSection = source.CrossSection;
        StartBond    = source.StartBond;
        EndBond      = source.EndBond;
        FootLengthNm = source.FootLengthNm;
    }

    /// <summary>Wire radius in metres — what the physics layer actually wants.</summary>
    public double RadiusMetres => WBondUnits.ToMetres(DiameterNm) / 2.0;

    /// <summary>
    /// <b>The loop height: the wire's maximum z minus its minimum z.</b> This is the definition
    /// (wbond.md §3.1a) and this property is the one place it lives — every other loop-height
    /// quantity in the codebase is measured or set through it.
    ///
    /// <para><b>It is NOT the rise above the chord</b>, and the difference is not academic. In
    /// chip-and-wire the two feet are usually at different z — a die pad up to a substrate lead — so
    /// the straight line joining them is tilted, and the crest's height above that tilted line is
    /// smaller than its height above the lower foot. A bonder is set up against the second number:
    /// loop height is what a wire-bonder operator measures from the lower pad to the top of the loop.
    /// Reporting the first under that name would read low on exactly the asymmetric loops where it
    /// matters most.</para>
    ///
    /// <para><b>Consequence worth knowing: a wire's loop height can never be below its own foot
    /// drop.</b> With the feet |z₁ − z₂| apart, even a perfectly straight wire measures that much, so
    /// that is the floor any requested loop height is clamped to — see
    /// <see cref="LoopShape.Write"/>.</para>
    /// </summary>
    public long LoopHeightNm
    {
        get
        {
            if (Points.Count == 0) return 0;

            long min = Points[0].Z, max = Points[0].Z;
            foreach (var p in Points)
            {
                if (p.Z < min) min = p.Z;
                if (p.Z > max) max = p.Z;
            }
            return max - min;
        }
    }

    /// <summary>The unavoidable part of the loop height — how far apart in z the two feet are.</summary>
    public long FootDropNm =>
        Points.Count < 2 ? 0 : Math.Abs(Points[^1].Z - Points[0].Z);

    /// <summary>
    /// <b>The wire's SPAN: the distance from the input foot to the output foot IN XY.</b> There is no
    /// z in it (owner, 2026-08-19: <i>"the span of a wire should be defined as the XY distance of the
    /// wire geometry. There should be no Z anywhere in the span calculation."</i>).
    ///
    /// <para><b>This is the same definition the profile view has used since WB-C1</b>
    /// (docs/design/wbond.md §6.2 idea 1, 2026-08-07): span is position along the wire's own XY path,
    /// and that was already established as the only self-consistent choice, because a 3-D parameter
    /// makes a point's loop height feed back into its own span position — measured that way, a nominal
    /// 1.5x height scale came out 1.498x. What this method used to return was the 3-D chord, so the
    /// panel, the properties inspector, the DRC <c>span()</c> predicate and both alt-drags were all
    /// reporting and setting a DIFFERENT quantity from the axis the profile view plots against. Now
    /// there is one span.</para>
    ///
    /// <para>The z the feet are at is not lost, and is not this: <see cref="FootDropNm"/> is how far
    /// apart in z the feet are, and <see cref="PathLengthMetres"/> is the wire's true developed length
    /// — which is what the physics integrates along, and which is deliberately untouched by any of
    /// this.</para>
    /// </summary>
    public double SpanMetres()
    {
        if (Points.Count < 2) return 0.0;
        var a = Points[0];
        var b = Points[^1];
        double dx = WBondUnits.ToMetres(b.X - a.X);
        double dy = WBondUnits.ToMetres(b.Y - a.Y);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Total developed length along the polyline.</summary>
    public double PathLengthMetres()
    {
        double total = 0.0;
        for (int i = 1; i < Points.Count; i++)
        {
            var a = Points[i - 1];
            var b = Points[i];
            double dx = WBondUnits.ToMetres(b.X - a.X);
            double dy = WBondUnits.ToMetres(b.Y - a.Y);
            double dz = WBondUnits.ToMetres(b.Z - a.Z);
            total += Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return total;
    }

    /// <summary>
    /// Reverses the current-direction convention (WB26b). Explicit, never inferred.
    ///
    /// <para>The bond styles are per END, so they swap with the points: a ball stays on the pad it
    /// was bonded to, whichever end current now enters.</para>
    /// </summary>
    public void Reverse()
    {
        Points.Reverse();
        (StartBond, EndBond) = (EndBond, StartBond);
        (StartPad, EndPad) = (EndPad, StartPad);
    }
}

/// <summary>
/// One end of a wire stuck to a BONDPAD. <see cref="Pad"/> is the pad's name from the layout down — <c>BP1</c>, <c>U1/BP1</c>
/// for a pad inside the die <c>U1</c> — and <see cref="X"/>, <see cref="Y"/> are the foot in the pad's own frame, nanometres
/// from its centre, so a pad that moves or turns carries the foot to the same spot on its metal.
/// </summary>
public sealed record PadBond(string Pad, long X, long Y);

/// <summary>What the feet at one end of an array stand on, and so where their current goes on.</summary>
public enum BondLanding
{
    /// <summary>A pad on a die or a chip part: the current goes on straight down through it to the plane.</summary>
    DieOrChip,

    /// <summary>A line, a strip or a lead: the current goes on along it, and its own model has the loop.</summary>
    LineOrLead,
}

/// <summary>
/// A named group of wires that share a pin pair on the schematic symbol and are reduced together
/// onto the array basis (wbond.md §3.4). Names like G1, G2, D1, MT are the packaging convention.
/// </summary>
public sealed class WireArray
{
    public required string Name { get; set; }

    public List<Wire> Wires { get; init; } = [];

    /// <summary>
    /// A wedge-foot length, in nanometres, for every member that states none of its own
    /// (brief-em3d-4 R-em3d4-1b). Null defers to the assembly process. Read only by the 3D model.
    /// </summary>
    public long? FootLengthNm { get; set; }

    /// <summary>
    /// The height of the ground plane under this array, in nanometres above the design's z = 0; null for z = 0 itself. Inside a
    /// package the return is the pad or flange, not the board's plane. Arrays on planes of different heights are computed as if
    /// those planes were level: each array sees its own at the right distance, and only the coupling between the two is approximate.
    /// </summary>
    public long? PlaneZNm { get; set; }

    /// <summary>What <see cref="PlaneZNm"/> is the top of, for the readout: <c>PKG1 pad</c>. Not stored.</summary>
    public string? PlaneName { get; set; }

    /// <summary>
    /// Whether this array's wires stay stuck to the bond pads they land on: a die moved with its pads moves each foot on
    /// one, re-spanning and turning the wire to it. True by default; off, every foot stays where it is drawn.
    /// </summary>
    public bool FollowPads { get; set; } = true;

    /// <summary>
    /// What the wires' first points stand on; null, not stated, computes as before landings existed. <see cref="BondLanding.DieOrChip"/>
    /// adds the straight piece of the current's path below each foot to the array's own and mutual inductance: a wire's loop
    /// closes through the thickness it stands on, and without the piece a low loop reads short and two rows on one die
    /// read as hardly coupled. It adds no resistance and no capacitance.
    /// </summary>
    public BondLanding? StartLanding { get; set; }

    /// <summary>The same at the wires' last points.</summary>
    public BondLanding? EndLanding { get; set; }

    /// <summary>The thickness below the start pads, nanometres; null is each foot's own height over the plane, which is also the most it can be.</summary>
    public long? StartLandingNm { get; set; }

    /// <summary>The same at the end.</summary>
    public long? EndLandingNm { get; set; }

    /// <summary>Takes everything but the name and the wires from <paramref name="from"/>: what a split, a copy or an undo must not lose.</summary>
    public WireArray WithSettingsOf(WireArray from)
    {
        (FootLengthNm, PlaneZNm, PlaneName, FollowPads, AsLowAsPossible) = (from.FootLengthNm, from.PlaneZNm, from.PlaneName, from.FollowPads, from.AsLowAsPossible);
        (StartLanding, EndLanding, StartLandingNm, EndLandingNm) = (from.StartLanding, from.EndLanding, from.StartLandingNm, from.EndLandingNm);
        return this;
    }

    /// <summary>These wires are asked for as low as possible: the drawings say ALAP beside the height they are drawn at. It changes no calculation.</summary>
    public bool AsLowAsPossible { get; set; }
}

/// <summary>
/// The ground plane the method of images reflects in (wbond.md §3.2).
///
/// <para>The plane is at z = 0 by construction — the model's z origin <i>is</i> the ground
/// reference — so there is no height field here; an array inside a package states its own (<see cref="WireArray.PlaneZNm"/>). Disabling it removes the image contribution
/// entirely, at which point the return path must come from wires declared as the reference
/// (WB20, and that refusal belongs to WB-B).</para>
/// </summary>
public sealed class GroundPlane
{
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// The root of a wBond design: one per wBond component instance (wbond.md §2.1).
/// </summary>
public sealed class WBondDesign
{
    public GroundPlane GroundPlane { get; init; } = new();

    /// <summary>Operating temperature in °C. Default 85 (WB4a) — load-bearing for R, so it is a field.</summary>
    public double OperatingTempC { get; set; } = WireMaterials.DefaultOperatingTempC;

    /// <summary>Metals available to this design. Defaults to the shipped table.</summary>
    public List<WireMaterial> Materials { get; init; } = [.. WireMaterials.All];

    /// <summary>
    /// Whether the model includes <b>capacitance to the reference plane</b> (wbond.md §3.7).
    ///
    /// <para><b>The one wBond setting whose default changes the answer for designs that already
    /// exist.</b> Every other default reproduces prior behaviour; this one is <c>true</c>, so a
    /// <c>.wBond</c> written before capacitance existed loads with it ON and its component stamps
    /// shunt capacitors it did not stamp before. That is deliberate — a bond wire has capacitance —
    /// and turning it off reproduces the old answer exactly, bit for bit (gate C1).</para>
    ///
    /// <para><b>Off means NOT COMPUTED, not "computed and stamped as zero".</b>
    /// <see cref="ImpedanceReduction"/> never fills <b>P</b>, never factorises it, and the stamp emits
    /// exactly what it emitted before. Cross-wire capacitance is not a second switch: dropping the
    /// cross terms would bias every multi-wire array's own capacitance HIGH by tens of percent, in
    /// the optimistic direction — see <see cref="CapacitanceReduction.WireGroundCapacitance"/>.</para>
    ///
    /// <para>With the ground plane disabled there is nothing to be capacitive TO, and the reduction
    /// returns null whatever this says (<see cref="CapacitanceReduction.Create(WBondDesign, bool)"/>).</para>
    /// </summary>
    public bool IncludeCapacitance { get; set; } = true;

    /// <summary>
    /// The relative permittivity of the medium the wires are embedded in — the plastic
    /// <b>overmold</b> of an encapsulated package. Default <c>1.0</c>, which is air and is the
    /// answer every design gave before this existed.
    ///
    /// <h3>What it does, exactly</h3>
    /// <para>Both wirebond kernels are <b>quasi-static</b>: the inductance comes from Grover's
    /// filament integrals and the capacitance from a coefficient-of-potential matrix
    /// <c>P ∝ 1/(4πε)</c>. A non-magnetic encapsulant (μ_r = 1, which every mold compound is) leaves
    /// <b>L untouched</b> and scales <b>P by 1/ε_r</b> — so every capacitance rises by exactly ε_r,
    /// the self-resonance falls as 1/√ε_r, and the effective inductance the panel quotes rises with
    /// it. That is the whole physics change, and it is applied in the two places <b>P</b> is filled:
    /// <see cref="PotentialCoefficients.Fill"/> for the lumped model and
    /// <c>Mom.NodePotential.Fill</c> for the distributed one.</para>
    ///
    /// <h3>The approximation this makes, stated rather than discovered</h3>
    /// <para><b>It fills ALL space above the ground plane</b> — one homogeneous medium, not a mold
    /// cap of finite thickness with air above it. That is what makes it a single number and what makes
    /// the image method still exact: a layered ε would need a layered Green's function, which is a
    /// different kernel (<c>src/Engine/Mom</c> has one, for planar structures). A wire loop that sits
    /// well inside a mold body is described well by this; one whose apex breaks the mold surface is
    /// bounded by it, not modelled by it, and the number it gives is the pessimistic (high-C) end.</para>
    ///
    /// <para>The quasi-static assumption also gets <i>stricter</i> as ε_r rises, because the wavelength
    /// in the medium shortens by √ε_r. At ε_r = 4 a 1 mm wire is electrically twice as long as it was
    /// in air. Nothing here refuses on that account — the distributed model exists for exactly the
    /// regime where it matters — but a reader comparing the two models at high ε_r should expect them
    /// to part company sooner than they do in air.</para>
    /// </summary>
    public double OvermoldEr { get; set; } = 1.0;

    /// <summary>
    /// The frequency, in GHz, the Array Inductance panel quotes its effective inductance at
    /// (wbond.md §6.8). Default 10.
    ///
    /// <para><b>It is a READOUT setting and must never reach <c>Stamp</c>.</b> A reader will assume
    /// otherwise, so it is said here: the schematic's own analysis sweep is what the engine stamps
    /// against, and this number decides only which frequency the panel's own number is quoted at. A
    /// test asserts it (gate: <c>ReadoutFrequency_NeverReachesTheStamp</c>).</para>
    ///
    /// <para>Once shunt capacitance exists the inductance seen at the terminals is genuinely a
    /// function of frequency, which is why the panel needs to say which one it is quoting; before
    /// capacitance it reported the frequency-independent partial inductance and needed no such row.
    /// 10 GHz because a representative 1 mm gold wire at 250 µm height is ≈ 1 nH and ≈ 15 fF, so its
    /// SRF is ≈ 40 GHz: high enough that the default never lands in the above-resonance state, low
    /// enough that the ≈ +6 % bump is visible.</para>
    /// </summary>
    public double ReadoutFrequencyGHz { get; set; } = 10.0;

    public List<WireArray> Arrays { get; init; } = [];

    /// <summary>
    /// Layout geometry embedded from the originating workspace, as <b>opaque JSON</b>.
    ///
    /// <para><b>WB-A stores and round-trips this without interpreting a byte of it</b> (R-wb-11).
    /// The <c>.clay</c> model lives in <c>CircuitRF.Ui</c>, which references Avalonia, so parsing it
    /// here would breach the firewall. WB-C — where the layout model is reachable — is what fills it
    /// in, resolves cell references and flattens PDK PCells. Until then the contract is simply that
    /// a load/save cycle must not lose or alter it.</para>
    /// </summary>
    public string? EmbeddedGeometryJson { get; set; }

    /// <summary>Free-form view state (projection azimuth, units, dot/line sizes), also opaque here.</summary>
    public string? ViewStateJson { get; set; }

    /// <summary>
    /// This design's own assembly rule file (`.wasm`), as a path relative to the `.wBond`'s own
    /// directory — or null, which means "use the workspace default" (wbond.md §8, WB31).
    ///
    /// <para><b>Null is the normal case and is not an error.</b> A shop that bonds at one house states
    /// it once on the workspace; a document only carries a reference of its own when it deliberately
    /// deviates — one product qualified at a second house. That is the same convention `.clay`'s
    /// <c>TechRef</c> already follows, and it is what keeps Save-As and folder moves from having to
    /// rewrite a relative path.</para>
    ///
    /// <para>Additive and nullable: the `.wBond` <c>FormatVersion</c> is NOT bumped for it, and a file
    /// that never set one round-trips byte-identically.</para>
    /// </summary>
    public string? AssemblyRef { get; set; }

    /// <summary>The height of the plane under <paramref name="array"/>, nanometres. 0 with the ground plane off: there is none to be over.</summary>
    public long PlaneZNmOf(WireArray array) => GroundPlane.Enabled ? array.PlaneZNm ?? 0 : 0;

    /// <summary>
    /// The length of current's path below <paramref name="wire"/>'s foot at one end, nanometres: 0 unless that end's landing is
    /// <see cref="BondLanding.DieOrChip"/> over an enabled plane.
    /// </summary>
    public long BelowFootNm(WireArray array, Wire wire, bool end)
    {
        if (!GroundPlane.Enabled || (end ? array.EndLanding : array.StartLanding) != BondLanding.DieOrChip || wire.Points.Count == 0) return 0;
        long height = wire.Points[end ? ^1 : 0].Z - PlaneZNmOf(array);
        return Math.Max(0, Math.Min(height, (end ? array.EndLandingNm : array.StartLandingNm) ?? height));
    }

    /// <summary>Over this height a foot whose landing is not stated is worth a word: below it the missing piece is under a tenth of a short wire.</summary>
    public const long LandingNoteNm = 25_000;

    /// <summary>One sentence for each end of an array whose feet stand over the plane by more than <see cref="LandingNoteNm"/> with no landing stated.</summary>
    public IReadOnlyList<string> LandingNotes()
    {
        var notes = new List<string>();
        if (!GroundPlane.Enabled) return notes;
        foreach (var array in Arrays)
            foreach (bool end in (bool[])[false, true])
            {
                if ((end ? array.EndLanding : array.StartLanding) is not null || array.Wires.Count == 0) continue;
                long height = array.Wires.Where(w => w.Points.Count > 0).Select(w => w.Points[end ? ^1 : 0].Z - PlaneZNmOf(array)).DefaultIfEmpty(0).Max();
                if (height > LandingNoteNm)
                    notes.Add($"Array {array.Name}, {(end ? "end" : "start")}: {(height / 1e6).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} mm over the plane and no landing is set.");
            }
        return notes;
    }

    /// <summary>Every wire in the design, in array order then member order.</summary>
    public IEnumerable<Wire> AllWires() => Arrays.SelectMany(a => a.Wires);

    /// <summary>
    /// This design seen with a different <see cref="OvermoldEr"/> — a <b>shallow</b> view, sharing
    /// this design's arrays, wires, materials and ground plane by reference.
    ///
    /// <para><b>For read-only analysis, and it exists so an export can override the permittivity
    /// without editing the user's document.</b> The Touchstone export dialog offers ε_r as a per-file
    /// choice; writing it back onto the live design would silently change what the schematic
    /// component simulates, and copying the geometry to avoid that would duplicate every wire in a
    /// 600-wire design for the sake of one double.</para>
    ///
    /// <para>Sharing the wires is safe precisely because nothing downstream of a fill mutates them —
    /// <see cref="WireMesh"/> is a snapshot taken once and the pair loops never touch the model again.
    /// <b>Do not hand one of these to an editor.</b></para>
    /// </summary>
    public WBondDesign WithOvermoldEr(double overmoldEr) => new()
    {
        GroundPlane = GroundPlane,
        Materials = Materials,
        Arrays = Arrays,
        OperatingTempC = OperatingTempC,
        IncludeCapacitance = IncludeCapacitance,
        ReadoutFrequencyGHz = ReadoutFrequencyGHz,
        OvermoldEr = overmoldEr,
        EmbeddedGeometryJson = EmbeddedGeometryJson,
        ViewStateJson = ViewStateJson,
        AssemblyRef = AssemblyRef,
    };

    public int WireCount => Arrays.Sum(a => a.Wires.Count);

    /// <summary>
    /// Resolves a wire's metal, falling back to the design's first material if the name is unknown
    /// rather than throwing — an unresolvable metal is a load-time diagnostic, not a fill-time crash.
    /// </summary>
    public WireMaterial MaterialFor(Wire wire) =>
        Materials.FirstOrDefault(m => string.Equals(m.Name, wire.Material, StringComparison.OrdinalIgnoreCase))
        ?? WireMaterials.ByName(wire.Material)
        ?? Materials.FirstOrDefault()
        ?? WireMaterials.Default;

    /// <summary>
    /// The metals a wire of this design may be made of, by name: the design's own first, then every
    /// other conductor circuitRF ships (<see cref="WireMaterials.Library"/>) — what every material
    /// picker offers, so the schematic's and the editor's lists are one list.
    /// </summary>
    public IReadOnlyList<string> MaterialChoices()
        => [.. Materials.Select(m => m.Name).Concat(WireMaterials.Library.Select(m => m.Name))
                        .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// One sentence per metal a wire is made of whose σ(T) table does not reach
    /// <see cref="OperatingTempC"/> — that metal's conductivity is clamped to the table's nearest end
    /// (<see cref="WireMaterial.SigmaAt"/>), which is a warning and never a refusal. Empty when every
    /// metal in use covers the temperature or has no table.
    /// </summary>
    public IReadOnlyList<string> ConductivityClampNotes()
    {
        var notes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var wire in Arrays.SelectMany(a => a.Wires))
        {
            var material = MaterialFor(wire);
            if (seen.Add(material.Name) && material.ClampNote(OperatingTempC) is { } note) notes.Add(note);
        }
        return notes;
    }

    /// <summary>
    /// Checks the structural invariants the array reduction depends on (R-wb-1).
    ///
    /// <para><b>An empty array is refused here rather than in the linear algebra.</b> It makes the
    /// mapping matrix <b>A</b> rank-deficient and <c>L_arr</c> singular, and the failure would
    /// otherwise surface as a confusing Cholesky error far from its cause.</para>
    ///
    /// <para><b>NO arrays, on the other hand, is a valid design</b> (owner, 2026-08-16: "make it
    /// support 0 wires"). The two look alike and are not: an empty ARRAY is a named terminal with
    /// nothing behind it, which the reduction cannot describe; an empty DESIGN is a document the user
    /// has not drawn in yet, or has just cleared, and every quantity it publishes is honestly empty —
    /// no wires, no groups, no matrix, a panel with no rows. Refusing it meant the editor could not
    /// delete its own last wire, and the message it gave for trying was about matrix rank.</para>
    ///
    /// <para>A design with no arrays is still not a thing you can SIMULATE: a placed component needs
    /// pins. That refusal belongs to the component, and lives in <c>WBondModel</c>.</para>
    /// </summary>
    public void Validate()
    {
        // A permittivity below 1 is not a mold compound; it is a typo, or a value someone entered as
        // a percentage or a capacitance. Refused HERE rather than clamped, because clamping would make
        // a design report a capacitance it did not ask for and say nothing about it. Zero and negative
        // are worse still — P is divided by this, so they would produce an infinite or a
        // sign-inverted capacitance and the failure would surface as a Cholesky breakdown far away.
        if (!(OvermoldEr >= 1.0) || !double.IsFinite(OvermoldEr))
            throw new InvalidOperationException(
                $"The overmold relative permittivity is {OvermoldEr}. It must be at least 1 " +
                "(1 = air, no encapsulant; a typical mold compound is 3-4).");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var array in Arrays)
        {
            if (string.IsNullOrWhiteSpace(array.Name))
                throw new InvalidOperationException("wBond array has no name.");

            if (!seen.Add(array.Name))
                throw new InvalidOperationException(
                    $"Duplicate wBond array name '{array.Name}'. Array names are the symbol's pin names " +
                    "and must be unique.");

            if (array.Wires.Count == 0)
                throw new InvalidOperationException(
                    $"wBond array '{array.Name}' has no wires. An empty array makes the mapping matrix " +
                    "rank-deficient and the array-basis inductance singular — delete it, or move a wire " +
                    "into it.");

            foreach (var wire in array.Wires)
            {
                if (wire.Points.Count < 2)
                    throw new InvalidOperationException(
                        $"A wire in array '{array.Name}' has {wire.Points.Count} point(s); a wire needs at least 2.");

                if (wire.DiameterNm <= 0)
                    throw new InvalidOperationException(
                        $"A wire in array '{array.Name}' has a non-positive diameter.");
            }
        }
    }
}

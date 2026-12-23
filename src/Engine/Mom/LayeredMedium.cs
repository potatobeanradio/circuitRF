using System.Numerics;
using RfCore.Numerics;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// The stackup as kernel B's Green's function sees it: <b>one grounded dielectric slab, with the
/// metal on its top surface</b>.
///
/// <para><b>This is D2, and it is a real simplification rather than an arbitrary limit.</b> L8's
/// own phase-table content is "full-wave, single dielectric"; multiple metal levels, z-directed
/// current and vias are L9's. With one metal layer, source and observer are always at the
/// <i>same height</i> — z = z′ = h — so the Green's function is a function of lateral separation ρ
/// alone at each frequency, which collapses what would otherwise be a two-variable problem into a
/// one-variable one. It is enough for all three of L8's own gates: a quarter-wave open stub, a
/// bend, and a uniform line each need exactly one metal layer.</para>
///
/// <para>Per <b>R-mom-17</b>'s standing rule the limit is said out loud and anything else is
/// refused <i>by name</i>, with the phase the capability arrives in — see
/// <see cref="CanHost(int, double)"/> and <see cref="SpectralGreens.CanSolveAt"/>. Deleting a
/// refusal instead of narrowing it is how a kernel starts silently answering questions it cannot
/// answer.</para>
///
/// <para><b>Coordinates.</b> z = 0 is the ground plane, z = h the slab's top surface and the metal
/// plane, z &gt; h free space. R-mom-2 applies: metres, siemens/metre, radians, hertz, doubles.</para>
/// </summary>
public sealed record GroundedSlab(double HeightM, EmMaterial Material)
{
    /// <summary>FR-4 on the 1.6 mm starter stackup — the first of the two starter technologies.</summary>
    public static GroundedSlab Fr4Starter => new(1.6e-3, new EmMaterial(4.4, 0.02));

    /// <summary>100 µm GaAs — the second starter technology, and the harder case for DCIM.</summary>
    public static GroundedSlab GaAsStarter => new(100e-6, new EmMaterial(12.9, 0.002));

    /// <summary>
    /// <b>CL6 — the ground plane below the slab, which is a PEC unless something says otherwise.</b>
    /// The one-slab kernel's terminating reflection is built from this exactly as
    /// <see cref="LayeredSpectralGreens"/>' is built from <see cref="LayerStack.Bottom"/>, and
    /// <see cref="LayerStack.FromGroundedSlab"/> passes it straight through — so D5's bridge keeps
    /// its meaning at every σ rather than only at σ = ∞.
    ///
    /// <para><b>It is an init-only property rather than a third positional parameter</b>, so the
    /// two-argument construction every existing caller uses is unchanged and a floor is spelled
    /// <c>slab with { Floor = Termination.LossyGround(σ, t) }</c>. Record equality carries it, which
    /// is what keeps a fit, a provenance hash or a cache key from confusing two slabs that differ
    /// only in their ground metal.</para>
    ///
    /// <para><b>Only a PEC or CL4's conducting plane belongs here</b> — a PMC or an open half-space
    /// is not a ground plane, and <see cref="SpectralGreens.CanSolveAt"/> refuses it by name rather
    /// than terminating the slab in something D2's geometry does not describe.</para>
    /// </summary>
    public Termination Floor { get; init; } = Termination.Pec;

    /// <summary>P13 — this slab stands in for a layered medium with a conducting layer in it. Layers that differ leave their
    /// σ off <see cref="Material"/>, and the calibration's crossover has to know (<see cref="PlanarCalibration.QuasiStaticCrossoverHz"/>).</summary>
    public bool InConductingStack { get; init; }

    /// <summary>A port of this problem has another port, or a via to ground, within <see cref="PlanarCalibration.CloseReturnHeights"/> of it.</summary>
    public bool HasCloseReturn { get; init; }

    /// <summary>ε* = εᵣ(1 − j·tanδ), the R-mom-6 convention, unchanged from kernel A.</summary>
    public Complex EpsComplex => Material.EpsComplex;

    /// <summary>SI-SIG — this slab as one frequency sees it; the same instance when it has no σ.</summary>
    public GroundedSlab AtFrequency(double fHz) =>
        Material.SigmaSm == 0 ? this : this with { Material = Material.AtFrequency(fHz) };

    /// <summary>
    /// The whole point of D2, stated as an assertion the caller can read: the metal plane is the
    /// slab's own top surface, so every source and every observer sits at this height.
    /// </summary>
    public double MetalHeightM => HeightM;

    /// <summary>
    /// The R-mom-17 refusal for anything this Green's function is not: more than one metal layer,
    /// or metal that is not on the slab's top surface.
    /// </summary>
    public static EmSuitability CanHost(int metalLayerCount, double metalHeightM, double slabHeightM)
    {
        if (metalLayerCount != 1)
            return EmSuitability.No(
                $"This is GroundedSlab — the ONE-SLAB, ONE-CONDUCTOR-LEVEL medium (D2) — and this " +
                $"stackup has {metalLayerCount} conductor layers. Multiple metal levels, z-directed " +
                $"current and vias are the GENERAL layered path: describe the medium as a LayerStack " +
                $"and solve it through LayeredSpectralGreens, which PlanarProblem.MediumStack selects " +
                $"automatically (PlanarProblem.RequiresGeneralKernel is the single place that choice " +
                $"is made).");

        if (Math.Abs(metalHeightM - slabHeightM) > 1e-12 * Math.Max(1, slabHeightM))
            return EmSuitability.No(
                $"This is GroundedSlab, which by construction places its one conductor layer on the " +
                $"TOP SURFACE of the slab (z = h = {SurfaceMesher.Eng(slabHeightM)}m); this stackup puts it at " +
                $"z = {SurfaceMesher.Eng(metalHeightM)}m. Buried and multi-level metal are the GENERAL layered " +
                $"path: give the medium as a LayerStack and set each PlanarConductorLayer's own ZM, " +
                $"and LayeredSpectralGreens takes any source and observer height.");

        return EmSuitability.Yes;
    }

    /// <summary>
    /// The validity floor. <b>R-lgf-6: the static limit is a genuinely different regime and is
    /// handled explicitly rather than extrapolated into.</b> Below this the wave terms are
    /// numerically indistinguishable from their ω → 0 forms and the DCIM path is refused by name,
    /// pointing at <see cref="StaticGreens"/>, which is exact there.
    ///
    /// <para>Expressed as a slab electrical thickness rather than a frequency, because "low
    /// frequency" only means anything relative to h and εᵣ. k₀h &lt; 1e-6 puts every wave
    /// correction below 1e-12 of the static answer.</para>
    /// </summary>
    public const double MinElectricalThickness = 1e-6;

    public double FreeSpaceWavenumberAt(double frequencyHz) =>
        2.0 * Math.PI * frequencyHz / EmConstants.C0;
}

// ===============================================================================================
// L9a — the GENERAL stratified medium.  N horizontal dielectric layers between two terminations.
//
// R-lyr-1.  The stack is a first-class type with an explicit termination at each end, and the
// ordering is stated ONCE, here, and never re-derived at a call site:
//
//   *** LAYERS ARE ORDERED BOTTOM-TO-TOP, AND z INCREASES UPWARD. ***
//
// z = 0 is the BOTTOM termination interface; Layers[0] sits directly on it; z = TopZ is the TOP
// termination interface.  That matches GroundedSlab exactly (z = 0 ground plane, z = h top
// surface, z > h free space), so the one-layer reduction that D5 gates on is a re-expression
// rather than a translation.
//
// REGION indexing, also stated once: region 0 is the bottom termination's half-space (or wall),
// regions 1..N are the finite layers (region i = Layers[i-1]), and region N+1 is the top
// termination's half-space (or wall).  Interfaces are indexed 0..N; interface i separates region
// i below from region i+1 above and sits at InterfaceZ[i].  A point exactly ON an interface
// belongs to the region ABOVE it — which is what puts a source at z = h in the air above a
// grounded slab, matching L8's D2.
// ===============================================================================================

/// <summary>What closes off one end of a <see cref="LayerStack"/>.</summary>
public enum TerminationKind
{
    /// <summary>Perfect electric conductor — a short on both equivalent lines (Γ = −1).</summary>
    Pec,
    /// <summary>Perfect magnetic conductor — an open on both lines (Γ = +1).</summary>
    Pmc,
    /// <summary>A semi-infinite half-space of stated material — the line is matched into it.</summary>
    HalfSpace,
    /// <summary>
    /// <b>CL4 — a REAL conductor, as a Leontovich surface impedance.</b> Still laterally infinite,
    /// still unmeshed, still adding no unknown: only the terminating reflection changes, from the
    /// PEC's constant −1 to <c>Γ^{e,h} = (Z_s − Z_line^{e,h})/(Z_s + Z_line^{e,h})</c> at every
    /// spectral component. See <see cref="Termination.LossyGround"/>.
    /// </summary>
    SurfaceImpedance,
}

/// <summary>
/// <b>D2 — arbitrary termination at each end, because the cascade makes it a one-line change.</b>
/// A grounded stack terminates below in a short; an open stack terminates in a half-space
/// impedance. Both are <i>a terminating reflection coefficient</i> in the same recursion, so
/// covering both costs nothing here.
///
/// <para><b>The consequence is NOT free and is stated rather than discovered later:</b> an
/// open-below stack introduces the bottom half-space's own wavenumber <c>k_b</c> as a SECOND
/// branch point of the spectrum. L8a's kernel has exactly one, at <c>k_ρ = k₀</c>, and that fact
/// is load-bearing for DCIM's branch-point constraint. Whether DCIM can fit a two-branch-cut
/// spectrum is <b>L9b's</b> question and must be measured, not assumed;
/// <c>PlanarExtractor</c>'s ungrounded-stack refusal stays in place until it answers.</para>
/// </summary>
public sealed record Termination
{
    public TerminationKind Kind     { get; }
    /// <summary>Only meaningful for <see cref="TerminationKind.HalfSpace"/>.</summary>
    public EmMaterial      Material { get; }

    /// <summary>σ of the plane, S/m. Only meaningful for
    /// <see cref="TerminationKind.SurfaceImpedance"/>; zero otherwise.</summary>
    public double ConductivitySm { get; }

    /// <summary>The plane's thickness, metres. Only meaningful for
    /// <see cref="TerminationKind.SurfaceImpedance"/>; zero otherwise.</summary>
    public double ThicknessM { get; }

    /// <summary>RMS roughness of the plane's upper (return-current) face, metres. Only meaningful for
    /// <see cref="TerminationKind.SurfaceImpedance"/>; zero means smooth and is the pre-roughness
    /// behaviour bit for bit. See <see cref="ConductorRoughness"/>.</summary>
    public double RoughnessRmsM { get; }

    private Termination(TerminationKind kind, EmMaterial material,
                        double conductivitySm = 0, double thicknessM = 0, double roughnessRmsM = 0)
    {
        Kind           = kind;
        Material       = material;
        ConductivitySm = conductivitySm;
        ThicknessM     = thicknessM;
        RoughnessRmsM  = roughnessRmsM;
    }

    public static Termination Pec => new(TerminationKind.Pec, EmMaterial.Air);
    public static Termination Pmc => new(TerminationKind.Pmc, EmMaterial.Air);
    public static Termination OpenTo(EmMaterial material) => new(TerminationKind.HalfSpace, material);
    /// <summary>The ordinary open top: free space above the stack.</summary>
    public static Termination Air => OpenTo(EmMaterial.Air);

    /// <summary>
    /// <b>CL4 — the laterally infinite plane as a REAL conductor of conductivity
    /// <paramref name="sigmaSm"/> and thickness <paramref name="thicknessM"/>.</b>
    ///
    /// <para>The kind is NOT collapsed to <see cref="Pec"/> for a perfect spelling (σ ≤ 0,
    /// σ = +∞, t ≤ 0), deliberately. Collapsing would make R-cl4-1's bit-identity gate vacuous —
    /// it would be testing that the OLD path is still the old path. Instead the new path is taken,
    /// <see cref="SurfaceImpedanceAt"/> returns exactly <see cref="Complex.Zero"/> there, and every
    /// consumer's impedance branch returns the PEC value EXACTLY rather than computing
    /// <c>(0 − Z)/(0 + Z)</c>, whose imaginary part is not bit-zero in complex arithmetic. CL3 §3's
    /// lesson, one file over: when a new code path is added beside an old one for the same physical
    /// case, the question is whether the old path is still TAKEN.</para>
    /// </summary>
    public static Termination LossyGround(double sigmaSm, double thicknessM, double roughnessRmsM = 0) =>
        new(TerminationKind.SurfaceImpedance, EmMaterial.Air, sigmaSm, thicknessM, roughnessRmsM);

    public bool IsOpen => Kind == TerminationKind.HalfSpace;

    /// <summary>
    /// <b>Is this end a CONDUCTING floor or ceiling</b> — a PEC, or CL4's real conductor? The
    /// distinction the two share and a PMC or a half-space does not: it is opaque, it carries a
    /// return current, and electrostatically it is an equipotential. Every site that used to ask
    /// <c>Kind == TerminationKind.Pec</c> for that reason asks this instead.
    /// </summary>
    public bool IsConductor =>
        Kind is TerminationKind.Pec or TerminationKind.SurfaceImpedance;

    /// <summary>
    /// <b>CL5 — does this end of the stack DISSIPATE?</b> A PEC and a PMC do not; a CL4 conducting
    /// plane does unless it is a perfect spelling of one (σ ≤ 0, σ = +∞, t ≤ 0), and an open
    /// half-space does when the medium it opens into is lossy.
    ///
    /// <para><b>This is not <see cref="IsConductor"/> with a different name and the two must not be
    /// confused.</b> <c>IsConductor</c> asks whether the end is OPAQUE and an equipotential — a PEC
    /// answers yes. This asks whether it takes power out of the fields, which is the question that
    /// moves a surface-wave pole off the real k_ρ axis, and a PEC answers no.</para>
    ///
    /// <para>The perfect-spelling half is read from <see cref="PlanarSurfaceImpedance.IsPerfect(double, double)"/>
    /// rather than re-written here, so it agrees with <see cref="SurfaceImpedanceAt"/>'s exact
    /// <see cref="Complex.Zero"/> by construction rather than by inspection.</para>
    /// </summary>
    public bool Dissipates => Kind switch
    {
        TerminationKind.SurfaceImpedance => !PlanarSurfaceImpedance.IsPerfect(ConductivitySm, ThicknessM),
        TerminationKind.HalfSpace        => Material.TanD > 0 || Material.SigmaSm > 0,
        _                                => false,
    };

    /// <summary>
    /// <b>Z_s of the plane at this angular frequency, Ω/square — the ONE-SIDED form</b>
    /// <c>η_c·coth(γ_c t)</c>, because the plane has air below it and conducts on one face.
    /// (<see cref="PlanarSurfaceImpedance.Sheet"/>'s two-sided <c>(η_c/2)·coth(γ_c t/2)</c> is for a
    /// STRIP, which is excited on both faces; using it here would halve the ground's loss.)
    ///
    /// <para><b>Exactly <see cref="Complex.Zero"/> for any termination that is not
    /// <see cref="TerminationKind.SurfaceImpedance"/>, and for a perfect spelling of one</b>
    /// (σ ≤ 0, σ = +∞, t ≤ 0), on <see cref="PlanarSurfaceImpedance"/>'s own three-spelling rule.
    /// That zero is what every PEC-reduction gate in CL4 rests on.</para>
    /// </summary>
    public Complex SurfaceImpedanceAt(double omegaRadS)
    {
        if (Kind != TerminationKind.SurfaceImpedance) return Complex.Zero;
        var zs = PlanarSurfaceImpedance.Plane(ConductivitySm, ThicknessM, omegaRadS);
        // A smooth plane skips the multiply, so its Z_s is the pre-roughness value bit for bit.
        return RoughnessRmsM > 0 ? zs * ConductorRoughness.Factor(RoughnessRmsM, ConductivitySm, omegaRadS) : zs;
    }

    public override string ToString() => Kind switch
    {
        TerminationKind.Pec              => "PEC",
        TerminationKind.Pmc              => "PMC",
        TerminationKind.SurfaceImpedance =>
            $"conducting plane σ={ConductivitySm:G4} S/m, t={ThicknessM * 1e6:G4} µm" +
            (RoughnessRmsM > 0 ? $", roughness {RoughnessRmsM * 1e6:G4} µm RMS" : ""),
        _                                => $"half-space εᵣ={Material.EpsR:G4}",
    };
}

/// <summary>One finite-thickness horizontal layer. Metres, R-mom-2.</summary>
public sealed record MediumLayer(double ThicknessM, EmMaterial Material);

/// <summary>
/// <b>R-lyr-1 — the N-layer stack, bottom to top, with an explicit termination at each end.</b>
/// See the block comment above this type for the ordering and region-indexing conventions; they
/// are stated there once and are not repeated at any call site.
///
/// <para><b>"The general layered stack" means N HORIZONTAL layers.</b> A vertical or sloped
/// dielectric boundary is outside the 2.5D premise entirely, and no amount of layering reaches it —
/// it needs a genuinely 3-D formulation. <c>QuasiStaticKernel</c>'s sloped-boundary refusal says so
/// directly now (L9e's audit): it used to end <i>"A general dielectric stack arrives at L9"</i>,
/// which was true as written and read as a promise it never made.</para>
/// </summary>
public sealed class LayerStack
{
    public Termination                 Bottom { get; }
    public IReadOnlyList<MediumLayer>  Layers { get; }
    public Termination                 Top    { get; }

    /// <summary>z of interface i, i = 0..LayerCount. <c>InterfaceZ[0] == 0</c> by construction.</summary>
    public IReadOnlyList<double> InterfaceZ { get; }

    public int    LayerCount     => Layers.Count;
    public int    InterfaceCount => Layers.Count + 1;
    /// <summary>Regions 0 (bottom termination) .. LayerCount+1 (top termination).</summary>
    public int    RegionCount    => Layers.Count + 2;
    /// <summary>z of the TOP termination interface — the total stack thickness.</summary>
    public double TopZ           => InterfaceZ[^1];

    public LayerStack(Termination bottom, IReadOnlyList<MediumLayer> layers, Termination top)
    {
        var ok = CanRepresent(bottom, layers, top);
        if (!ok.Ok) throw new ArgumentException(ok.Reason);

        Bottom = bottom;
        Layers = layers.ToArray();
        Top    = top;

        var z = new double[Layers.Count + 1];
        for (int i = 0; i < Layers.Count; i++) z[i + 1] = z[i] + Layers[i].ThicknessM;
        InterfaceZ = z;
    }

    /// <summary>
    /// <b>R-lyr-8 — every refusal names the specific feature.</b> A stack this kernel cannot
    /// represent is refused by name, never returned as a NaN two phases later.
    /// </summary>
    public static EmSuitability CanRepresent(Termination bottom, IReadOnlyList<MediumLayer> layers,
                                             Termination top)
    {
        if (layers is null) return EmSuitability.No("The layer list is null; a stack needs a list (possibly empty).");

        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            if (!(l.ThicknessM > 0))
                return EmSuitability.No(
                    $"Layer {i} has thickness {l.ThicknessM} m. A ZERO-THICKNESS LAYER is not a layer — " +
                    $"it is an interface, and the cascade has no term for it. Remove the layer, or give " +
                    $"it a real thickness.");
            if (!(l.Material.EpsR >= 1.0))
                return EmSuitability.No(
                    $"Layer {i} has εᵣ = {l.Material.EpsR}; a passive dielectric has εᵣ ≥ 1.");
            if (!(l.Material.MuR > 0))
                return EmSuitability.No($"Layer {i} has µᵣ = {l.Material.MuR}; it must be positive.");
        }

        foreach (var (t, which) in new[] { (bottom, "bottom"), (top, "top") })
        {
            if (t is null) return EmSuitability.No($"The {which} termination is null.");
            if (t.Kind == TerminationKind.SurfaceImpedance)
            {
                if (double.IsNaN(t.ConductivitySm) || double.IsNaN(t.ThicknessM))
                    return EmSuitability.No(
                        $"The {which} termination is a conducting plane with σ = {t.ConductivitySm} " +
                        $"S/m and t = {t.ThicknessM} m. Neither may be NaN — a NaN here does not " +
                        $"refuse, it fills the matrix with NaNs and the solve produces nothing.");
                continue;
            }
            if (t.Kind != TerminationKind.HalfSpace) continue;
            if (!(t.Material.EpsR >= 1.0))
                return EmSuitability.No(
                    $"The {which} termination is an open half-space with εᵣ = {t.Material.EpsR}; " +
                    $"a passive half-space has εᵣ ≥ 1.");
            if (!(t.Material.MuR > 0))
                return EmSuitability.No(
                    $"The {which} termination is an open half-space with µᵣ = {t.Material.MuR}; " +
                    $"it must be positive.");
        }

        return EmSuitability.Yes;
    }

    /// <summary>
    /// <b>D5's bridge.</b> The grounded slab expressed as a one-layer stack: PEC below, one layer
    /// of the slab's own material and height, free space above. This is the object the general
    /// medium must reproduce the SHIPPED kernel from, to machine precision.
    /// </summary>
    /// <remarks><b>CL6 — the slab's own <see cref="GroundedSlab.Floor"/> is passed straight
    /// through</b>, so this is a re-expression at every σ and not only at σ = ∞. Before CL6 it wrote
    /// <c>Termination.Pec</c> unconditionally, which was correct only because a slab could not
    /// carry a floor.</remarks>
    public static LayerStack FromGroundedSlab(GroundedSlab slab) =>
        new(slab.Floor, [new MediumLayer(slab.HeightM, slab.Material)], Termination.Air);

    /// <summary>
    /// Split one layer into <paramref name="fractions"/> sub-layers of the SAME material, summing
    /// to the original thickness. The physics is unchanged by construction, which is exactly what
    /// makes it Tier 2's oracle: the kernel must come out <b>bit-identical</b>.
    /// </summary>
    public LayerStack WithLayerSplit(int layerIndex, params double[] fractions)
    {
        if (layerIndex < 0 || layerIndex >= Layers.Count)
            throw new ArgumentOutOfRangeException(nameof(layerIndex));
        if (fractions.Length == 0 || fractions.Any(f => !(f > 0)))
            throw new ArgumentException("Every split fraction must be positive.", nameof(fractions));

        double sum = fractions.Sum();
        var src   = Layers[layerIndex];
        var built = new List<MediumLayer>(Layers.Count + fractions.Length - 1);
        for (int i = 0; i < Layers.Count; i++)
        {
            if (i != layerIndex) { built.Add(Layers[i]); continue; }
            foreach (double f in fractions)
                built.Add(new MediumLayer(src.ThicknessM * f / sum, src.Material));
        }
        return new LayerStack(Bottom, built, Top);
    }

    public EmMaterial MaterialOfRegion(int region)
    {
        if (region == 0)                return Bottom.Kind == TerminationKind.HalfSpace ? Bottom.Material : EmMaterial.Air;
        if (region == RegionCount - 1)  return Top.Kind    == TerminationKind.HalfSpace ? Top.Material    : EmMaterial.Air;
        return Layers[region - 1].Material;
    }

    /// <summary>Which region contains z. A point exactly on an interface belongs to the region ABOVE.</summary>
    public int RegionOf(double z)
    {
        if (z < InterfaceZ[0]) return 0;                      // below the bottom interface
        for (int i = 1; i <= LayerCount; i++)                 // interfaces 1..N bound layers 1..N
            if (z < InterfaceZ[i]) return i;
        return RegionCount - 1;                               // at or above the top interface
    }

    public double RegionBottomZ(int region) => region == 0 ? double.NegativeInfinity : InterfaceZ[region - 1];
    public double RegionTopZ(int region)    => region == RegionCount - 1 ? double.PositiveInfinity : InterfaceZ[region];
    public bool   IsSemiInfinite(int region) => region == 0 || region == RegionCount - 1;

    /// <summary>
    /// <b>CL5 — does ANYTHING in this stack take power out of the fields?</b> Any layer with
    /// tanδ &gt; 0, or either <see cref="Termination.Dissipates">termination</see>.
    ///
    /// <para>Written here once because the predicate that reads it has no other way to see a
    /// <see cref="Termination"/>: the test it replaces was
    /// <c>Layers.Any(l =&gt; l.Material.TanD &gt; 0)</c>, which is blind to a CL4 conducting floor —
    /// a 35 µm copper plane under a tanδ = 0 substrate moves the FR-4 starter's TM₀ pole to
    /// |Im k_ρ|/Re k_ρ = 2.6e-5, three orders further off the real axis than the tanδ = 1e-12 case
    /// that same test admits freely, and it was still called lossless. §CL5.</para>
    /// </summary>
    public bool Dissipates =>
        Layers.Any(l => l.Material.TanD > 0 || l.Material.SigmaSm > 0) || Bottom.Dissipates || Top.Dissipates;

    /// <summary>SI-SIG — whether any material here states a conductivity, so that its permittivity
    /// depends on frequency. False on everything that states none.</summary>
    public bool Conducts =>
        Layers.Any(l => l.Material.SigmaSm > 0) || Bottom.Material.SigmaSm > 0 || Top.Material.SigmaSm > 0;

    /// <summary>
    /// <b>SI-SIG — this stack as one frequency sees it.</b> The same instance when nothing conducts,
    /// which is what makes the path bit-identical by construction rather than by tolerance.
    /// </summary>
    public LayerStack AtFrequency(double fHz)
    {
        if (!Conducts) return this;
        static Termination End(Termination t, double f) =>
            t.Kind == TerminationKind.HalfSpace ? Termination.OpenTo(t.Material.AtFrequency(f)) : t;
        return new LayerStack(End(Bottom, fHz),
                              [.. Layers.Select(l => l with { Material = l.Material.AtFrequency(fHz) })],
                              End(Top, fHz));
    }

    /// <summary>True when the given end is a solid wall (PEC/PMC) rather than a half-space.</summary>
    public bool IsWall(int region) =>
        (region == 0              && Bottom.Kind != TerminationKind.HalfSpace) ||
        (region == RegionCount - 1 && Top.Kind    != TerminationKind.HalfSpace);

    public override string ToString()
    {
        var parts = Layers.Select(l => $"{l.ThicknessM * 1e3:G4} mm εᵣ={l.Material.EpsR:G4}");
        return $"[{Bottom}] {string.Join(" | ", parts)} [{Top}]";
    }
}

/// <summary>
/// The ω → 0 branch of the grounded-slab Green's function, in closed form.
///
/// <para><b>Derived here, not taken from anywhere</b> — the derivation is short enough to write
/// out, and the brief's D4 makes an unverifiable transcription the one unacceptable outcome. In the
/// static limit the slab's TM reflection coefficient collapses to a Möbius function of
/// x = e^{−2k_ρh}:</para>
/// <code>
///   Γ_e(k_ρ) → (K − x)/(1 − Kx),      K = (1 − εᵣ)/(1 + εᵣ),   x = e^{−2k_ρh}
///   1 + Γ_e  = (1 + K)(1 − x)/(1 − Kx)
///            = (1 + K)[1 − (1 − K)·Σ_{n≥1} K^{n−1} x^n]        (geometric series in Kx)
/// </code>
/// <para>Each x^n Hankel-transforms by <c>∫₀^∞ e^{−2nk_ρh}J₀(k_ρρ)dk_ρ = 1/√(ρ² + (2nh)²)</c>,
/// giving the classic image series below. Two independent facts fall out and are used as oracles:
/// as h → ∞ it tends to <c>1/(2π(1 + εᵣ)ρ)</c>, the textbook potential of a charge on the surface
/// of a dielectric half-space; and at εᵣ = 1 only the n = 1 term survives with K = 0, leaving
/// free space plus <i>one</i> negative image, exactly.</para>
///
/// <para><b>Its slow convergence at high εᵣ is exactly why it is an oracle and not the production
/// method:</b> the ratio is |K| — 0.63 on FR-4, but 0.856 on GaAs, so ~130 images are needed for
/// 1e-9 there.</para>
/// </summary>
public static class StaticGreens
{
    /// <summary>
    /// The static scalar-potential kernel G_q(ρ), normalised so φ = (1/ε₀)∫G_q q dS′ and so the
    /// free-space value is 1/(4πρ).
    ///
    /// <para><b>K is COMPLEX, and that is not decoration.</b> Nothing in the derivation above used
    /// the realness of εᵣ, so the series is exact for ε* = εᵣ(1 − j tanδ) exactly as written — and
    /// it has to be, because the thing it is an oracle for carries loss. Written with a real εᵣ
    /// instead it sits a frequency-INDEPENDENT 1.1e-6 away from the full-wave kernel's ω → 0 limit
    /// on FR-4 at tanδ = 0.001, which reads exactly like a convergence floor in the kernel and is
    /// nothing of the sort. That was measured, not guessed: tightening the integrator 100× moved
    /// the answer by 7e-11 while the discrepancy stayed put.</para>
    /// </summary>
    public static Complex ScalarPotential(GroundedSlab slab, double rhoM, int maxImages = 4000,
                                          double tol = 1e-16)
    {
        Complex k = (1.0 - slab.EpsComplex) / (1.0 + slab.EpsComplex);
        double h = slab.HeightM;

        Complex sum = Complex.Zero, kPow = Complex.One;      // K^{n−1}
        for (int n = 1; n <= maxImages; n++)
        {
            double d = 2.0 * n * h;
            Complex term = kPow / Math.Sqrt(rhoM * rhoM + d * d);
            sum += term;
            kPow *= k;
            if (term.Magnitude < tol / Math.Max(rhoM, 1e-30)) break;
        }
        return (1.0 + k) * (1.0 / rhoM - (1.0 - k) * sum) / (4.0 * Math.PI);
    }

    /// <summary>
    /// The static vector-potential kernel G_A(ρ), same normalisation.
    ///
    /// <para><b>It does not depend on εᵣ at all, and that is a check rather than an oversight.</b>
    /// In the TE (h) transmission line the slab's impedance ratio is k_z0/k_z1, which tends to 1 as
    /// ω → 0 whatever εᵣ is — so Γ_h → −e^{−2k_ρh} and the magnetostatics of a horizontal current
    /// over a ground plane with µᵣ = 1 everywhere simply does not see the dielectric. Free space
    /// plus one perfect negative image at depth 2h, for every εᵣ.</para>
    /// </summary>
    public static double VectorPotential(GroundedSlab slab, double rhoM)
    {
        double d = 2.0 * slab.HeightM;
        return (1.0 / rhoM - 1.0 / Math.Sqrt(rhoM * rhoM + d * d)) / (4.0 * Math.PI);
    }
}

/// <summary>
/// <b>Tier 3's oracle — the ω → 0 branch for an ARBITRARY stack.</b>
///
/// <para><b>It is a genuinely different formulation, not the full-wave cascade with ω set small.</b>
/// There is no k_z here, no TE/TM split of the medium, no wave: the potential in each region is
/// <c>e^{±k_ρ z}</c> (Laplace, not Helmholtz), the interface coefficient is the electrostatic
/// <c>K = (ε_a − ε_b)/(ε_a + ε_b)</c>, and the propagation factor is the real <c>e^{−2k_ρ d}</c>.
/// The magnetostatic (vector-potential) problem is the same recursion with µ in place of ε — which
/// is why it does not see the dielectric at all for a non-magnetic stack, exactly as L8a's own
/// one-layer <see cref="StaticGreens"/> records.</para>
///
/// <para><b>K IS COMPLEX, and L8a's warning about that applies here verbatim.</b> Written with a
/// real εᵣ, the one-layer static series sat a frequency-INDEPENDENT 1.1e-6 from the full-wave
/// kernel's ω → 0 limit — which reads exactly like a convergence floor and is nothing of the sort.
/// Nothing in the derivation uses the realness of ε, so ε* = εᵣ(1 − j tanδ) is carried throughout.</para>
///
/// <para><b>The oracle is itself checked before it is believed</b> (this area has now had four
/// occasions where the ORACLE, not the method, was at fault): for a one-layer grounded stack this
/// class must reproduce <see cref="StaticGreens"/>'s closed-form image series, which L8a validated
/// independently. Only then is it used as the multilayer reference.</para>
///
/// <para>Source and observer must both lie in the top half-space; the inverse transform below is
/// referenced to that region and is refused by name otherwise. <b>MIM-4's
/// <see cref="InteriorStaticGreens"/> has no such restriction</b> — it solves the same ω = 0 problem
/// as a Sturm-Liouville problem in z rather than as a reflection referenced to one region — and the
/// two are gated against each other wherever both are defined.</para>
/// </summary>
public static class LayeredStaticGreens
{
    /// <summary>G_q(ρ; z, z′) in the ω → 0 limit, normalised so free space is 1/(4πρ).</summary>
    public static Complex ScalarPotential(LayerStack stack, double rhoM, double z, double zp,
                                          double relTol = 1e-12)
        => Evaluate(stack, scalar: true, rhoM, z, zp, relTol);

    /// <summary>G_A(ρ; z, z′) in the ω → 0 limit, same normalisation.</summary>
    public static Complex VectorPotential(LayerStack stack, double rhoM, double z, double zp,
                                          double relTol = 1e-12)
        => Evaluate(stack, scalar: false, rhoM, z, zp, relTol);

    /// <summary>
    /// The static reflection coefficient looking down at the stack's top interface. Exposed so the
    /// asymptote and the recursion itself can be checked directly rather than only through the
    /// inverse transform.
    /// </summary>
    public static Complex Reflection(LayerStack stack, bool scalar, double kRho)
    {
        int nIf = stack.InterfaceCount;
        Complex g = TerminationCoefficient(stack.Bottom, stack, scalar, isBottom: true);
        for (int i = 1; i < nIf; i++)
        {
            double d = stack.InterfaceZ[i] - stack.InterfaceZ[i - 1];
            Complex prev = g * Math.Exp(-2.0 * kRho * d);
            Complex r = InterfaceCoefficient(stack, scalar, i);
            g = (r + prev) / (1.0 + r * prev);
        }
        return g;
    }

    /// <summary>The k_ρ → ∞ limit of <see cref="Reflection"/> — the top interface's own coefficient.</summary>
    public static Complex AsymptoticReflection(LayerStack stack, bool scalar) =>
        stack.LayerCount == 0 ? Complex.Zero : InterfaceCoefficient(stack, scalar, stack.InterfaceCount - 1);

    /// <summary>
    /// <b>CL4 — a CL4 conducting floor is a PEC here, and that is the ω → 0 limit rather than a
    /// simplification.</b> Electrostatically a conductor of any finite σ is an equipotential, and
    /// the full-wave coefficient agrees: <c>Γ^e = (Z_sωε₁ − k_z1)/(Z_sωε₁ + k_z1) → −1</c> and
    /// <c>Γ^h = (Z_sk_z1 − ωµ)/(Z_sk_z1 + ωµ) → −1</c> as ω → 0 with Z_s → 1/(σt) finite. So the
    /// static route — and every quasi-static calibration that rests on it — is bit-identical at
    /// every σ, which is half of what R-cl4-1 asserts.
    /// </summary>
    private static Complex TerminationCoefficient(Termination t, LayerStack stack, bool scalar, bool isBottom)
    {
        if (t.IsConductor)                 return -Complex.One;
        if (t.Kind == TerminationKind.Pmc) return  Complex.One;
        // Open half-space: an ordinary interface between it and the adjacent layer.
        return InterfaceCoefficient(stack, scalar, isBottom ? 0 : stack.InterfaceCount - 1);
    }

    /// <summary>
    /// The coefficient at interface <paramref name="i"/> for a "wave" arriving from the region
    /// ABOVE. Electrostatics: (ε_above − ε_below)/(ε_above + ε_below). Magnetostatics: the same in µ.
    /// </summary>
    private static Complex InterfaceCoefficient(LayerStack stack, bool scalar, int i)
    {
        var below = stack.MaterialOfRegion(i);
        var above = stack.MaterialOfRegion(i + 1);
        if (scalar)
        {
            Complex eb = below.EpsComplex, ea = above.EpsComplex;
            return (ea - eb) / (ea + eb);
        }
        double mb = below.MuR, ma = above.MuR;
        return (mb - ma) / (mb + ma);
    }

    private static Complex Evaluate(LayerStack stack, bool scalar, double rhoM, double z, double zp,
                                    double relTol)
    {
        if (!(rhoM > 0)) throw new ArgumentOutOfRangeException(nameof(rhoM), rhoM, "ρ must be positive.");
        double h = stack.TopZ;
        if (z < h || zp < h)
            throw new ArgumentException(
                $"LayeredStaticGreens is referenced to the top half-space and needs z, z′ ≥ H = " +
                $"{h:G6} m; got z = {z:G6}, z′ = {zp:G6}. This class's own partition — its two closed " +
                $"terms and the decay length its quadrature is sized from — is referenced to that " +
                $"region and cannot be made to answer an interior pair. InteriorStaticGreens answers " +
                $"one (MIM-4): it solves the same ω = 0 problem as a Sturm-Liouville problem in z, at " +
                $"any height pair, and reproduces this class exactly wherever both are defined.");
        if (stack.Top.Kind != TerminationKind.HalfSpace)
            throw new ArgumentException(
                $"The top termination is {stack.Top}, a solid wall — there is no half-space above " +
                $"the stack for the static kernel to be referenced in.");

        double delta = Math.Abs(z - zp);
        double sigma = z + zp - 2 * h;
        Complex gInf = AsymptoticReflection(stack, scalar);

        Complex closed = 1.0 / Math.Sqrt(rhoM * rhoM + delta * delta)
                       + gInf / Math.Sqrt(rhoM * rhoM + sigma * sigma);

        // The remainder decays like e^{−k_ρ(2 d_top + Σ)}; 45 decay lengths puts it at 3e-20.
        double dTop = stack.LayerCount == 0 ? 0 : stack.Layers[^1].ThicknessM;
        double decay = 2 * dTop + sigma;
        double kMax = decay > 0 ? 45.0 / decay : 0.0;
        if (kMax <= 0) return closed / (4.0 * Math.PI);

        Complex Integrand(double k) =>
            (Reflection(stack, scalar, k) - gInf) * Math.Exp(-k * sigma) * Bessel.J0(k * rhoM);

        // Partition at the zeros of J₀(k_ρρ) so no panel straddles an oscillation, and cap the
        // panel width at a fraction of the decay length so the exponential is resolved too.
        var cuts = new List<double> { 0.0 };
        for (int m = 1; ; m++)
        {
            double zeroAt = SommerfeldIntegral.BesselZero(m) / rhoM;
            if (zeroAt >= kMax || m > 20000) break;
            cuts.Add(zeroAt);
        }
        cuts.Add(kMax);
        // The exponential varies on the k-scale 1/decay — NOT on the length scale `decay`, which
        // is what a units slip here would use, and which produced a 10^10-panel partition (capped
        // to 64 per oscillation) and a 25-second "quadrature" that was really 800 000 panels of
        // maximally-recursed adaptive bisection.
        double maxPanel = 1.0 / (8.0 * decay);
        var refined = new List<double> { cuts[0] };
        for (int i = 1; i < cuts.Count; i++)
        {
            double a = refined[^1], b = cuts[i];
            int n = Math.Max(1, (int)Math.Ceiling((b - a) / maxPanel));
            n = Math.Min(n, 64);
            for (int k = 1; k <= n; k++) refined.Add(a + (b - a) * k / n);
        }

        // Per-panel absolute tolerance, NOT the global one divided by the panel count: on a
        // partition that already isolates every oscillation and resolves the exponential, a
        // 12-point Gauss rule is far inside tolerance on its first try, and asking each panel for
        // 1/N of the global budget only drives every one of them to maximum recursion depth.
        Complex sum = Complex.Zero;
        double tol = relTol * Math.Abs(closed.Real);
        for (int i = 0; i + 1 < refined.Count; i++)
            sum += Adaptive(Integrand, refined[i], refined[i + 1], tol, 8);

        return (closed + sum) / (4.0 * Math.PI);
    }

    // -------------------------------------------------------------------------------------------
    // A small adaptive Gauss-Legendre. Nodes are COMPUTED by Newton on the Legendre recurrence,
    // never tabulated — the same rule L8a followed, for the same reason. SommerfeldIntegral has its
    // own private copy; the duplication is a dozen lines and the two have different lifetimes.
    // -------------------------------------------------------------------------------------------

    private static Complex Adaptive(Func<double, Complex> f, double a, double b, double tol, int depth)
    {
        Complex whole = Gauss(f, a, b, 12);
        double mid = 0.5 * (a + b);
        Complex halves = Gauss(f, a, mid, 12) + Gauss(f, mid, b, 12);
        if (depth <= 0 || (whole - halves).Magnitude <= tol) return halves;
        return Adaptive(f, a, mid, 0.5 * tol, depth - 1) + Adaptive(f, mid, b, 0.5 * tol, depth - 1);
    }

    private static Complex Gauss(Func<double, Complex> f, double a, double b, int n)
    {
        var (x, w) = Nodes(n);
        double half = 0.5 * (b - a), mid = 0.5 * (a + b);
        Complex s = Complex.Zero;
        for (int i = 0; i < n; i++) s += w[i] * f(mid + half * x[i]);
        return s * half;
    }

    private static readonly Dictionary<int, (double[] X, double[] W)> NodeCache = new();

    private static (double[] X, double[] W) Nodes(int n)
    {
        lock (NodeCache)
        {
            if (NodeCache.TryGetValue(n, out var hit)) return hit;
            var x = new double[n];
            var w = new double[n];
            for (int i = 0; i < n; i++)
            {
                double zz = Math.Cos(Math.PI * (i + 0.75) / (n + 0.5)), pp = 0;
                for (int it = 0; it < 200; it++)
                {
                    double p0 = 1, p1 = 0;
                    for (int j = 0; j < n; j++)
                    {
                        double p2 = p1;
                        p1 = p0;
                        p0 = ((2 * j + 1) * zz * p1 - j * p2) / (j + 1);
                    }
                    pp = n * (zz * p0 - p1) / (zz * zz - 1);
                    double dz = p0 / pp;
                    zz -= dz;
                    if (Math.Abs(dz) < 1e-16) break;
                }
                x[i] = zz;
                w[i] = 2.0 / ((1 - zz * zz) * pp * pp);
            }
            NodeCache[n] = (x, w);
            return (x, w);
        }
    }
}

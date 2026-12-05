// ANT-4 — the far field: what kernel B's currents radiate, and the first thing in this directory
// that looks AWAY from the metal.
//
// ════════════════════════════════════════════════════════════════════════════════════════════════
// WHY THIS IS NOT A SECOND L8a, AND WHY THERE IS NO DCIM ANYWHERE IN IT
// ════════════════════════════════════════════════════════════════════════════════════════════════
//
// DCIM exists because the matrix FILL needs the Green's function in the SPATIAL domain, which means
// inverting a Sommerfeld integral that is oscillatory, slowly convergent and full of branch points
// and poles. The far field needs the SPECTRAL function at exactly ONE point per direction,
// k_ρ = k₀ sin θ, by stationary phase — which SpectralGreens and LayeredSpectralGreens already
// return in closed form. So:
//
//   R-ant-1. THE FAR FIELD NEVER TOUCHES Dcim, SommerfeldIntegral OR ANY SPATIAL-DOMAIN KERNEL.
//   Routing it through one would import a validated-range refusal it does not need
//   (Dcim.WithinValidatedRange) and an approximation it does not have. This is asserted by a source
//   scan in PlanarFarFieldTests, so an innocent-looking refactor cannot leak it back in.
//
// The current side is closed form too — the 2-D Fourier transform of a rooftop on a rectangular
// cell pair is elementary — so the whole pattern is an EXACT sum over N basis coefficients with no
// quadrature error of its own, at O(N) per direction.
//
// ════════════════════════════════════════════════════════════════════════════════════════════════
// THE DERIVATION. Nothing below is transcribed; it is built from THIS repository's own conventions.
// ════════════════════════════════════════════════════════════════════════════════════════════════
//
// Conventions, all of them already fixed elsewhere in this directory:
//
//   • e^{jωt}, and the PROPER sheet is Im k_z ≤ 0 (SpectralGreens.ProperRoot).
//   • The transform pair is SommerfeldIntegral's: G(ρ) = (1/2π)∫G̃ J₀(k_ρρ)k_ρ dk_ρ, i.e.
//     G̃(k) = ∫G(r)e^{+jk⃗·r⃗}d²r and G(r) = (1/2π)²∫G̃(k)e^{−jk⃗·r⃗}d²k. So a source displaced to
//     r₀ carries e^{+jk⃗·r⃗₀}, which is the physically right sign: |r − r₀| ≈ r − r̂·r₀.
//   • The transmission-line map is SpectralGreens' own (its L9c block comment): with ∇_t → −jk_ρû,
//     v̂ = ẑ × û, V^e = E_u, I^e = H_v, V^h = E_v, I^h = −H_u, a horizontal current enters BOTH
//     lines as a SHUNT CURRENT SOURCE of strength i^e = −Ĵ_u, i^h = −Ĵ_v, and
//     E_z = −(jk_ρI^e + Ĵ_zδ)/(jωε).
//
// ── 1. The spectral field of the surface current, in the top half-space ───────────────────────
//
// With V_i^p(z|z′) the line voltage for a 1 A shunt source (LayeredSpectralGreens.Voltage) and
// I_i^p its current (…Current):
//
//     Ẽ_u = −Ĵ_u V_i^e(z|z′)          Ẽ_v = −Ĵ_v V_i^h(z|z′)          Ẽ_z = (k_ρ/k_z0) Ĵ_u V_i^e
//
// (the last from E_z = −jk_ρI^e/(jωε₀) with I^e = −Ĵ_u I_i^e and, in the top half-space above the
// source, I_i^e = V_i^e/Z₀^e.) The consistency check that this IS L8a's kernel and not a second
// statement of it: for a v̂-directed current there is no TM excitation and no charge, so
// E_v = −jωA_v = −jωµ₀G̃_A Ĵ_v = −V_i^h Ĵ_v exactly, using G̃_A = V_i^h/(jωµ₀). It agrees.
//
// With θ̂ = (cosθcosφ, cosθsinφ, −sinθ) and φ̂ = v̂:
//
//     Ẽ_θ = cosθ Ẽ_u − sinθ Ẽ_z = −Ĵ_u V_i^e (cosθ + sin²θ/cosθ) = −Ĵ_u V_i^e / cosθ
//     Ẽ_φ = Ẽ_v                                                    = −Ĵ_v V_i^h
//
// ── 2. Stationary phase, PINNED BY THE WEYL IDENTITY rather than quoted ───────────────────────
//
// For a spectrum written as F(k)e^{−jk_z0 z} the r → ∞ limit of (1/2π)²∫F e^{−jk⃗·ρ⃗−jk_z0z}d²k is
// C(r,θ)·F(k^s) at k^s = k₀ sinθ(cosφ, sinφ). C is fixed WITHOUT quoting a saddle-point formula:
// apply it to F = 1/(2jk_z0), whose exact inverse transform is e^{−jk₀R}/4πR (the Sommerfeld/Weyl
// identity SommerfeldIntegral is built on), whose far field is e^{−jk₀r}/4πr. Hence
//
//     C(r,θ) = 2j k₀cosθ · e^{−jk₀r}/(4πr) = j k₀ cosθ e^{−jk₀r}/(2πr).
//
// ── 3. The answer, and the two element factors ────────────────────────────────────────────────
//
// Writing V_i^p(z|z′) = (Z₀^p/2)·T^p·e^{−jk_z0 z} in the top half-space (exact there: the wave is
// purely up-going, so this is a definition of T^p, not an approximation), with Z₀^e = η₀cosθ and
// Z₀^h = η₀/cosθ, and defining the r-normalised pattern F = lim r e^{+jk₀r} E:
//
//     F_θ(θ,φ) = −(j k₀ η₀/4π) · f_TM(θ) · [ J̃_x cosφ + J̃_y sinφ ]
//     F_φ(θ,φ) = −(j k₀ η₀/4π) · f_TE(θ) · [ −J̃_x sinφ + J̃_y cosφ ]
//
//     f_TM(θ) = cosθ · T^e(θ)          f_TE(θ) = T^h(θ)
//
// **BOTH ELEMENT FACTORS ARE WRITTEN SO THAT NOTHING IS EVER DIVIDED BY cosθ, AND THAT IS NOT
// TIDINESS.** The obvious spelling of f_TM carries a 1/cosθ from Ẽ_θ and a cosθ from C, and the
// obvious spelling of f_TE carries Z₀^h = ωµ₀/k_z0 — both infinite at θ = 90°, which is a point the
// θ axis (§4 below) actually contains. Written as
//
//     f_TM = 2 V_i^e(z_obs|z′) e^{+jk_z0 z_obs} / η₀
//     f_TE = 2 I_i^h(z_obs|z′) e^{+jk_z0 z_obs}          (or 2cosθ V_i^h e^{+jk_z0 z_obs}/η₀)
//
// every quantity is finite there. See FarFieldElementFactors.At for which of the two f_TE spellings
// is used where, and why the choice is forced rather than stylistic.
//
// **THE PHASE REFERENCE IS THE STACK'S OWN ORIGIN (0, 0, z = 0)** — the same origin the layout
// coordinates and LayerStack's z are written in. That is why T^p carries an e^{+jk_z0 z′} and not 1:
// referring the lateral phase to x = y = 0 and the vertical phase to the source plane would put a
// θ-dependent phase error into any pattern with metal on more than one level.
//
// ── 4. THE θ AXIS SPANS 0…90° ONLY, AND THE RUN SAYS WHY ──────────────────────────────────────
//
// With an analytically infinite ground plane there is no field at θ > 90° — not small, identically
// zero, by construction (every dielectric layer and the plane itself are laterally infinite;
// brief-antenna-0-overview.md §2). A 0…180° axis half full of structural zeros invites a polar plot
// that looks like a measurement of a very good antenna, and nothing in a plot can tell a user that
// the lower half is a property of the MEDIUM rather than of their design. A missing axis range with
// a stated reason cannot be misread; a zero can.
//
// **This is the first half of the staged front-to-back refusal.** ANT-5 creates the metric entry,
// present and refused; a finite-ground phase would extend this axis to 180° and NARROW the refusal.
// Nothing here is written in a way that makes that a rewrite: PlanarFarFieldGrid.ThetaDeg is DATA, and
// MaxThetaDeg is the one constant that moves.
//
// **ANT-11 NARROWED THE REFUSAL AND DID NOT MOVE THE AXIS, AND THAT IS THE MEASURED OUTCOME RATHER
// THAN UNFINISHED WORK.** It measured the estimate that would have filled the lower hemisphere and
// found it INERT on every structure this kernel can produce a pattern for: the estimate's input is the
// pattern at grazing, and both element factors are identically zero there (PlanarFiniteGround, R-fg-4 —
// and see FarFieldElementFactors.At, which now states that limit explicitly because one spelling of it
// was a NaN). So MaxThetaDeg is still 90: extending the axis with nothing to fill it would restore
// exactly the half-plot of structural zeros §4 exists to prevent. **The staging is intact and it HELD**
// — the narrowing moved one predicate in ANT-5's registry and touched nothing in the picker, the
// exporter, the CLI or the two hemisphere notes ANT-7 and ANT-10 derive from this axis.
//
// ── 5. WHAT IS REFUSED BY NAME, AND WHY GUESSING WOULD BE WORSE THAN REFUSING ─────────────────
//
// Each of these is representable in the types and is genuinely not computed here. R-mom-17's shape:
// name the thing, name what it would take.
//
//   • A CUT (conformal) CELL. PlanarCell.Region means a boundary cell's metal is not its rectangle,
//     and the transform of a cut cell is not the rectangle's. Using the rectangle's would give a
//     smooth, plausible, WRONG far field — the exact failure mode this directory's CLAUDE.md warns
//     about for a neighbouring pole. PlanarBoundaryCells.Staircase (the default) produces a mesh
//     this can transform.
//   • (Until PCM-10, a VERTICAL basis. It radiates now — TM only, through a SERIES voltage source on
//     the TM line, with its own element factor (FarFieldElementFactors.Vertical), its own transform
//     (RooftopSpectrum.OfVertical) and its own oracle, a short vertical dipole in a grounded slab. What
//     is still refused is a vertical basis on a problem that declares no via: only a via selects the
//     general kernel that carries one, so such a mesh belongs to another structure.)
//   • A STACK THAT IS NOT PEC BELOW, or whose top termination is not an open AIR half-space. The
//     first is what §4's θ range rests on; the second is what makes η₀ and k₀ the right constants.
//
// ════════════════════════════════════════════════════════════════════════════════════════════════

using System.Numerics;
using NumFlat;

namespace CircuitRF.Engine.Mom;

/// <summary>
/// The directions a pattern is evaluated at. <b>θ is bounded by <see cref="MaxThetaDeg"/> and that
/// bound is DATA, not an assumption baked into the arithmetic</b> — see the file header §4 and
/// <c>brief-antenna-0-overview.md</c> §4's staged front-to-back refusal.
/// </summary>
/// <param name="ThetaDeg">Polar angle from the +z axis (the side the metal radiates into), degrees,
/// ascending.</param>
/// <param name="PhiDeg">Azimuth from the +x axis, degrees, ascending. The default sampling spans
/// <b>[0, 360)</b> and deliberately omits 360°, which is a duplicate of 0° — a duplicated node is a
/// double-counted sample in the hemisphere integral and a doubled point in a cut.</param>
public sealed record PlanarFarFieldGrid(IReadOnlyList<double> ThetaDeg, IReadOnlyList<double> PhiDeg)
{
    /// <summary>
    /// <b>90°, and this is the whole of §4's decision expressed as a number.</b> A finite-ground phase
    /// moves it to 180 when a lower hemisphere can actually be computed; nothing else changes.
    ///
    /// <para><b>ANT-11 deliberately left it at 90.</b> It is the phase that was to move it, and it
    /// measured its own estimate to be identically zero (<see cref="PlanarFiniteGround"/>, R-fg-4), so
    /// moving the constant would have padded the axis with the structural zeros §4 exists to keep out
    /// of a plot. Whoever computes a lower hemisphere moves this and narrows
    /// <see cref="PlanarFiniteGround.CanCorrect"/>; nothing else.</para>
    /// </summary>
    public const double MaxThetaDeg = 90.0;

    /// <summary>The upper hemisphere at a stated step, θ inclusive of both ends, φ over [0, 360).</summary>
    public static PlanarFarFieldGrid Hemisphere(double thetaStepDeg = 1.0, double phiStepDeg = 1.0)
    {
        if (!(thetaStepDeg > 0) || thetaStepDeg > MaxThetaDeg)
            throw new ArgumentOutOfRangeException(nameof(thetaStepDeg), thetaStepDeg,
                $"The θ step must be positive and no larger than {MaxThetaDeg}°.");
        if (!(phiStepDeg > 0) || phiStepDeg > 360.0)
            throw new ArgumentOutOfRangeException(nameof(phiStepDeg), phiStepDeg,
                "The φ step must be positive and no larger than 360°.");

        int nt = (int)Math.Round(MaxThetaDeg / thetaStepDeg);
        var theta = new double[nt + 1];
        for (int i = 0; i <= nt; i++) theta[i] = i == nt ? MaxThetaDeg : i * thetaStepDeg;

        int np = Math.Max(1, (int)Math.Round(360.0 / phiStepDeg));
        var phi = new double[np];
        for (int i = 0; i < np; i++) phi[i] = i * (360.0 / np);

        return new PlanarFarFieldGrid(theta, phi);
    }

    public int DirectionCount => ThetaDeg.Count * PhiDeg.Count;

    /// <summary>Row-major index into a [theta, phi] plane.</summary>
    public int IndexOf(int thetaIndex, int phiIndex) => thetaIndex * PhiDeg.Count + phiIndex;

    /// <summary>
    /// R-mom-17 on the grid itself: a θ beyond <see cref="MaxThetaDeg"/> is refused rather than
    /// filled with the structural zero the infinite ground plane puts there.
    /// </summary>
    public EmSuitability CanUse()
    {
        if (ThetaDeg.Count == 0 || PhiDeg.Count == 0)
            return EmSuitability.No("A far-field grid needs at least one θ and one φ.");
        for (int i = 0; i < ThetaDeg.Count; i++)
        {
            if (ThetaDeg[i] < 0 || ThetaDeg[i] > MaxThetaDeg)
                return EmSuitability.No(
                    $"θ = {ThetaDeg[i]:G6}° is outside 0…{MaxThetaDeg:F0}°. The ground plane and every " +
                    $"dielectric layer are laterally INFINITE in this analysis, so the field below the " +
                    $"plane is not small — it is identically zero by construction, and an axis padded " +
                    $"with those zeros would read as a measured front-to-back ratio. A finite ground " +
                    $"outline, and with it a θ axis to 180°, is a separate phase.");
            if (i > 0 && !(ThetaDeg[i] > ThetaDeg[i - 1]))
                return EmSuitability.No("The θ values must ascend and must not repeat.");
        }
        for (int i = 1; i < PhiDeg.Count; i++)
            if (!(PhiDeg[i] > PhiDeg[i - 1]))
                return EmSuitability.No("The φ values must ascend and must not repeat.");
        return EmSuitability.Yes;
    }
}

/// <summary>
/// One driven port's radiated field at one frequency, over one <see cref="PlanarFarFieldGrid"/>.
///
/// <para><b>The excitation is the same one <see cref="PlanarCurrentDensity"/> uses and for the same
/// reason</b>: ONE driven port, whose delta gap is held at 1 V while every other port's gap is held
/// at 0 V — exactly the excitation column <i>j</i> of <c>Y = BᵀZ⁻¹B</c> means. A pattern that
/// superposed every excitation would be a pattern of nothing.</para>
///
/// <para><b>The r-normalisation, stated once because nobody notices it in a plot.</b> The stored
/// value is <c>F = lim_{r→∞} r·e^{+jk₀r}·E</c>, in VOLTS — the field times r with the propagation
/// phase removed. It is not "E at 1 m": at 1 m from a 2 GHz antenna you are not in the far field,
/// and the two differ by a factor nobody sees until they compare against a measurement.</para>
/// </summary>
/// <param name="ETheta">F_θ per direction, row-major [theta, phi]. Volts.</param>
/// <param name="EPhi">F_φ per direction, row-major [theta, phi]. Volts.</param>
/// <param name="U">Radiation intensity <c>(|F_θ|² + |F_φ|²)/2η₀</c>, W/sr. Derived, but stored,
/// because every metric downstream reads it.</param>
public sealed record PlanarFarFieldPattern(
    PlanarFarFieldGrid     Grid,
    IReadOnlyList<Complex> ETheta,
    IReadOnlyList<Complex> EPhi,
    IReadOnlyList<double>  U,
    int                    DrivenPort,
    double                 FrequencyHz)
{
    /// <summary>
    /// <b>∫U dΩ over the upper hemisphere</b> — the power this pattern actually carries away,
    /// watts. Trapezoidal in θ with the sinθ Jacobian; in φ the rule is the periodic rectangle when
    /// the grid samples the whole circle uniformly (which is spectrally exact for a periodic
    /// integrand) and the trapezoid otherwise.
    ///
    /// <para><b>It is a quadrature over a sampled grid and therefore NOT exact</b>, unlike
    /// everything else in this file. On a 1°×1° grid it is worth ~1e-4 relative on a patch-sized
    /// pattern; a metric that needs better should say so and integrate on its own grid.</para>
    /// </summary>
    public double RadiatedPowerW => IntegrateU();

    private double IntegrateU()
    {
        int nt = Grid.ThetaDeg.Count, np = Grid.PhiDeg.Count;
        var wt = ThetaWeights();
        var wp = PhiWeights();
        double sum = 0;
        for (int it = 0; it < nt; it++)
        {
            double s = Math.Sin(Grid.ThetaDeg[it] * Math.PI / 180.0) * wt[it];
            if (s == 0) continue;
            double row = 0;
            for (int ip = 0; ip < np; ip++) row += U[Grid.IndexOf(it, ip)] * wp[ip];
            sum += s * row;
        }
        return sum;
    }

    /// <summary>brief-paa-7 — each grid direction's solid angle, row-major [theta, phi]: <see cref="RadiatedPowerW"/>'s own quadrature, sinθ
    /// included, so a sum of a pattern's U against these is that number.</summary>
    public static double[] SolidAngles(PlanarFarFieldGrid grid)
    {
        var probe = new PlanarFarFieldPattern(grid, [], [], [], 0, 0);
        var wt = probe.ThetaWeights();
        var wp = probe.PhiWeights();
        var w = new double[grid.DirectionCount];
        for (int it = 0; it < grid.ThetaDeg.Count; it++)
        {
            double s = Math.Sin(grid.ThetaDeg[it] * Math.PI / 180.0) * wt[it];
            for (int ip = 0; ip < grid.PhiDeg.Count; ip++) w[grid.IndexOf(it, ip)] = s * wp[ip];
        }
        return w;
    }

    private double[] ThetaWeights()
    {
        int n = Grid.ThetaDeg.Count;
        var w = new double[n];
        if (n == 1) { w[0] = 0; return w; }
        const double D = Math.PI / 180.0;
        for (int i = 0; i < n; i++)
        {
            double lo = i == 0     ? Grid.ThetaDeg[0]     : Grid.ThetaDeg[i - 1];
            double hi = i == n - 1 ? Grid.ThetaDeg[n - 1] : Grid.ThetaDeg[i + 1];
            w[i] = 0.5 * (hi - lo) * D;
        }
        return w;
    }

    private double[] PhiWeights()
    {
        int n = Grid.PhiDeg.Count;
        var w = new double[n];
        const double D = Math.PI / 180.0;
        if (n == 1) { w[0] = 2.0 * Math.PI; return w; }

        double step = Grid.PhiDeg[1] - Grid.PhiDeg[0];
        bool uniformCircle = step > 0 && Math.Abs(Grid.PhiDeg[^1] + step - (Grid.PhiDeg[0] + 360.0)) < 1e-9 * 360.0;
        for (int i = 1; i < n && uniformCircle; i++)
            uniformCircle = Math.Abs((Grid.PhiDeg[i] - Grid.PhiDeg[i - 1]) - step) < 1e-9 * 360.0;

        if (uniformCircle)
        {
            for (int i = 0; i < n; i++) w[i] = step * D;
            return w;
        }
        for (int i = 0; i < n; i++)
        {
            double lo = i == 0     ? Grid.PhiDeg[0]     : Grid.PhiDeg[i - 1];
            double hi = i == n - 1 ? Grid.PhiDeg[n - 1] : Grid.PhiDeg[i + 1];
            w[i] = 0.5 * (hi - lo) * D;
        }
        return w;
    }

    /// <summary>The largest |F| on the grid, volts — a pattern's own normalisation, which R-res-8
    /// requires be SHOWN rather than implied.</summary>
    public double PeakFieldV
    {
        get
        {
            double m = 0;
            for (int i = 0; i < U.Count; i++)
            {
                double e = ETheta[i].Magnitude * ETheta[i].Magnitude + EPhi[i].Magnitude * EPhi[i].Magnitude;
                if (e > m) m = e;
            }
            return Math.Sqrt(m);
        }
    }

    /// <summary>R-res-8 — the scale, its units, its normalisation and its θ range, as one line a
    /// panel or a CLI run prints verbatim.</summary>
    public string ScaleCaption =>
        $"Far field, port {DrivenPort} driven at 1 V, {SurfaceMesher.Eng(FrequencyHz)}Hz. " +
        $"E_θ and E_φ are r-normalised patterns (r·E with e^{{−jk₀r}} removed), peak " +
        $"{SurfaceMesher.Eng(PeakFieldV)}V; radiation intensity U peaks at " +
        $"{SurfaceMesher.Eng(PeakIntensityWPerSr)}W/sr and integrates to " +
        $"{SurfaceMesher.Eng(RadiatedPowerW)}W over the hemisphere. " + ThetaRangeNote;

    public double PeakIntensityWPerSr
    {
        get { double m = 0; foreach (double u in U) if (u > m) m = u; return m; }
    }

    /// <summary>§4's decision, worded once so the engine, the CLI and the Data Display cannot drift.</summary>
    public const string ThetaRangeNote =
        "θ spans 0…90° only: the ground plane and every dielectric layer are laterally infinite in " +
        "this analysis, so the field below the plane is not small but identically zero by " +
        "construction. An axis padded with those zeros would read as a measured front-to-back ratio.";
}

/// <summary>
/// <b>The 2-D Fourier transform of one rooftop, in closed form.</b> Treated exactly as L8c's six
/// inner integrals were: derived once, in one place, with its normalisation stated, and gated
/// against adaptive quadrature to 1e-12.
///
/// <para><b>The normalisation is L8c's own and must not be re-derived here.</b>
/// <c>PlanarBasisFunctions</c>' header records that a rooftop is normalised to UNIT TOTAL CURRENT
/// ACROSS ITS SHARED EDGE, so a basis coefficient <c>I_b</c> is in AMPERES and the basis function
/// itself is a sheet density in 1/m. The transform of <c>I_b f_b</c> is therefore in A·m — a current
/// MOMENT, the same dimension as the <c>Iℓ</c> of a Hertzian dipole. Getting this wrong gives a
/// pattern that is right in shape and wrong in level, which no plot reveals.</para>
/// </summary>
public static class RooftopSpectrum
{
    /// <summary>Below this |k·w| the elementary antiderivatives cancel to nothing and the series is
    /// used instead. At |k·w| = 1 the truncated series is good to ~1e-20 relative.</summary>
    internal const double SeriesThreshold = 1.0;
    private  const int    SeriesTerms     = 24;

    /// <summary><c>e^{jt}</c> without going through <see cref="Complex.Exp"/> for a purely imaginary
    /// argument.</summary>
    internal static Complex Cis(double t)
    {
        var (s, c) = Math.SinCos(t);
        return new Complex(c, s);
    }

    /// <summary>
    /// <c>∫₀^w s·e^{jks} ds</c> — the ramp factor, and the only place in this file where a formula
    /// has to be written twice.
    ///
    /// <para>The elementary form <c>w e^{jkw}/(jk) + (e^{jkw} − 1)/k²</c> is two terms of size
    /// <c>w/|k|</c> and <c>1/k²</c> whose difference is <c>w²/2</c>; at <c>|kw| = 1e-6</c> that is
    /// twelve digits gone, and a rooftop is ALWAYS electrically small, so the small-argument branch
    /// is the one production takes. The series is the definition integrated term by term and needs
    /// no special case at k = 0.</para>
    /// </summary>
    public static Complex Ramp(double k, double w)
    {
        double t = k * w;
        if (Math.Abs(t) <= SeriesThreshold)
        {
            // Σ_{n≥0} (jk)^n w^{n+2} / (n! (n+2))
            Complex term = w * w;                 // n = 0 numerator, before the 1/(n+2)
            Complex sum  = term / 2.0;
            for (int n = 1; n < SeriesTerms; n++)
            {
                term *= new Complex(0, t) / n;    // ×(jk w)/n, keeping the w^{n+2} growth in `term`
                sum  += term / (n + 2);
            }
            return sum;
        }
        Complex e = Cis(t);
        return -Complex.ImaginaryOne * w * e / k + (e - 1.0) / (k * k);
    }

    /// <summary>
    /// <c>∫_a^b e^{jkx} dx</c>, written as <c>(b−a)·e^{jk(a+b)/2}·sinc(k(b−a)/2)</c> so that the
    /// k → 0 limit is reached by a well-conditioned expression rather than by a guard.
    /// </summary>
    public static Complex Pulse(double k, double a, double b)
    {
        double len = b - a, half = 0.5 * k * len;
        double sinc = Math.Abs(half) < 1e-8 ? 1.0 - half * half / 6.0 : Math.Sin(half) / half;
        return len * sinc * Cis(k * 0.5 * (a + b));
    }

    /// <summary>
    /// <b><c>∫ f_b(r) e^{+j(k_x x + k_y y)} dS</c> — the transform of ONE rooftop, per ampere of its
    /// coefficient.</b> An x-directed rooftop is a triangle in x times a rectangle in y, so the
    /// transform is a product of two elementary factors; a y-directed one is the same with the axes
    /// exchanged.
    ///
    /// <para>Refuses a cut cell and a vertical basis BY NAME — see the file header §5. Both are
    /// checked again in <see cref="PlanarFarField.CanCompute"/> so a caller gets a verdict rather
    /// than an exception, but the refusal lives here too because this is the function that would
    /// otherwise return a plausible wrong number.</para>
    /// </summary>
    public static Complex Of(PlanarMesh mesh, PlanarBasis basis, double kx, double ky)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(basis);

        if (basis.Direction == PlanarBasisDirection.Z || basis.AttachesToGround)
            throw new ArgumentException("A vertical basis has no in-plane transform; it radiates through " +
                                        "RooftopSpectrum.OfVertical and FarFieldElementFactors.Vertical.", nameof(basis));

        // PCM-6 — a band basis is a vector over two polygons, not a triangle times a rectangle: OfEdge.
        if (basis.IsEdge)
            throw new ArgumentException("A band (edge) basis carries current in two directions; use RooftopSpectrum.OfEdge.",
                                        nameof(basis));

        var a = mesh.Cells[basis.CellA];
        var b = mesh.Cells[basis.CellB];
        if (a.IsCut || b.IsCut)
            throw new ArgumentException(PlanarFarField.CutCellRefusal, nameof(basis));

        // PMS-6 R-pms6-3 — a rooftop across a refinement step is a triangle times a rectangle over its two STRIPS: each
        // spans its block's full depth along the current and the segment across it, so the closed form below takes the
        // strips' own widths and areas. A whole-face rooftop — every tensor-grid one, and every one between two blocks
        // of one span — reads its cells exactly as it always did.
        if (basis.IsSegment)
        {
            var (sa, sb) = PlanarLocalGrid.Supports(mesh, basis);
            if (basis.Direction == PlanarBasisDirection.X)
                return Pulse(ky, sa.YMin, sa.YMax) * (Cis(kx * sa.XMin) * Ramp(kx, sa.XMax - sa.XMin) / sa.Area
                                                    + Cis(kx * sb.XMax) * Ramp(-kx, sb.XMax - sb.XMin) / sb.Area);
            return Pulse(kx, sa.XMin, sa.XMax) * (Cis(ky * sa.YMin) * Ramp(ky, sa.YMax - sa.YMin) / sa.Area
                                                + Cis(ky * sb.YMax) * Ramp(-ky, sb.YMax - sb.YMin) / sb.Area);
        }

        if (basis.Direction == PlanarBasisDirection.X)
        {
            // The pair shares the edge x = a.XMax = b.XMin and spans one row of the tensor grid, so
            // the two cells have the SAME y extent. Asserted rather than assumed: a merged cell
            // (R-cut-3) breaks it, and a silently mismatched row would be a smooth wrong answer.
            RequireSharedSpan(a.YMin, a.YMax, b.YMin, b.YMax, basis);
            Complex cross = Pulse(ky, a.YMin, a.YMax);
            return cross * (Cis(kx * a.XMin) * Ramp(kx, a.Width) / a.Area
                          + Cis(kx * b.XMax) * Ramp(-kx, b.Width) / b.Area);
        }

        RequireSharedSpan(a.XMin, a.XMax, b.XMin, b.XMax, basis);
        Complex crossX = Pulse(kx, a.XMin, a.XMax);
        return crossX * (Cis(ky * a.YMin) * Ramp(ky, a.Height) / a.Area
                       + Cis(ky * b.YMax) * Ramp(-ky, b.Height) / b.Area);
    }

    /// <summary>
    /// <b>PCM-10 R-pcm10-5 — the LATERAL transform of one vertical basis</b>, per ampere: the mean of e^{+jk·r} over where its
    /// current flows. A via basis carries a uniform current over its footprint cell (L9c), so this is the cell's two
    /// pulses over its area (over a band element's polygon for a post's vertical on the two-level band, BST-12); a WALL basis (PCM-7) carries it uniformly along its outline edge, so this is the mean over that
    /// segment. The z half is <see cref="FarFieldElementFactors.Vertical"/>'s.
    /// </summary>
    public static Complex OfVertical(PlanarMesh mesh, PlanarBasis basis, double kx, double ky)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(basis);
        if (basis.Direction != PlanarBasisDirection.Z)
            throw new ArgumentException("Not a vertical basis; use RooftopSpectrum.Vector.", nameof(basis));
        if (basis.IsWall)
        {
            var s0 = basis.EdgeStart!.Value;
            var s1 = basis.EdgeEnd!.Value;
            return Cis(kx * s0.X + ky * s0.Y) * Pulse(kx * (s1.X - s0.X) + ky * (s1.Y - s0.Y), 0.0, 1.0);
        }
        var c = mesh.Cells[basis.CellA];
        if (c.IsBand && c.Shape is { } shape && !c.IsCut)
        {
            // BST-12 — a post's vertical on the two-level band stands on a band element: the same uniform pulse, over its
            // polygon (PlanarPolygonSpectrum's F₀ about the centroid, moved to the origin)
            var ring = shape.Ring;
            var (ox, oy) = PlanarPolygonSpectrum.Centroid(ring);
            var (f0, _, _) = PlanarPolygonSpectrum.Moments(ring, ox, oy, kx, ky);
            return Cis(kx * ox + ky * oy) * f0 / c.Area;
        }
        if (c.IsCut || c.Shape is not null)
            throw new ArgumentException(PlanarFarField.CutCellRefusal, nameof(basis));
        return Pulse(kx, c.XMin, c.XMax) * Pulse(ky, c.YMin, c.YMax) / (c.Width * c.Height);
    }

    /// <summary>
    /// <b>PCM-6 R-pcm6-3 — the transform of one band (edge) basis</b>, per ampere: both halves are affine currents on
    /// polygons (<see cref="PlanarBasisFunctions.HalfSupports"/>), so the transform is a VECTOR, each half's
    /// <see cref="PlanarPolygonSpectrum.Affine"/>. A grid rooftop is a special case of the same thing and keeps
    /// <see cref="Of"/>, so a Manhattan mesh's pattern is bit-identical.
    /// </summary>
    public static (Complex X, Complex Y) OfEdge(PlanarBasisHalf a, PlanarBasisHalf b, double kx, double ky)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var (ax, ay) = PlanarPolygonSpectrum.Affine(a.Ring, a.Current, kx, ky);
        var (bx, by) = PlanarPolygonSpectrum.Affine(b.Ring, b.Current, kx, ky);
        return (ax + bx, ay + by);
    }

    /// <summary>
    /// <b>PCM-6 — any horizontal basis's transform as a vector</b>: a grid rooftop's <see cref="Of"/> along its own axis,
    /// a band basis's <see cref="OfEdge"/>. <paramref name="halves"/> is the band basis's
    /// <see cref="PlanarBasisFunctions.HalfSupports"/>, when the caller has it cached.
    /// </summary>
    public static (Complex X, Complex Y) Vector(PlanarMesh mesh, PlanarBasis basis, double kx, double ky,
                                                (PlanarBasisHalf A, PlanarBasisHalf B)? halves = null)
    {
        if (basis.IsEdge)
        {
            var (a, b) = halves ?? PlanarBasisFunctions.HalfSupports(mesh, basis);
            return OfEdge(a, b, kx, ky);
        }
        var s = Of(mesh, basis, kx, ky);
        return basis.Direction == PlanarBasisDirection.X ? (s, Complex.Zero) : (Complex.Zero, s);
    }

    /// <summary>Every band basis's two halves, by basis index (null entries for grid bases), or null on a mesh with no
    /// band — what a transform over many directions caches once.</summary>
    public static (PlanarBasisHalf A, PlanarBasisHalf B)?[]? EdgeHalves(PlanarMesh mesh)
    {
        (PlanarBasisHalf A, PlanarBasisHalf B)?[]? h = null;
        for (int b = 0; b < mesh.Bases.Count; b++)
            if (mesh.Bases[b].IsEdge)
            {
                h ??= new (PlanarBasisHalf, PlanarBasisHalf)?[mesh.Bases.Count];
                h[b] = PlanarBasisFunctions.HalfSupports(mesh, mesh.Bases[b]);
            }
        return h;
    }

    /// <summary>PCM-10 R-pcm10-5 — every WALL basis's foot fans (<see cref="PlanarBasisFunctions.WallFeet"/>), by basis
    /// index (null for every other basis), or null on a mesh with no wall: a wall's horizontal current, which transforms on
    /// its foot's level like a band half.</summary>
    public static PlanarBasisHalf[]?[]? WallFeet(PlanarMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        PlanarBasisHalf[]?[]? f = null;
        for (int b = 0; b < mesh.Bases.Count; b++)
            if (mesh.Bases[b].IsWall)
            {
                f ??= new PlanarBasisHalf[]?[mesh.Bases.Count];
                f[b] = PlanarBasisFunctions.WallFeet(mesh, mesh.Bases[b]);
            }
        return f;
    }

    /// <summary>
    /// <b>The plain grid rooftops of a mesh, planned once for many directions.</b> <see cref="Of"/>'s tensor-grid branch is
    /// a product of factors that each depend on the direction and on ONE thing of the mesh: a cell edge's coordinate (the
    /// phase <c>Cis</c>), a cell's length along the current (<see cref="Ramp"/>, a 24-term series below
    /// <see cref="SeriesThreshold"/>, which is every cell of a mesh finer than λ/6) or a cell's transverse extent
    /// (<see cref="Pulse"/>). A grid repeats those values along every row and column, so a mesh has few distinct ones.
    /// <see cref="At"/> evaluates each factor once per distinct value for one direction and <see cref="Spectrum"/>
    /// combines them exactly as <see cref="Of"/> does: the same functions of the same arguments, multiplied and added
    /// in the same order, so the spectrum is the same bit for bit. Values are keyed by their bits, so +0 and −0 stay
    /// apart. A basis <see cref="Of"/> takes by any other branch (a segment, a band or vertical basis, a cut cell, a pair
    /// that fails the shared-span check) is not planned and keeps calling <see cref="Of"/>.
    /// </summary>
    internal sealed class GridPlan
    {
        // Per basis: the slot of its lower and upper phase coordinate, of its two cells' lengths and of its
        // transverse extent in the factor arrays of its own axis; _lo[b] < 0 when the basis is not planned.
        private readonly int[] _lo, _hi, _lenLo, _lenHi, _cross;
        private readonly double[] _areaLo, _areaHi;
        private readonly bool[] _alongX;
        private readonly double[] _xs, _ys, _widths, _heights;
        private readonly (double Lo, double Hi)[] _xSpans, _ySpans;

        /// <summary>One direction's factors, per distinct value. One per thread: <see cref="At"/> overwrites it.</summary>
        internal sealed class Factors(GridPlan p)
        {
            internal readonly Complex[] CisX = new Complex[p._xs.Length], CisY = new Complex[p._ys.Length];
            internal readonly Complex[] RampX = new Complex[p._widths.Length], RampMinusX = new Complex[p._widths.Length];
            internal readonly Complex[] RampY = new Complex[p._heights.Length], RampMinusY = new Complex[p._heights.Length];
            internal readonly Complex[] PulseX = new Complex[p._xSpans.Length], PulseY = new Complex[p._ySpans.Length];
        }

        internal GridPlan(PlanarMesh mesh)
        {
            int n = mesh.Bases.Count;
            _lo = new int[n]; _hi = new int[n]; _lenLo = new int[n]; _lenHi = new int[n]; _cross = new int[n];
            _areaLo = new double[n]; _areaHi = new double[n]; _alongX = new bool[n];
            var xs = new Dictionary<long, int>(); var ys = new Dictionary<long, int>();
            var ws = new Dictionary<long, int>(); var hs = new Dictionary<long, int>();
            var xSpans = new Dictionary<(long, long), int>(); var ySpans = new Dictionary<(long, long), int>();
            var xv = new List<double>(); var yv = new List<double>(); var wv = new List<double>(); var hv = new List<double>();
            var xsv = new List<(double, double)>(); var ysv = new List<(double, double)>();
            static int Slot(Dictionary<long, int> d, List<double> v, double x)
            {
                long k = BitConverter.DoubleToInt64Bits(x);
                if (!d.TryGetValue(k, out int i)) { d[k] = i = v.Count; v.Add(x); }
                return i;
            }
            static int SpanSlot(Dictionary<(long, long), int> d, List<(double, double)> v, double lo, double hi)
            {
                var k = (BitConverter.DoubleToInt64Bits(lo), BitConverter.DoubleToInt64Bits(hi));
                if (!d.TryGetValue(k, out int i)) { d[k] = i = v.Count; v.Add((lo, hi)); }
                return i;
            }
            for (int b = 0; b < n; b++)
            {
                _lo[b] = -1;
                var basis = mesh.Bases[b];
                if (basis.Direction is not (PlanarBasisDirection.X or PlanarBasisDirection.Y) || basis.AttachesToGround
                    || basis.IsSegment) continue;
                var a = mesh.Cells[basis.CellA];
                var c = mesh.Cells[basis.CellB];
                if (a.IsCut || c.IsCut) continue;
                bool x = basis.Direction == PlanarBasisDirection.X;
                if (x ? !SharesSpan(a.YMin, a.YMax, c.YMin, c.YMax) : !SharesSpan(a.XMin, a.XMax, c.XMin, c.XMax)) continue;
                _alongX[b] = x;
                _areaLo[b] = a.Area;
                _areaHi[b] = c.Area;
                if (x)
                {
                    _lo[b] = Slot(xs, xv, a.XMin); _hi[b] = Slot(xs, xv, c.XMax);
                    _lenLo[b] = Slot(ws, wv, a.Width); _lenHi[b] = Slot(ws, wv, c.Width);
                    _cross[b] = SpanSlot(ySpans, ysv, a.YMin, a.YMax);
                }
                else
                {
                    _lo[b] = Slot(ys, yv, a.YMin); _hi[b] = Slot(ys, yv, c.YMax);
                    _lenLo[b] = Slot(hs, hv, a.Height); _lenHi[b] = Slot(hs, hv, c.Height);
                    _cross[b] = SpanSlot(xSpans, xsv, a.XMin, a.XMax);
                }
            }
            _xs = [.. xv]; _ys = [.. yv]; _widths = [.. wv]; _heights = [.. hv];
            _xSpans = [.. xsv]; _ySpans = [.. ysv];
        }

        /// <summary>Whether basis <paramref name="b"/> is read from the plan rather than from <see cref="Of"/>.</summary>
        internal bool Planned(int b) => _lo[b] >= 0;

        /// <summary>Fills <paramref name="f"/> with one direction's factors — <see cref="Of"/>'s calls, once per value.</summary>
        internal void At(Factors f, double kx, double ky)
        {
            for (int i = 0; i < _xs.Length; i++) f.CisX[i] = Cis(kx * _xs[i]);
            for (int i = 0; i < _ys.Length; i++) f.CisY[i] = Cis(ky * _ys[i]);
            for (int i = 0; i < _widths.Length; i++) { f.RampX[i] = Ramp(kx, _widths[i]); f.RampMinusX[i] = Ramp(-kx, _widths[i]); }
            for (int i = 0; i < _heights.Length; i++) { f.RampY[i] = Ramp(ky, _heights[i]); f.RampMinusY[i] = Ramp(-ky, _heights[i]); }
            for (int i = 0; i < _ySpans.Length; i++) f.PulseY[i] = Pulse(ky, _ySpans[i].Lo, _ySpans[i].Hi);
            for (int i = 0; i < _xSpans.Length; i++) f.PulseX[i] = Pulse(kx, _xSpans[i].Lo, _xSpans[i].Hi);
        }

        /// <summary><see cref="Of"/> for a planned basis, from the factors <see cref="At"/> filled for the direction.</summary>
        internal Complex Spectrum(Factors f, int b) => _alongX[b]
            ? f.PulseY[_cross[b]] * (f.CisX[_lo[b]] * f.RampX[_lenLo[b]] / _areaLo[b]
                                   + f.CisX[_hi[b]] * f.RampMinusX[_lenHi[b]] / _areaHi[b])
            : f.PulseX[_cross[b]] * (f.CisY[_lo[b]] * f.RampY[_lenLo[b]] / _areaLo[b]
                                   + f.CisY[_hi[b]] * f.RampMinusY[_lenHi[b]] / _areaHi[b]);
    }

    /// <summary><see cref="RequireSharedSpan"/>'s test, without the refusal.</summary>
    private static bool SharesSpan(double aLo, double aHi, double bLo, double bHi)
    {
        double scale = Math.Max(aHi - aLo, bHi - bLo);
        return Math.Abs(aLo - bLo) <= 1e-9 * scale && Math.Abs(aHi - bHi) <= 1e-9 * scale;
    }

    private static void RequireSharedSpan(double aLo, double aHi, double bLo, double bHi,
                                          PlanarBasis basis)
    {
        double scale = Math.Max(aHi - aLo, bHi - bLo);
        if (Math.Abs(aLo - bLo) <= 1e-9 * scale && Math.Abs(aHi - bHi) <= 1e-9 * scale) return;
        throw new ArgumentException(
            $"The two cells of this {basis.Direction} rooftop do not span the same transverse extent " +
            $"([{aLo:G6}, {aHi:G6}] against [{bLo:G6}, {bHi:G6}]), so it is not the product of a " +
            $"triangle and a rectangle and this closed form does not describe it. That happens when " +
            $"cells have been MERGED, which only the conformal boundary-cell path does — and that " +
            $"path is already refused by name.", nameof(basis));
    }
}

/// <summary>
/// <b>The layered-medium element factors — the whole of what the far field needs from the Green's
/// function, at one k_ρ per direction.</b> See the file header for the derivation and for why
/// neither expression may be written with a 1/cosθ in it.
///
/// <para><b>Which spectral kernel is used is <see cref="PlanarProblem.RequiresGeneralKernel"/>'s
/// decision and not this class's</b> (R-ant-2). That is the single place the FILL makes the same
/// choice, and a far field that re-derived it could disagree with the currents it is transforming —
/// silently, and only on a stratified stack.</para>
/// </summary>
public sealed class FarFieldElementFactors
{
    private readonly SpectralGreens?        _slab;
    private readonly LayeredSpectralGreens? _general;
    private readonly double[]               _levelZ;
    private readonly bool[]                 _levelIsAtTop;
    private readonly double                 _observeZ;

    /// <summary>η₀ = µ₀c₀, formed from the two constants that are exact rather than from 376.73.</summary>
    public const double Eta0 = EmConstants.Mu0 * EmConstants.C0;

    public double K0 { get; }
    public double FrequencyHz { get; }

    /// <summary>Whether the GENERAL stratified kernel is in use — and it must equal
    /// <c>problem.RequiresGeneralKernel</c>, which is asserted.</summary>
    public bool IsGeneral => _general is not null;

    /// <summary>The conductor levels' heights, in the stack's own z.</summary>
    public IReadOnlyList<double> LevelZ => _levelZ;

    private FarFieldElementFactors(SpectralGreens? slab, LayeredSpectralGreens? general,
                                   double[] levelZ, bool[] atTop, double observeZ, double k0, double fHz)
    {
        _slab = slab; _general = general; _levelZ = levelZ; _levelIsAtTop = atTop;
        _observeZ = observeZ; K0 = k0; FrequencyHz = fHz;
    }

    public static FarFieldElementFactors For(PlanarProblem problem, double fHz)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var ok = PlanarFarField.CanComputeMedium(problem, fHz);
        if (!ok.Ok) throw new ArgumentException(ok.Reason);

        var levels = PlanarLevels.From(problem);
        var z = new double[problem.Layers.Count];
        for (int i = 0; i < z.Length; i++) z[i] = levels.Of(i);

        if (!problem.RequiresGeneralKernel)
        {
            var g = new SpectralGreens(problem.Slab, fHz);
            // L8's D2: the one-slab kernel's Γ is referred to the metal plane z = h, and D2 puts the
            // single conductor level there. PlanarKernel.CanSolve has already refused anything else.
            return new FarFieldElementFactors(g, null, z, [true], problem.Slab.HeightM, g.K0, fHz);
        }

        var stack   = problem.EffectiveStack;
        var layered = new LayeredSpectralGreens(stack, fHz);
        var atTop   = new bool[z.Length];
        for (int i = 0; i < z.Length; i++)
            atTop[i] = Math.Abs(z[i] - stack.TopZ) <= 1e-12 * Math.Max(1.0, stack.TopZ);

        // The observation height. ANY height in the top half-space above every source gives the same
        // element factor — the wave there is purely up-going and the propagator is removed EXACTLY —
        // so this is a choice of conditioning, not of physics. One free-space radian above the stack
        // keeps every factor unimodular for the propagating k_ρ ≤ k₀ the far field is made of, and it
        // is strictly ABOVE the top interface, which matters: the line CURRENT is discontinuous at a
        // shunt source and I_i(z′|z′) is its two-sided average, not the up-going wave.
        double observeZ = stack.TopZ + 1.0 / layered.K0;
        return new FarFieldElementFactors(null, layered, z, atTop, observeZ, layered.K0, fHz);
    }

    /// <summary>
    /// <c>(f_TM, f_TE)</c> for one direction and one conductor level. Both are dimensionless and
    /// both are finite at θ = 90°.
    ///
    /// <para><b>The two f_TE spellings, and why the choice between them is forced.</b> The general
    /// kernel returns V and I from one cascade traversal, but it forms the region's characteristic
    /// impedance explicitly on exactly one of the two paths: <c>Z^h = ωµ/k_z</c> multiplies the
    /// SAME-region voltage and divides the CROSS-region current, and it is infinite at grazing. So
    /// the same-region case (metal on the stack's top surface) reads f_TE off the CURRENT — which
    /// LineResponse computes with no impedance at all — and the cross-region case (a buried or
    /// covered level) reads it off the VOLTAGE, whose cross-region path never divides by the top
    /// region's Z either. The two spellings are algebraically identical and are gated against each
    /// other away from grazing.</para>
    /// </summary>
    /// <summary>
    /// <b>ANT-11 / R-fg-4 — EXACT GRAZING, WHERE BOTH FACTORS ARE ZERO AND ONE SPELLING WAS A NaN.</b>
    ///
    /// <para>At θ = 90° the upper half-space's TM characteristic IMPEDANCE vanishes (Z^e = k_z0/ωε) and
    /// its TE characteristic ADMITTANCE vanishes (Y^h = k_z0/ωµ), so a HORIZONTAL current at any height
    /// drives zero voltage into the first and zero current into the second: <b>both element factors are
    /// identically zero there, in all four combinations of kernel and level position.</b> In the
    /// one-slab spelling that reads as cos θ·(1 + Γ^e) = 0·2 and (1 + Γ^h) = 1 + (−1); in the general
    /// spelling it is the same statement about the cascade's terminating region. It is a theorem about
    /// the geometry rather than a numerical accident, and it is why ANT-11's edge-diffraction estimate
    /// was refused — see <see cref="PlanarFiniteGround"/>.</para>
    ///
    /// <para><b>It is written as an explicit limit because one of those four combinations produced a
    /// NaN.</b> A BURIED level over a stratified stack reads f_TM off the CROSS-REGION voltage, whose
    /// generalised transmission factor is <c>2/((1+Γ) + (Z_a/Z_b)(1−Γ))</c> — and at grazing Z_b is the
    /// top region's vanishing TM impedance, so the ratio is a division by exact zero. <c>ZRatio</c> is
    /// cross-multiplied precisely so a vanishing or diverging Z cannot produce a NaN, but the
    /// transmission factor then divides by it again and the guard is lost. The limit is zero, the
    /// arithmetic said NaN, and <b>θ = 90° is the last row of the DEFAULT hemisphere grid</b>: it
    /// poisoned <c>U</c>, then <c>RadiatedPowerW</c>, then every metric built on either — directivity,
    /// both gains, efficiency and beamwidth all read NaN, with only the scale caption's "integrates to
    /// NaNW" to say so. Measured on a 203.2 µm + 500 µm stack at 1.74 GHz (ANT-11's own harness).</para>
    ///
    /// <para><b>THE TEST IS ON THE SINE, NOT ON THE COSINE, AND THAT IS THE TRAP.</b> The obvious
    /// guard — cos θ being exactly zero — never fires: θ = 90° arrives as <c>90 * Math.PI / 180</c>,
    /// which is <c>Math.PI / 2</c> exactly, and <c>Math.Cos(Math.PI / 2)</c> is <b>6.1e-17</b>, because
    /// π/2 is not representable. <c>Math.Sin(Math.PI / 2)</c> IS exactly 1.0, so the degeneracy has to
    /// be detected in the SPECTRAL variable it actually lives in: k_ρ reaching k₀, which is what makes
    /// the top region's k_z0 exactly zero and is the only condition either kernel is singular at.
    /// A first attempt used the cosine, changed nothing at all, and the NaN survived it — which is why
    /// §B's regression test asserts the whole chain is finite rather than only that the guard exists.</para>
    ///
    /// <para>Every other angle takes the arithmetic unchanged, bit for bit. Nothing is clamped and
    /// nothing is approximated — off grazing the values are finite and correct, and they approach this
    /// zero linearly in cos θ (measured 3.49e-3 at 89.9° against 3.49e-4 at 89.99°).</para>
    /// </summary>
    public (Complex Tm, Complex Te) At(double thetaRad, int layerIndex)
    {
        double sin = Math.Sin(thetaRad), cos = Math.Cos(thetaRad);
        double kRho = K0 * sin, kz0 = K0 * cos;
        double zp = _levelZ[layerIndex];

        if (sin >= 1.0) return (Complex.Zero, Complex.Zero);

        if (_slab is { } s)
        {
            // f_TM = cosθ(1 + Γ^e)e^{+jk_z0 h},  f_TE = (1 + Γ^h)e^{+jk_z0 h}.
            // Γ is SpectralGreens' own, referred to the metal plane (KernelAtHeights' image term is
            // e^{−jk_z0(z + z′ − 2h)}), and the e^{+jk_z0 h} moves the phase reference to z = 0.
            Complex phase = RooftopSpectrum.Cis(kz0 * zp);
            return (cos * (1.0 + s.ReflectionTm(kRho)) * phase,
                          (1.0 + s.ReflectionTe(kRho)) * phase);
        }

        var g = _general!;
        Complex w  = kRho * kRho;
        Complex up = RooftopSpectrum.Cis(kz0 * _observeZ);

        Complex ve = g.Voltage(SurfaceWavePolarization.Tm, w, _observeZ, zp);
        Complex tm = 2.0 * ve * up / Eta0;

        Complex te = _levelIsAtTop[layerIndex]
            ? 2.0 * g.Current(SurfaceWavePolarization.Te, w, _observeZ, zp) * up
            : 2.0 * cos * g.Voltage(SurfaceWavePolarization.Te, w, _observeZ, zp) * up / Eta0;

        return (tm, te);
    }

    /// <summary>
    /// <b>PCM-10 R-pcm10-5 — the element factor of a VERTICAL current</b>, integrated over its span: <c>∫ f_z(θ, z′) dz′</c>
    /// from <paramref name="zLo"/> to <paramref name="zHi"/>, in metres, so that <c>F_θ = −(jk₀η₀/4π)·Ĩ_z·∫f_z dz′</c> for a
    /// uniform current Ĩ_z (the basis's LATERAL transform times its current) and <c>F_φ = 0</c>.
    ///
    /// <para>A z-directed current drives the TM line through a SERIES voltage source <c>v^e = k_ρĴ_z/(ωε(z′))</c> (the
    /// line equations in <see cref="LayeredSpectralGreens"/>), so in the top half-space <c>Ẽ_u = v^e·V_v^e(z|z′)</c> and,
    /// the wave being purely up-going there, <c>Ẽ_z = −(k_ρ/k_z0)Ẽ_u</c> and <c>Ẽ_θ = Ẽ_u/cos θ</c>, exactly as for a
    /// horizontal current (the file header §1). Stationary phase (§2) then gives
    /// <c>f_z = −2 sin θ · V_v^e(z_obs|z′) e^{+jk_z0 z_obs} / ε*_r(z′)</c>, with <c>k_ρ/(ωε₀η₀) = sin θ</c>. Nothing is
    /// divided by cos θ. In free space <c>V_v = ½e^{−jk₀cosθ(z−z′)}</c> above the source and this is <c>−sin θ·e^{+jk_z0z′}</c>,
    /// the short dipole's own pattern, sign included.</para>
    ///
    /// <para>The series source sees the permittivity of the region it sits in, so the span is split at every interface it
    /// crosses and each piece integrated with its own ε. Only the general kernel carries a vertical current (a via is what
    /// makes <see cref="PlanarProblem.RequiresGeneralKernel"/> true), so there is no one-slab spelling.</para>
    ///
    /// <para><b>Grazing.</b> At k_ρ = k₀ the top region's TM characteristic impedance is zero, so no voltage reaches it
    /// from a source in any region where k_z ≠ 0: the factor is zero, as both horizontal ones are (R-fg-4) — unless the
    /// whole medium is free space, where the source's own line is a short of the same kind and the limit is the bare
    /// image's <c>−2</c> per metre. Both are written out, on the sine, for the reason <see cref="At"/> gives.</para>
    /// </summary>
    public Complex Vertical(double thetaRad, double zLo, double zHi)
    {
        var g = _general ?? throw new InvalidOperationException(
            "A vertical current is carried only by the general kernel: a via makes PlanarProblem.RequiresGeneralKernel true.");
        double sin = Math.Sin(thetaRad), cos = Math.Cos(thetaRad);
        double kRho = K0 * sin, kz0 = K0 * cos;
        var stack = g.Stack;

        if (sin >= 1.0)
        {
            for (int r = 0; r < stack.RegionCount; r++)
                if (g.RegionWavenumberSquared(r) != K0 * (Complex)K0) return Complex.Zero;
            return -2.0 * (zHi - zLo);
        }

        Complex w  = kRho * kRho;
        Complex up = RooftopSpectrum.Cis(kz0 * _observeZ);
        Complex sum = Complex.Zero;
        foreach (var (z, wt, eps) in PlanarVerticalSpans.Rule(g, zLo, zHi))
            sum += wt * g.SeriesVoltage(SurfaceWavePolarization.Tm, w, _observeZ, z) / eps;
        return -2.0 * sin * up * sum;
    }
}

/// <summary>
/// <b>PCM-10 R-pcm10-5 — the z spans a mesh's vertical bases occupy</b>, and the quadrature over one. A via basis runs between
/// two consecutive levels and a ground attachment from the ground to its level (<c>PlanarFill</c>'s own span rule), and a
/// wall the same; a board's vias share a handful of spans, so the far field and the surface-wave residues integrate each
/// span once and weigh every basis on it by its lateral transform.
/// </summary>
internal sealed class PlanarVerticalSpans
{
    /// <summary>Gauss nodes per dielectric region a span crosses. The integrand is a sum of e^{±jk_z z′} in each region; at
    /// 12 nodes a phase of k_z·t = 3 is integrated to round-off, and a region that thick is far past
    /// <see cref="PlanarLevels.MaxElectricalLength"/>.</summary>
    public const int NodesPerRegion = 12;

    public IReadOnlyList<(double Lo, double Hi)> Spans { get; }

    /// <summary>By basis index: the span's index, or −1 for a horizontal basis.</summary>
    public int[] SpanOfBasis { get; }

    private PlanarVerticalSpans(List<(double, double)> spans, int[] of) { Spans = spans; SpanOfBasis = of; }

    /// <summary>The spans of <paramref name="mesh"/>'s vertical bases, or null when it has none — the case every
    /// via-free mesh is in, and the one whose arithmetic must not move.</summary>
    public static PlanarVerticalSpans? For(PlanarProblem problem, PlanarMesh mesh)
    {
        int[]? of = null;
        var spans = new List<(double, double)>();
        var levels = PlanarLevels.From(problem);
        for (int b = 0; b < mesh.Bases.Count; b++)
        {
            var bs = mesh.Bases[b];
            if (bs.Direction != PlanarBasisDirection.Z) continue;
            if (of is null) { of = new int[mesh.Bases.Count]; Array.Fill(of, -1); }
            var span = bs.AttachesToGround ? (levels.GroundZ, levels.Of(bs.LayerIndex))
                                           : (levels.Of(bs.LayerIndex), levels.Of(bs.LayerIndex + 1));
            int k = spans.IndexOf(span);
            if (k < 0) { k = spans.Count; spans.Add(span); }
            of[b] = k;
        }
        return of is null ? null : new PlanarVerticalSpans(spans, of);
    }

    /// <summary>The span [lo, hi] as Gauss nodes split at every interface it crosses: each node's height, its weight in
    /// metres, and the complex relative permittivity of the region it sits in — what the series source divides by.</summary>
    public static List<(double Z, double W, Complex Eps)> Rule(LayeredSpectralGreens g, double lo, double hi)
    {
        var (x, wt) = Legendre.Nodes(NodesPerRegion);
        var stack = g.Stack;
        var rule = new List<(double, double, Complex)>();
        double a = lo;
        while (a < hi)
        {
            double b = hi;
            foreach (double zi in stack.InterfaceZ)
                if (zi > a && zi < b) b = zi;
            double half = 0.5 * (b - a), mid = 0.5 * (a + b);
            Complex eps = g.RegionEpsR(stack.RegionOf(mid));
            for (int i = 0; i < x.Length; i++) rule.Add((mid + half * x[i], wt[i] * half, eps));
            a = b;
        }
        return rule;
    }
}

/// <summary>Which directions to evaluate, and at which swept points.</summary>
/// <param name="Grid">Null takes <see cref="PlanarFarFieldGrid.Hemisphere()"/>, a 1°×1° hemisphere.</param>
/// <param name="FrequenciesHz">
/// Which swept points to produce a pattern at; the nearest actual point is used for each. Null or
/// empty takes the single point <see cref="PlanarSolveSettings.CurrentDensityFrequencyHz"/> already
/// selects, so a run that asks for a pattern and says nothing else gets one where the user is
/// already looking. <b>The freq axis is data</b> — a metric-versus-frequency phase widens this list,
/// not the cube's shape.
/// </param>
/// <param name="Metrics">
/// <b>ANT-5 — how the metrics are tuned, and there is deliberately no switch to turn them OFF.</b>
/// Null takes <see cref="PlanarMetricSettings.Default"/>. Every metric is a post-process of a pattern
/// the run has already paid for, the whole registry costs a fraction of one frequency point's own
/// solve, and a pattern with no numbers attached is half an answer — so the only things this selects
/// are which beamwidth cuts to take and how finely to sample the surface-wave azimuth.
/// </param>
public sealed record PlanarFarFieldSettings(
    PlanarFarFieldGrid?    Grid          = null,
    IReadOnlyList<double>? FrequenciesHz = null,
    PlanarMetricSettings?  Metrics       = null)
{
    public static readonly PlanarFarFieldSettings Default = new();
    public PlanarFarFieldGrid EffectiveGrid => Grid ?? PlanarFarFieldGrid.Hemisphere();
    public PlanarMetricSettings EffectiveMetrics => Metrics ?? PlanarMetricSettings.Default;
}

/// <summary>Every pattern one sweep produced, on one grid, with the axes the DataSet cubes carry.</summary>
/// <param name="Patterns">Row-major <c>[freq, port]</c>.</param>
public sealed record PlanarFarFieldSet(
    PlanarFarFieldGrid                   Grid,
    IReadOnlyList<double>                FrequenciesHz,
    IReadOnlyList<int>                   PortNumbers,
    IReadOnlyList<PlanarFarFieldPattern> Patterns)
{
    public PlanarFarFieldPattern At(int freqIndex, int portIndex) =>
        Patterns[freqIndex * PortNumbers.Count + portIndex];
}

/// <summary>
/// ANT-4's entry point: basis currents in, an r-normalised pattern out. See the file header for the
/// derivation, the phase reference, the θ-range decision and the four things refused by name.
/// </summary>
public static class PlanarFarField
{
    /// <summary>The group name the diagnostics cubes land under — <b>not "planar"</b>, which carries
    /// kernel B's per-port de-embedding scalars and would make a Data Display trace mean two things.</summary>
    public const string Group = "farfield";

    internal const string CutCellRefusal =
        "This mesh has CONFORMAL (cut) boundary cells, and the far field does not transform one. A " +
        "cut cell's metal is not its rectangle, so the rectangle's Fourier transform is not its own " +
        "— using it would give a smooth, plausible, WRONG pattern rather than a visible failure, " +
        "which is exactly the class of error conformal cells were added to remove elsewhere. Mesh " +
        "with PlanarBoundaryCells.Staircase (the default) to get a pattern; the cut-cell transform " +
        "is a separate piece of work and is named as not built.";

    internal const string VerticalBasisRefusal =
        "This mesh carries VERTICAL (via or ground-attachment) current, but its problem declares no via, so the far " +
        "field was given a mesh of a different structure. A vertical current radiates through the general layered " +
        "kernel, which a via is what selects (PlanarProblem.RequiresGeneralKernel); mesh the problem that has the vias.";

    /// <summary>
    /// The medium half of the verdict — everything that can be asked of the problem alone, which is
    /// what <see cref="FarFieldElementFactors.For"/> needs and what a caller can check before it has
    /// a mesh.
    /// </summary>
    public static EmSuitability CanComputeMedium(PlanarProblem problem, double fHz)
    {
        ArgumentNullException.ThrowIfNull(problem);
        if (!(fHz > 0))
            return EmSuitability.No($"Frequency {fHz} Hz; a far field needs f > 0.");

        var stack = problem.EffectiveStack;

        if (stack.Top.Kind != TerminationKind.HalfSpace)
            return EmSuitability.No(
                $"The stack is closed above by a {stack.Top} and there is no upper half-space for a " +
                $"far field to exist in. A radiating structure needs an open top; that is what makes " +
                $"the radiation condition exact in this kernel and it is not an approximation that " +
                $"can be relaxed here.");

        var top = stack.MaterialOfRegion(stack.RegionCount - 1);
        if (Math.Abs(top.EpsR - 1.0) > 1e-12 || Math.Abs(top.MuR - 1.0) > 1e-12 || top.TanD != 0)
            return EmSuitability.No(
                $"The top half-space is not free space (εᵣ = {top.EpsR:G6}, µᵣ = {top.MuR:G6}, " +
                $"tanδ = {top.TanD:G6}). The far field is written in k₀ and η₀ — the wavenumber and " +
                $"wave impedance of the medium the observer stands in — and a pattern computed with " +
                $"free-space constants in a dielectric half-space would be wrong in level and in " +
                $"beamwidth without being wrong in shape. A structure radiating into a dielectric " +
                $"half-space is not built.");

        // CL4 — a CONDUCTING floor keeps the hemisphere. What the θ range rests on is the floor
        // being OPAQUE, not on it being perfect: a Leontovich surface impedance replaces everything
        // below z = 0 with a boundary condition and computes no transmitted field at all, so the
        // model still has no lower half-space and the pattern over 0…90° is still the whole of what
        // it radiates. A PMC or an open half-space genuinely radiates downward and is still refused.
        if (!stack.Bottom.IsConductor)
            return EmSuitability.No(
                $"The stack is terminated below by a {stack.Bottom} rather than by a ground plane. " +
                $"The θ axis spans 0…90° BECAUSE the plane is a laterally infinite conductor " +
                $"and there is therefore no field below it; a stack that is open or magnetic below " +
                $"radiates into the lower half-space and this analysis does not compute that half. " +
                $"It is refused rather than reported over half a sphere, because a pattern missing " +
                $"the half it should have is a front-to-back ratio nobody can see is a fiction.");

        var kernelOk = problem.RequiresGeneralKernel
            ? LayeredSpectralGreens.CanSolveAt(stack, fHz)
            : SpectralGreens.CanSolveAt(problem.Slab, fHz);
        return kernelOk;
    }

    /// <summary>
    /// R-mom-17 in full: the medium, the grid and the MESH. Every refusal here names a configuration
    /// that is representable in the types and genuinely not computed, and names what it would take.
    /// </summary>
    public static EmSuitability CanCompute(PlanarProblem problem, PlanarMesh mesh, double fHz,
                                           PlanarFarFieldGrid? grid = null)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(mesh);
        var medium = CanComputeMedium(problem, fHz);
        if (!medium.Ok) return medium;

        var gridOk = (grid ?? PlanarFarFieldGrid.Hemisphere()).CanUse();
        if (!gridOk.Ok) return gridOk;

        foreach (var b in mesh.Bases)
        {
            // PCM-10 R-pcm10-5 — a vertical basis radiates through FarFieldElementFactors.Vertical, which only the general
            // kernel carries; a via is what selects it, so a vertical basis on a problem that did not is a mesh of another
            // structure.
            if ((b.Direction == PlanarBasisDirection.Z || b.AttachesToGround) && !problem.RequiresGeneralKernel)
                return EmSuitability.No(VerticalBasisRefusal);
            if (mesh.Cells[b.CellA].IsCut || mesh.Cells[b.CellB].IsCut)
                return EmSuitability.No(CutCellRefusal);
        }

        int levels = problem.Layers.Count;
        foreach (var b in mesh.Bases)
            if (b.LayerIndex < 0 || b.LayerIndex >= levels)
                return EmSuitability.No(
                    $"A basis names conductor level {b.LayerIndex}, which the problem does not have " +
                    $"({levels} level(s)). The mesh and the problem are not the same structure.");

        return EmSuitability.Yes;
    }

    /// <summary>
    /// <b>The pattern of ONE driven port at ONE frequency.</b> The signature is what enforces that,
    /// exactly as <see cref="PlanarCurrentDensity.Compute"/>'s does and for the same reason.
    /// </summary>
    /// <param name="basisCurrents">One column of <see cref="PlanarPortSolution.Currents"/> — the
    /// basis currents when a single port is driven at 1 V. <b>Read directly, never through
    /// <see cref="PlanarCurrentDensityMap"/></b>: that is a DISPLAY reduction which collapses a
    /// rooftop pair to a per-cell scalar and loses the basis structure the transform needs.</param>
    /// <param name="maxDegreeOfParallelism">The run's own core cap. Each direction writes its own
    /// slot and reads nothing another direction writes, so the answer is bit-identical at any cap.</param>
    public static PlanarFarFieldPattern Compute(
        PlanarProblem problem, PlanarMesh mesh, Vec<Complex> basisCurrents,
        int drivenPortNumber, double fHz, PlanarFarFieldGrid? grid = null,
        int? maxDegreeOfParallelism = null, CancellationToken ct = default)
        => ComputeAll(problem, mesh, [basisCurrents], [drivenPortNumber], fHz, grid, maxDegreeOfParallelism, ct)[0];

    /// <summary>
    /// <b>The patterns of SEVERAL driven ports at one frequency, from one pass over the basis.</b> A rooftop's
    /// spectrum depends on the direction and the basis only, never on which port drove it, so it is evaluated
    /// once per (basis, direction) and weighed by every port's current there. <see cref="Compute"/> is this with
    /// one port, so there is one transform.
    ///
    /// <para><b>Measured (brief-paa-1):</b> the spectrum is the transform's whole cost, and a run called it once
    /// per port, so a 3×3 patch array spent 26 s of a 40 s point in the far field and a 6×6 was projected at
    /// about 7 minutes a frequency. Each port's sum runs over the basis in the same order as before, so every
    /// pattern is bit-identical to the one-port transform's.</para>
    /// </summary>
    /// <param name="basisCurrents">One column per port, each as <see cref="Compute"/>'s.</param>
    /// <param name="drivenPortNumbers">Each column's port number, in the same order.</param>
    public static PlanarFarFieldPattern[] ComputeAll(
        PlanarProblem problem, PlanarMesh mesh, IReadOnlyList<Vec<Complex>> basisCurrents,
        IReadOnlyList<int> drivenPortNumbers, double fHz, PlanarFarFieldGrid? grid = null,
        int? maxDegreeOfParallelism = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(problem);
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(basisCurrents);
        ArgumentNullException.ThrowIfNull(drivenPortNumbers);
        if (basisCurrents.Count != drivenPortNumbers.Count)
            throw new ArgumentException($"{basisCurrents.Count} current column(s) for {drivenPortNumbers.Count} port number(s).",
                                        nameof(drivenPortNumbers));
        // PMS-6 R-pms6-3 — a block mesh needs nothing here: RooftopSpectrum.Of reads a step rooftop's strips.

        var g  = grid ?? PlanarFarFieldGrid.Hemisphere();
        var ok = CanCompute(problem, mesh, fHz, g);
        if (!ok.Ok) throw new InvalidOperationException(ok.Reason);

        int nPorts = basisCurrents.Count;
        foreach (var column in basisCurrents)
            if (column.Count != mesh.Bases.Count)
                throw new ArgumentException(
                    $"The solution has {column.Count} unknowns and the mesh has {mesh.Bases.Count} " +
                    $"basis functions — these are not the same solve.", nameof(basisCurrents));

        var factors = FarFieldElementFactors.For(problem, fHz);

        // PCM-6 — each band basis's two halves, once per mesh rather than once per direction. Null on a mesh with no band.
        var edgeHalves = RooftopSpectrum.EdgeHalves(mesh);
        // PCM-10 R-pcm10-5 — the vertical bases' spans. Null on a mesh with none, which then takes exactly the arithmetic it
        // always did.
        var spans = PlanarVerticalSpans.For(problem, mesh);
        var wallFeet = RooftopSpectrum.WallFeet(mesh);
        // The plain grid rooftops' factors, once per distinct value per direction rather than once per basis
        // (RooftopSpectrum.GridPlan says why the spectra are unchanged to the bit).
        var plan = new RooftopSpectrum.GridPlan(mesh);
        // Every port's current at a basis side by side, read in the inner loop: the same values as the columns.
        int nb = mesh.Bases.Count;
        var cur = new Complex[nb * basisCurrents.Count];
        for (int q = 0; q < basisCurrents.Count; q++)
            for (int b = 0; b < nb; b++) cur[b * basisCurrents.Count + q] = basisCurrents[q][b];

        // R-ant-2 — the far field and the fill must agree on which kernel this problem is. They are
        // asked of the SAME predicate, so this can only fail if someone widens one of them.
        if (factors.IsGeneral != problem.RequiresGeneralKernel)
            throw new InvalidOperationException(
                "The far field and the matrix fill disagree about which spectral kernel this problem " +
                "needs. PlanarProblem.RequiresGeneralKernel is the single place that choice is made.");

        int nt = g.ThetaDeg.Count, np = g.PhiDeg.Count, nLevels = problem.Layers.Count;
        var eTheta = new Complex[nPorts][];
        var ePhi   = new Complex[nPorts][];
        var u      = new double[nPorts][];
        for (int q = 0; q < nPorts; q++)
        {
            eTheta[q] = new Complex[nt * np];
            ePhi[q]   = new Complex[nt * np];
            u[q]      = new double[nt * np];
        }

        double k0   = factors.K0;
        double eta0 = FarFieldElementFactors.Eta0;
        // C = −j k₀ η₀ / 4π — the r-normalised half of §2's C(r), with e^{−jk₀r}/r removed.
        Complex c = -Complex.ImaginaryOne * k0 * eta0 / (4.0 * Math.PI);

        var rows = new List<Action>(nt);
        for (int itOuter = 0; itOuter < nt; itOuter++)
        {
            int it = itOuter;
            rows.Add(() =>
            {
                ct.ThrowIfCancellationRequested();
                double theta = g.ThetaDeg[it] * Math.PI / 180.0;
                double kRho  = k0 * Math.Sin(theta);

                var fTm = new Complex[nLevels];
                var fTe = new Complex[nLevels];
                for (int L = 0; L < nLevels; L++) (fTm[L], fTe[L]) = factors.At(theta, L);
                Complex[]? fZ = null;
                Complex[]? jz = null;
                if (spans is not null)
                {
                    fZ = new Complex[spans.Spans.Count];
                    for (int k = 0; k < fZ.Length; k++) fZ[k] = factors.Vertical(theta, spans.Spans[k].Lo, spans.Spans[k].Hi);
                    jz = new Complex[nPorts];
                }

                // [port, level]: each port's spectral current sums, as the one-port transform's jx/jy.
                var jx = new Complex[nPorts * nLevels];
                var jy = new Complex[nPorts * nLevels];
                var fac = new RooftopSpectrum.GridPlan.Factors(plan);

                for (int ip = 0; ip < np; ip++)
                {
                    double phi = g.PhiDeg[ip] * Math.PI / 180.0;
                    var (sinPhi, cosPhi) = Math.SinCos(phi);
                    double kx = kRho * cosPhi, ky = kRho * sinPhi;

                    Array.Clear(jx); Array.Clear(jy);
                    if (jz is not null) Array.Clear(jz);
                    plan.At(fac, kx, ky);
                    for (int b = 0; b < mesh.Bases.Count; b++)
                    {
                        var basis = mesh.Bases[b];
                        int bq = b * nPorts;
                        if (spans is not null && spans.SpanOfBasis[b] >= 0)
                        {
                            // PCM-10 — a vertical basis: its lateral transform times its span's element factor. TM only.
                            Complex t = RooftopSpectrum.OfVertical(mesh, basis, kx, ky) * fZ![spans.SpanOfBasis[b]];
                            for (int q = 0; q < nPorts; q++) jz![q] += cur[bq + q] * t;
                            // a wall's foot fans are horizontal current on their own levels
                            if (wallFeet?[b] is { } feet)
                                foreach (var f in feet)
                                {
                                    var (fx, fy) = PlanarPolygonSpectrum.Affine(f.Ring, f.Current, kx, ky);
                                    int lf = mesh.Cells[f.CellIndex].LayerIndex;
                                    for (int q = 0; q < nPorts; q++)
                                    {
                                        jx[q * nLevels + lf] += cur[bq + q] * fx;
                                        jy[q * nLevels + lf] += cur[bq + q] * fy;
                                    }
                                }
                            continue;
                        }
                        if (edgeHalves?[b] is { } eh)
                        {
                            // PCM-6 — a band basis transforms as a vector over its two polygons.
                            var (sx, sy) = RooftopSpectrum.OfEdge(eh.A, eh.B, kx, ky);
                            for (int q = 0; q < nPorts; q++)
                            {
                                jx[q * nLevels + basis.LayerIndex] += cur[bq + q] * sx;
                                jy[q * nLevels + basis.LayerIndex] += cur[bq + q] * sy;
                            }
                            continue;
                        }
                        Complex spectrum = plan.Planned(b) ? plan.Spectrum(fac, b) : RooftopSpectrum.Of(mesh, basis, kx, ky);
                        var sums = basis.Direction == PlanarBasisDirection.X ? jx : jy;
                        for (int q = 0; q < nPorts; q++)
                            sums[q * nLevels + basis.LayerIndex] += cur[bq + q] * spectrum;
                    }

                    int idx = g.IndexOf(it, ip);
                    for (int q = 0; q < nPorts; q++)
                    {
                        Complex fth = Complex.Zero, fph = Complex.Zero;
                        for (int L = 0; L < nLevels; L++)
                        {
                            Complex x = jx[q * nLevels + L], y = jy[q * nLevels + L];
                            fth += fTm[L] * (x * cosPhi + y * sinPhi);
                            fph += fTe[L] * (-x * sinPhi + y * cosPhi);
                        }
                        if (jz is not null) fth += jz[q];
                        fth *= c;
                        fph *= c;

                        eTheta[q][idx] = fth;
                        ePhi[q][idx]   = fph;
                        u[q][idx]      = (fth.Magnitude * fth.Magnitude + fph.Magnitude * fph.Magnitude)
                                         / (2.0 * eta0);
                    }
                }
            });
        }

        PlanarFanOut.Run(maxDegreeOfParallelism, rows);

        var made = new PlanarFarFieldPattern[nPorts];
        for (int q = 0; q < nPorts; q++)
            made[q] = new PlanarFarFieldPattern(g, eTheta[q], ePhi[q], u[q], drivenPortNumbers[q], fHz);
        return made;
    }
}

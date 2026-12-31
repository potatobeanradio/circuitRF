# `src/Thermal` — findings

## brief-em3d-74 — the solver (2026-09-28)

**Gmsh's second-order node order, checked, not assumed.** Meshing a box at `Mesh.ElementOrder = 2` with Gmsh 4.15.2 and
comparing every mid-edge node with its edge's midpoint: a 10-node tetrahedron's mid-edge nodes are (0,1) (1,2) (0,2)
(0,3) (2,3) (1,3); a 6-node triangle's (0,1) (1,2) (2,0). VTK's quadratic/Lagrange tetrahedron swaps the last two, so the
field writer (src/Design/Thermal/ThermalFieldFiles) swaps them on the way out.

**The quadrature.** Volume: the 14-point rule of degree 5 (positive weights). A P2 stiffness at constant k on a straight
element is only degree 2, but a Newton tangent multiplies k(T_h) into it and a curved element's Jacobian is not constant.
Surface: Dunavant's 6-point degree-4 rule, exact for the P2 Robin mass. Both were checked on every monomial of their
degree (worst relative error 6e-16 and 1.5e-15).

**Determinism by colouring, not by triplet lists.** Elements are coloured greedily in element order on their CORNER nodes
(two elements sharing a mid-edge node share its corners), colours assembled in sequence, each colour in parallel: every
matrix slot receives its contributions in colour order, at most one per colour. The hash is identical at 1 and 8 threads
(gate 6). Per-thread triplet lists would also be deterministic but need a sort and n·100 doubles of memory.

**Temperatures are °C throughout the solver.** Steady conduction with Dirichlet, Robin and flux conditions is invariant
under a shift of the temperature scale and nothing here is radiative, so no kelvin is ever needed; a k(T) function is
called with °C, which is what the material tables state.

**Newton's "residual fallen by 1e-8" is relative to max(‖r₀‖, ‖reduced load‖).** Relative to r₀ alone, a warm start
already at the answer (the previous sweep point, same field) would be asked to fall by 1e-8 of nothing and never stop.
A step that does not lower the residual is halved up to ten times.

**What the gates measured.** S1 exact to 2e-13 K (P1 and P2); S3 to 1e-11 K; S5 at brief 72's 5 µm / 130 µm rung:
−0.024 % peak and −0.059 % mean against the series — brief 72's own independent FEM on that rung gave −0.024 % and
−0.060 % — both solvers agreeing to 9.6e-9 K and the balance closing to 4e-14; S4 in 4 Newton steps each (closed form to
2e-13 of the rise, the silicon table to 3e-7); Q6's contrast rung in 25 PCG + AMG iterations at θ = 0 to 1e-8 (brief 72:
27, and 29 by an independent implementation). The AMG gate asserts ≤ 31.

**An iterative solve that stalls falls back to the direct one and says so** in the run's notes — a result is never the
last iterate of a CG that did not converge.

## brief-em3d-76 — interfaces and a diagonal conductivity (2026-09-28)

**Contacts are found from the tetrahedra, not from tags.** After the lowering's one fragment two touching solids share the
same triangles and nodes (brief 72 Q3), so `ThermalInterfaces.Split` finds a contact as a tetrahedron face two regions
share. Nothing about a contact has to survive Gmsh as a physical group, and a contact the document never names (a
technology material pair) is found the same way.

**Which nodes split: the star, grouped across non-resistive faces.** A node on a resistive face takes the tetrahedra
around it and unions any two that share a face through the node that is not resistive; each group after the first gets a
copy. So at a triple junction a perfect contact among the three keeps the edge's nodes shared, and a node stays single
wherever a perfect path already joins the two sides — gate 2 counts exactly the resistive face's nodes off the junction
edge (20 of them), none on it. A zero resistance splits nothing.

**The interface element is the consistent P2 mass, ∫h(T_A − T_B)(N_i^A − N_i^B).** Where a node was not split, its A and
B entries are one node and its terms cancel exactly, so a partially split face needs no special case.

**The iterative solver's default stop leaves ~1e-8 K at an interface.** S2's jump is exact to 3e-12 K with the direct
solver; PCG + AMG at the default relative residual 1e-10 reads 1.0000000244e1 K. The contrast the interface adds (h = 1e5
against k/Δz) is the cause. Gate 1 runs the iterative leg at 1e-13 and asserts it stayed iterative; the default was left
alone — 1e-8 K is far below anything a user reads.

**Anisotropy is a scalar times fixed axes** (`ThermalConductivity.Axes`), so the k(T) path and its Newton tangent carry it
unchanged. Gate 3: z, x and the slab turned 90° are exact to machine precision.

**`FixedField`** (a Dirichlet value per node from a function of position) is how a submodel's cut faces take the whole
model's solution; it is applied after the ordinary fixed faces, so a node a named face already fixed keeps that value.

## brief-em3d-77 — conductive balance and 1D wires (2026-09-28)

**The wire's coupling to a mould: the well conductance, read on a RING, not at the wire.** Brief 72 Q1 left the choice to
this brief (embedded curve with shared nodes, or non-conforming). Its own evidence decided it: a mesh's temperature AT a line
source is the continuous field at r_eff ≈ 0.12 h for second-order elements, and for a 1 mil wire that is below the wire's
radius at every mesh size brief 72 tried (8.9 µm at h = 80 µm). The Peaceman correction ln(r_eff/r_w)/(2πk) is then
NEGATIVE — no element can supply it — and refining round the wire makes the answer worse. So the wire is non-conforming: a
span element's heat enters the solid at the centreline (through the host element's shape functions there), and the wire is
driven by the host's temperature averaged over a ring of radius r_e = 1.5 host-element sizes round it, through the brief's own
g′ = 2πk / ln(r_e / r_w). A line source's discretisation error is local, so at a ring a couple of elements out the discrete
field is the continuous one, and the log drop inside the ring is exactly the well's. W4 (gold, 1 mil, 1 mm, r_o = 500 µm,
0.5 I*): 2.8e-4 and 3.6e-4 of the rise at rings of 36–65 µm and 83–136 µm (two meshes a factor 2 apart), the two agreeing to
4 mK. The mould's axial conductivity is 1e-3 of its radial one in that gate, because W4's closed form neglects the annulus'
axial conduction, which at r_o = 500 µm is NOT small (k_m r_o² / (k_w r_w²) ≈ 4). The coupling is nonsymmetric (the heat goes
in at the line and the temperature is read at the ring), which the nonsymmetric Newton solve takes anyway; energy is
conserved exactly (the balance closes to 1e-7).

**A perfect bond ties the patch to the HEEL, not the foot.** A foot coupled along its length through a penalty "perfect"
conductance has a contact boundary layer √(σA/(G″w)) — micrometres — that one P2 foot element cannot resolve, and it put a
0.4 % error on gate 9's current share. A perfect bond makes the heel the pad, so the whole patch is tied to the heel node
(a ball the same, plus its own height as a series resistance); the foot then carries nothing along itself and sits at its
pad's temperature. A STATED bond resistance keeps the distributed per-length coupling the brief describes. The penalty for
"perfect" is 1e6 × k_pad / √(patch area) for heat and 1e4 × σ_pad / √(patch area) for current: at 1e6 electrically the φ
residual sits on its own round-off (the conductance times a potential of ~0.05 V is 1e7 × the port's current), and Newton
could not certify convergence. The criterion now knows its floor: a residual counts as converged at 1000 ε of the terms that
make it, whatever 1e-8 of its reference would ask.

**What the gates measured.** W1 (gold, 1 mil, 1 mm, 25 °C, k constant): 4.9e-8, 6.1e-8 and 2.5e-7 of the rise at 0.25, 0.5
and 0.9 I*, in **3, 4 and 7 Newton steps** from a cold start (one fixed-point sweep, then Newton) at the production
tolerance — the owner expected under five away from the limit; 0.9 I* takes seven. Runaway: the sweep 0.5 → 0.9 → 1.13 I*
brackets I* = 3.13706 A in [3.12775, 3.13903] A (0.36 % wide) in 14 solves; the last converged centre is 58,800 °C — the
closed form knows nothing of melting, and neither does a linear ρ. Past I* the linear-ρ equations DO have a solution — with a
negative resistivity in the middle — which is why a conductivity at or below zero rejects a step rather than being solved.
W2 (gold tables, 0.5 of the fold): 2.8e-5 K on a 58 K rise; k(T) off moves the peak by −0.55829 K against −0.55832 K from
the tables' own first integral (a quadrature, not a finite-element solve). Newton against Picard: 1e-8 K on 37 K (Picard 12
sweeps, Newton 3). Current share: I₁/I₂ against R₂/R₁ to 6e-7 — with pads 1000× copper's σ, because a real pad's spreading
resistance under each foot (≈ ρ/4a, 3e-4 Ω) is in series with each wire and moves the share by 6e-4.

**Iterative solves of the coupled Jacobian.** BiCGStab with a block-diagonal preconditioner (one smoothed-aggregation V-cycle
on each diagonal block's symmetric part) converges in 16–36 iterations on every case above, the end-to-end model's 46,694
unknowns included. A start that already IS the answer (no current, every fixed face at one temperature) takes no step: its
residual is round-off against a reduced load of zero, and the first version, asking for a step down from there, failed
the zero-current start of a continuation after minutes of stalled iterations and direct fallbacks.

## brief-em3d-78 — RF harmonic currents in wires (2026-09-28)

**The RF heat is a load with a temperature slope, and nothing else.** Σₙ ½|Iₙ|²R′_ac(fₙ, σ(T)) enters each wire element's T rows
as a heat per unit length, and its derivative (through dσ/dT and the skin depth) enters the tangent as −dq′/dT NᵢNⱼ. It touches
no φ row: the harmonic currents are prescribed per wire (the design layer computes them from wBond's share), so there is no
electrical unknown to solve. A foot lying on its pad takes none: its current passes into the pad, which is what the DC solve
says too, and the wire's current is taken as uniform heel to heel. This project still names no wire physics — R′_ac arrives
as a delegate (`AcResistance`), which the lowering fills from `InternalImpedance`.

**dR′/dσ from N alone.** With N = Z_int/R_dc and z = (1+j)q, dN/dz = 2N/z + z/2 − 2N²/z (from dρ/dz = 1 − ρ² + ρ/z, ρ = I₀/I₁),
and since q ∝ √σ, dR′/dσ = (R′_dc/σ)(−Re N + (q/2) Re N′). The closed form cancels as N → 1, so below q = 0.4 the ascending
series is differentiated term by term, and above q = 25 the asymptotic expansion; each regime is the derivative of the very
function `NormalizedZ` evaluates there, which is what a Newton step needs. Against a central difference: 3e-11 to 1.4e-10 at
5 and 50 skin depths; the assembled load's slope against a central difference of the load, 6e-8 to 3e-7 (the difference's
own truncation). Checking J·v against Δr/2ε instead would have been vacuous: a perfect bond's penalty conductance in the same
rows is ~10⁹ times the RF slope, so a missing slope passes. With k(T) off the secant does not move with T, and (J − S)·v is
exactly −(dL/dx)·v — the RF slope alone.

**What W3 measured.** Gold 1 mil, 1 mm, 25 °C ends, k constant: 5e-8 of the rise at 1 GHz (0.25 I* RMS, 68.9 K) and 5.2e-8 for
2, 4 and 6 GHz together (113.5 K), in 3 Newton steps; the balance closes to 3e-10. wBond's R′_ac against the reference's own
table (SciPy's Bessel functions, independent of circuitRF's) is within 3.0e-7 at every tabulated frequency (1 MHz – 31.6 GHz)
and temperature — the asymptotic branch's ~1e-7 above q = 25, as `InternalImpedance` documents. With σ(T) and k(T) off,
harmonics at F0 and 2F0 superpose to 2e-14 of the rise.

## brief-em3d-80 — the Rth matrix, Z_th(jω), Foster fits and pulses (2026-09-28)

**One system, homogeneous.** `ThermalSmallSignal` takes the steady problem, keeps its matrix (the fixed nodes eliminated, the
convection faces' h·∫NᵢNⱼ, the interface elements) and drops every offset: fixed temperatures, fixed fields and ambients are
0, sources are replaced by one unit load per source. A source's load is scaled to sum to 1 W, so its "Avg" rise is fᵢᵀT —
the load-weighted mean, which for a uniform source IS the area (volume) mean — and R_ij = fᵢᵀK⁻¹fⱼ is symmetric exactly when
K is. "Max" is nodal over the source's triangles or tetrahedra. With k(T) on, the matrix is the Newton tangent about the
given field, nonsymmetric: LU / BiCGStab, and Z_th's iterative path becomes complex BiCGStab.

**The preconditioner is AMG of K + ωC, not of K.** The brief proposed the real AMG of K for COCG. At high ω, K⁻¹(K + jωC) =
I + jωK⁻¹C has eigenvalues growing with ω without bound; with P = K + ωC every preconditioned eigenvalue (k + jωc)/(k + ωc)
lies between 1/√2 and 1 in modulus at every frequency. The hierarchy is rebuilt per frequency (1.2 s of a 26 s sweep below).

**Where a Z_th sweep's time goes (Debug build, what the owner runs).** 22 frequencies × 2 sources on 10,624 unknowns: 24 s of
solves, 1.2 s of AMG builds, 0.1 s of probe reads. COCG needed ≤ 50 iterations (PCG on the real Rth, 25), and each iteration
costs two V-cycles (the real and imaginary parts). Moving COCG's vector loops off `System.Numerics.Complex` onto split
real/imaginary arrays saved only ~10 % — the V-cycles dominate, not the complex arithmetic. CSparse's complex LU (Release-built
even in a Debug run) was WORSE on that mesh: 1.6 s per factorisation, 35 s for the sweep. So the crossover stays the real
one's. The end-to-end gate runs at first order (1.5k unknowns, direct, 1 s) for that reason; gate 3 holds the iterative path.

**The Foster fit's floor on a distributed Z is ~0.9 % at 4 τ per decade.** Z1's silicon slab (an infinite Foster network,
Z ∝ ω^−½ past its corner) fitted by relative-weighted NNLS on the brief's fixed grid gave 1.02 % max error — least squares
minimises the RMS, and the brief's gate is the max. Lawson's reweighting (each frequency's weight × its share of the error,
the best of N passes, still NNLS on the same grid, still Rᵢ ≥ 0) brings it to 0.94 % at 12 passes and 0.90 % at 40. The 1 %
gate therefore sits just above the grid's own floor; a denser τ grid is the lever, not more passes. NNLS solutions are
sparse — 8 of ~45 grid terms survive on Z1. ΣRᵢ = Rth is imposed by a DC row weighted 10⁴ harder and a final rescale of
order 1e-8. A mutual fit is data only, so it gets one pass; a self fit becomes a network and gets the refinement.

**What the gates measured.** S6 at brief 72's 4 µm / 100 µm rung (33,677 unknowns, PCG + AMG): 0.46 % from the finest rung's
matrix, 4.8e-5 from brief 72's own FEM on the same rung (meshed from the same .geo text; not bit-identical meshes), Avg
asymmetry 3.4e-12. Superposition: R·P against a direct solve with every power on, less the zero-power one, 3e-15 on a
two-layer block with a convection face. Z1 on a geometrically graded column (h₀ = 5e-4 L, ×1.15): 1.1e-6 (silicon) and 7.2e-6
(copper) over 30 frequencies from 0.1 Hz to 10 MHz, both paths identical. Z2a/Z2b closed form against the reference: peak
and 2,000-point waveform within 1e-9. The written `.cnl`'s own sparam bench against the network: 2.6e-15.

**A Period needs time units the expression engine does not have.** `1 ms` failed to parse — the unit table carries no time.
Rather than widen the core's table for one field, `C3dThermal.EvaluateTime` lifts a spaced s / ms / us / µs / ns itself.

**PeakPower shares, it does not replace.** The brief's `"PeakPower": "Pdiss"` beside "every source with its own power scaled
by the same waveform" reads as: the stated total is split among the driven sources in proportion to their own powers.
Omitted, each source pulses at its own power. Sources a Z_th does not name are not pulsed and not in the baseline.

## Thermal series review (2026-09-29)

**Newton's update test is floored at a 1 mK span.** At an isothermal point (no power, every boundary at one temperature) the
span is round-off and so is every update, so "update ≤ 1e-6 × span" never held: 30 steps and a "did not converge" warning on
the exact answer — every 0 W sweep point, and every pulse baseline. Gate: `SolverRobustnessTests.KOfT_AtAnIsothermalPoint_…`.

**A floating body is refused before factorisation** (`FloatingRegionsException`): tetrahedra are unioned through shared nodes
and resistive interface pairs, and a component with no fixed node and no h > 0 convection face is singular — Cholesky either
throws or, with a tiny positive pivot, reads the body at 0 °C. Gate: `SolverRobustnessTests.ABodyNothingHolds…`.

**Newton keeps its last finite iterate** when a step is not finite, and a warm start that is not finite falls back to the
constant-k solve. Fixed-face conflicts count distinct nodes, and two entries on ONE tag at different temperatures now count.

**NNLS stops at as many columns as rows** (a band too narrow for the fit's poles read past its rows).

## Thermal series review, round 2 (2026-09-29)

**Conductive balance's update test had the same 1e-300 floor the thermal solve's lost in round 1.** A row of a nested sweep
warm-starts from the last row's first point; when the target is flat (0 A, every face at one temperature), λ = 1 and every
bisection point failed, and `Width`, measured against the sweep value, closed the bracket near λ ≈ 0.002, which
`Continuation` then reported as a runaway at 0 A. Both tests (Newton and the Picard reference) now share
`ThermalSolver.SpanFloorK`. Gate: `ElectrothermalReviewTests.ConductiveBalance_WarmStartedToAnIsothermalAnswer_Converges`,
which warm-starts from a SOLVED 25 °C row (a hand-made warm vector with φ = 150 V everywhere is not a state the solver is ever
given, and fails the line search for an unrelated reason). The test fails with the old floor and passes with the new one.

**The well round a wire now follows the host's k(T).** Its conductance was built once at the host's nominal k, so with k(T) on
the mesh round a wire conducted at k(T) and the well at k₂₅. The conductance is now scaled by k(T̄)/k_nominal, with T̄ the mean
of the wire's and the ring's temperatures (the two ends of the annulus it spans), and the Jacobian gets the slope, half to
each. Gate: a mould whose k(T) is twice its nominal everywhere gives the same wire temperature as a constant-2k mould
(`TheWell_FollowsTheMouldsKOfT`).

**A ring that leaves the solid is said.** A ring wholly outside couples that point as air; a ring the boundary cuts reads its
inside points. Both are counted per wire and noted (the notes list had always promised it). Gate:
`AWireAtTheMouldsSurface_SaysItsRingLeavesTheSolid`.

**A Krylov breakdown stops at once.** `rel <= tol` is false for NaN, so a breakdown iterated to MaxIterations (thousands of
V-cycles) before the direct fallback. Every PCG/BiCGStab/COCG loop now also stops on a non-finite residual; the caller's
fallback is unchanged.

**A Foster fit refuses a non-finite value.** `Math.Max(x, NaN)` is NaN, so the all-zero branch returned an empty network with
FitError 0: Rth = 0, reading as exact.

## brief-em3d-86 R-em3d86-1 — the pulse from the exact Z_th at the harmonics of 1/Period (2026-09-29)

Built: `src/Thermal/Frequency/PulseHarmonics.cs` (`PulseResponse`, `PulseHarmonics`, `SineIntegral`), and a `stopAfter`
predicate on `ThermalSmallSignal.Zth` so a harmonic sweep ends the moment it has converged. Gates:
`tests/Thermal.Tests/PulseHarmonicsTests.cs`.

- **The self term keeps its Foster fit as the TAIL, not as the answer.** brief 72's Z2 found the plain harmonic sum converging
  like N^(−½) on a distributed structure (0.06 % needs ~10⁶ harmonics). The fit carries the whole response in closed form,
  and the harmonics carry only the residual Z − Z_fit, which is small across the band and falls quickly. On Z2c's slab that
  reaches 1.0e-5 of the analytic peak in 43 harmonics; the fit alone was −0.49 %. Above the last harmonic the self term is
  the fit's own, and a transfer term is zero.
- **A transfer term must NOT take its fit as a tail.** In a prototype, a mutual fit used that way put its above-band
  stages (flat to ten times the band's top) into the peak and was 104 % wrong, where the plain sum with nothing above the
  band was 2e-6. The one-pass mutual fits are bad exactly where they matter, so the brief's "zero for a transfer term" is
  load-bearing, not a simplification.
- **Stop rule:** the ENVELOPE Σⱼ Pⱼ/(πm)·|residual| below 1e-4 of the place's DC term, three harmonics running. The envelope
  ignores sin(πmD), so a harmonic that happens to fall on a zero of the pulse's spectrum cannot stop the sum.
- **Transfer case (the 3-diffusion-length column):** the new peak matches 10⁴ solved harmonics to 1.5e-6 after 7 harmonics.
  The old Foster path's ripple about the average was 96 % wrong. Measured on the RIPPLE: the column's DC rise is 400 K
  against a 2.6 K ripple, so a comparison of totals called the Foster path 0.65 % off and hid the failure.
- **The single pulse is an inverse transform, s(t) = (2/π)∫ Re Z sin(ωt)/ω dω**, with Re Z a natural cubic spline in ln f
  through every solved sample, sampled 40 per decade and integrated exactly as piecewise-linear in ω with Si. Linear
  interpolation between the 5-per-decade sweep samples was 3.6 % wrong on the transfer case; the spline in ln f is
  4e-4 of the peak. Slab: 4.4e-6.
- **A harmonic that is also a sweep frequency apart only by rounding** (1 kHz against 10^(12/4) = 1000.0000000000001 Hz)
  gave the spline an interval of zero width, and every single-pulse value was NaN. Samples within 1e-9 relative are one.
- **A probe ON a heat source converges slowly** (it has no fit to carry its high frequencies), and the run warns naming it
  when the band's top is reached first. The brief's own rule (zero above the band for anything not a source's own place)
  puts it there; using a probe's fit as a tail when that fit passes its check would fix it, and is the owner's call.
- **Z_th frequencies are now solved several at once** (`ThermalSmallSignal.Zth`, up to `MaxParallelFrequencies` = 6). Each
  solve was single-threaded (99 % of one core on a 10-core machine), and the frequencies are independent. A plain sweep runs
  as contiguous chunks that keep their warm starts; a stopping sweep (the pulse's harmonics) runs in batches, asked about in
  order. *Eight Fingers* went from 29 min 21 s to **9 min 17 s** (Debug, M4), with the same numbers to the last printed digit
  on the order-1 check. `each` is now called from several threads, and the run service's probe reads are thread-local.
- **Reusing a close frequency's AMG hierarchy** (`ComplexSolve.ReuseRatio` 1.3) cut the builds from 52 to 12, but the run
  only from 89 s to 83 s: at these sizes the iterations cost, not the builds. It stays for a chunk's neighbours.
- **A run measured before a fix is not evidence.** The first full *Eight Fingers* run predated the near-duplicate-sample fix
  and reported a single pulse ABOVE the periodic peak (90.81 against 90.71 °C). That is impossible, since the periodic state is
  the single pulse plus what earlier pulses left. The rerun gives 90.62 against 90.71.

## brief-em3d-85 — bond-wire temperatures in seconds (2026-09-29)

**It was the perfect bond, not the φ/T scaling.** Brief 81's model (six wedge-bonded wires, a 10 µm pad on a SiC die, a copper
lead, a mould) was reproduced at 12.9k temperature unknowns and its first solves dumped: BiCGStab on the TEMPERATURE block alone
— no φ at all — ran its 2,000 iterations and fell back to LU, 40 s for the first fixed-point sweep and ~58 s a Newton step. The
mesh block by itself converged in 15. A symmetric well coupling (heat in at the ring, not the centreline) cut the iterations
to ~1,000; the perfect-bond penalty set to 1e2 instead of 1e6 cut them to ~50 and the whole four-point sweep to 29 s. A patch
tied to its heel by 10⁶ × k/√area is a stiff rigid-body mode per patch; the aggregation splits a patch's nodes across aggregates,
so the coarse grid cannot represent it. It takes several patches on one well-conducting stack: one wire alone converged in 18
iterations, and six on pads over a mould (no die under them) in 25.

**The fix is the penalty's own limit: a tie.** A perfect bond forces T_patch(q) = T_heel at every quadrature point, which with
P1 or P2 triangles is every patch node equal to the heel. ElectrothermalSystem.TemperatureTie names the groups; ConductiveBalance
solves Pᵀ·J·P and Pᵀ·r on them (Project, which sums a tied group's rows and columns). Electrically the patch joins the heel's
equipotential in the same union-find a port contact uses. Measured: 27–34 iterations a step at 12.9k unknowns, the sweep in 19 s;
W1 moved from 4.9e-8 / 6.1e-8 / 2.5e-7 of the rise to 3.8e-9 / 1.6e-8 / 5.7e-8 (the tie is exactly the closed form's end
condition); W4, the current share and the runaway bracket did not move. A tied patch on a fixed face fixes its heel, and the
energy balance then has to count heat out through that heel — the first version summed fixed MESH nodes only and read W1's
balance as 0.99.

**The gate is a counter, and it was checked to fail.** OutputWiresSolveTests builds the output stage in miniature (six wires,
order 1, k(T) on): tied, 24–26 iterations a step; the same bonds stated as explicit penalty conductances, 64 and 57 on the first
two. The bound is 40.

**Equipotential conductors (brief §1b.2), and what they are worth.** A die pad measured 0.07 mΩ and the lead with its finger
0.17 mΩ against a wire's 47.7 mΩ. ElectrothermalSystem.Build lumps a body below EquipotentialBelow (1 %) of the least-resistive
wire's span resistance, from ONE φ solve at 20 °C with a unit current at every port contact; the notes name every body with its
resistance, lumped or not. On the example it took the Newton step from ~1.4 s to ~1 s (Debug) — the T block is most of the cost.
The public constructor lumps nothing, so the solver gates see the full 3D φ as before.

**Newton near a runaway: three changes, one reverted.**
- A solve that STALLS (three damped steps ≤ 1/8 that do not halve the residual between them) now ends as not converged; it had
  crept at 1/16 to 1/256 steps for all thirty, and the continuation's bisection was waiting for the thirtieth.
- The line search now scales the heat residual by the heat actually balanced (sources, Joule, RF, convection on the free rows),
  not by refT. refT is the larger of the start residual and the reduced load, and a fixed face's LIFT (K times its temperature in
  °C) dominates the reduced load — a number that depends on where 0 sits on the Celsius scale. With it the φ residual
  dominated the merit, and every full step that disturbed φ was rejected. The convergence test still uses refT; no gate moved.
- Solving φ at the new currents before Newton (a "consistent" warm start) was tried and REVERTED: under the old merit it made
  every step damped, and the continuation then bracketed a false runaway at 6.6 A with the hottest wire at 127 °C.

**A σ table's top is the edge of the physics.** ThermalProperties holds a table at its last row beyond it, so above gold's
1,026.85 °C a wire's σ stops falling and its heat stops growing with temperature: past the fold there is a second, hotter branch
of steady states. Under the old merit a continuation walked onto it and "converged" at 28 A with a wire at 3,570 °C; 5 → 20 A
converged at 17, 18.75 and 20 A the same way. ElectricalConductivity.StatedUpToC (the table's top) now makes such a state not
physical, as σ ≤ 0 already was, and both sweeps then report runaway above 16.69 A with the last converged wire at 944–951 °C —
below the table's top, so the fold is genuine.

**The fold is predicted, then tested.** Near the limit λ is a maximum of a smooth function of the hottest temperature; a parabola
through the last three converged (θ, λ) predicts it, and a solve half a bracket below (must converge) and one above (must fail)
closes the bracket or falls back to one bisection. On the example: 7 solves against bisection's 11. W1's linear ρ has no finite
fold, so the prediction declines there and its 13 solves are unchanged.

**Debug is ~5× Release, per step.** The example's DcSweep: 121 s Debug, 24 s Release, 22 s Debug with src/Thermal alone
compiled optimised (not done: the owner's decision, since it costs stepping through thermal code).

**The σ(T) Jacobian of a 3D conductor had never been checked.** Every bench gave its pads a constant σ. A central difference of
the residual against J·v on the output stage, block by block: 5.4e-6 of the difference at worst
(OutputWiresSolveTests.TheJacobian_WithSigmaOfTInTheConductors_IsTheResidualsDerivative).

**A balanced superposition (§1c).** A port whose contacts lie in two conductor groups is accepted when each group is also another
port's; each group is referenced at its own contact (the lowest port's), and Assemble refuses a point whose currents into a group
do not sum to zero within 0.1 % of the largest, naming the ports. A same-group port keeps exactly the old reference, and a lone
split port the old refusal word for word.

## brief-emdc-1 — the DC conduction solve of a 3D problem (2026-10-24)

`Conduction/DcConduction.cs`: the σ-weighted Laplacian on the tetrahedra and the σt-weighted surface Laplacian on sheet
triangles, ties merged before assembly, and each port a terminal pair (PlanarDcSolve's model). Gates:
`tests/Thermal.Tests/DcConductionTests.cs`.

**The result type could not live where the brief put it and be seen from here.** `CircuitRF.Thermal` references nothing of
ours (its .csproj says why), so it cannot see `src/Engine/Em3d`. `Em3dDcResult` is in `src/Engine/Em3d` as asked — `src/Design`
sees it — and the solve returns its own `DcConductionResult`, which `Em3dDcSolve` copies across.

**Stamping each port's branch into the sparse matrix is not exact where a DC row has to be.** The brief's form — every port a
1/Z₀ branch in the one sparse matrix, N right-hand sides on one factorisation — was built first and measured: an open came back
S₁₁ = 1 − 1.8e-7 (two bars each to a ground body they do not touch, where S = I exactly), a copper through's S₂₁ 4.7e-8 off
2Z₀/(2Z₀ + R), and σ_max(S) = 1.00000008, which the passivity check then refused. A conductor joined to the rest by one 1/Z₀
alone is a near-null block beside copper's kilosiemens (condition ~1e9), and Cholesky's error lands exactly in the mode the
answer is made of. What ships is the same network solved in two levels: each CONDUCTION group (elements, ties, resistors — not
the port branches) is grounded at one of its contacts, the sparse solve gives its resistances between contacts (one
factorisation, one solve per contact, so up to 2N rather than N), and the port branches are closed on the contacts in a small
dense system of the ports' currents and one potential offset per group. A group joined by one branch alone has that port's
current as its own balance, so an open is an open by topology; every case above is now exact to round-off and the 3D gap
capacitor reads |S₂₁| ≈ 1e-16. Nothing is a penalty term and nothing inverts a Y or Z at a singular point.

**Tie, resistor or nothing is decided here** (`DcConduction.LumpedAtDc`), so the classification the lowering applies is the one
the solver's test holds.

## A 0 Hz solve of a large conductor mesh did not end: metal that carries nothing is bounded, not solved

A shield cover over two boards took the conductor mesh from 160,000 to 464,000 nodes, 60 % of them in the cover, its walls and
its via rows. Above 400,000 unknowns the solve was iterative, thousands of CG steps a contact at 1e-13, for 26 contacts: hours,
with nothing said. Raising the limit does not help: a minimum-degree factorisation of that matrix passes 5 GB.

`DcConduction.SolveLarge` takes the largest bodies out that hold no contact and without which every contact is joined to the
same others as before, until 300,000 nodes stay, and solves twice: without them, and with each as one potential. Rayleigh's
monotonicity puts the truth between the two, so the difference is a bound and not an estimate. Agreeing within 1e-5 in S (1 mΩ
in series at 50 Ω), the mean is written and the notes name the bodies and the difference; otherwise less is left out, and then
the whole is solved, for five minutes at most: past that the file has no 0 Hz row and the run says why. A mesh below the limit is
solved exactly as it was.

Taking out too much is what the bounds catch: brought down to 200,000 nodes, a whole amplifier lost one of two bond wires to a pad,
which carries half the current, and the two solves were apart.

## Bond wires drawn as wires at 0 Hz (2026-12-30)

A package with 185 hexagonal bond wires could not be meshed for its 0 Hz row: without the skin-depth sizes the wires' surfaces are left too coarse beside each other and the boundary is not recovered. At 0 Hz a wire is its resistance and nothing else,
so `Em3dRibbonWires.AsLinks` puts a resistor between each wire's feet: tried again that way when the mesh fails, and straight away above a hundred wires. The lead and pad metal stays meshed.

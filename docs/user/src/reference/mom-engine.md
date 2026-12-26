---
title: The MoM Engine
slug: reference/mom-engine.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > MoM engine
lede: The planar method-of-moments solver: what it does, what it will not do, and how it works.
keywords: EM, electromagnetic, method of moments, MoM, planar solver, full wave, extraction, Green's function, mesh
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#plain">In plain terms</a></li>
<li><a href="#can-cannot">What can and cannot be simulated</a></li>
<li><a href="#implementation">For advanced users: how circuitRF implements MoM</a></li>
<li><a href="#ports">Ports</a>
  <ul><li><a href="#uncalibrated-port">The Uncalibrated Port</a></li>
  <li><a href="#component-ports">Component ports</a></li></ul></li>
<li><a href="#deembedding">De-embedding</a>
  <ul><li><a href="#validity">The validity condition: an isolated feed</a></li></ul></li>
<li><a href="#adaptive">Adaptive frequency sampling</a></li>
<li><a href="#resonance-search">The resonance search</a></li>
<li><a href="#boundary-cells">Boundary cells: meshing the outline as drawn</a>
  <ul><li><a href="#band">The band</a></li>
  <li><a href="#via-walls">Vias on their outline</a></li>
  <li><a href="#conformal">Conformal cut cells</a></li></ul></li>
<li><a href="#mesh-scale">Stacked regions and the local grid</a></li>
<li><a href="#mesh-convergence">Mesh convergence, and how to check it</a></li>
<li><a href="#budget">What makes a run infeasible</a></li>
<li><a href="#aim">The accelerated solve, and when to use it</a></li>
<li><a href="#faster-solves">Faster solves</a></li>
<li><a href="#refusals">What the engine refuses, and why a refusal is better</a></li>
<li><a href="#cosim">Using EM results in a circuit simulation</a></li>
<li><a href="#worked">Worked example: a microstrip line with a bend</a></li>
</ol>
</nav>

## In plain terms {#plain}

A circuit model of a microstrip bend is a formula: someone measured a family of bends, fitted a
closed-form expression, and published its validity range. It is fast, it is accurate inside that range,
and it knows nothing about *your* bend — not that there is a via 200 µm away, not that the ground plane
has a slot under it, not that the adjacent trace couples into it.

**An electromagnetic solve computes the fields for the artwork you actually drew.** It takes your layout,
your stackup and your frequency range, and returns S-parameters. No formula, no validity range, no
family of measured parts — just Maxwell's equations discretised over your geometry.

What that buys you, concretely:

- **Discontinuities you have no model for** — a bend into a taper into a pad, a coupled section with a
  via in the middle, a matching stub whose neighbour matters.
- **Coupling you did not intend.** A circuit model connects what you wired; an EM solve reports what the
  metal actually does, including the parts you would rather it did not.
- **A number you can hand to a harmonic-balance run.** An EM result is a Touchstone file, and a
  Touchstone file drops into a test bench beside the real device model. That is the workflow that makes
  this worth having rather than a curiosity — see [Co-simulation](#cosim).

It is not free. A circuit model answers in microseconds; a full-wave solve of a small structure takes
seconds per frequency point. Use the model where the model is valid, and the solver where it is not.

This planar solver is one of three circuitRF can use. How it compares with the 3D FEM and FDTD
solvers, and when to reach for one of them instead, is in
[EM Solvers: MoM, FEM and FDTD](em-solvers.html).

## What can and cannot be simulated {#can-cannot}

This is a **planar (2.5D) solver**. It solves conductors embedded in a **laterally infinite, vertically
stratified** medium: metal is horizontal and thin, current flows in-plane, and z-directed current flows
through vias. That is the same class of tool as the commercial planar solvers, and it is *not* FEM and
not general 3D.

### Can

- **Planar conductors on a layered substrate** — any number of dielectric layers, with real
  ε<sub>r</sub> and tanδ. **Dielectric AND conductor loss, in both kernels.**
- **Conductor loss**, from the conductivity and thickness set in the stackup. In the full-wave kernel
  it is a term in the field equation itself — the solved current is the one a lossy conductor
  actually carries, not a perfect conductor's current with a correction applied afterwards — so the
  extra loss at a rim, where the current crowds, comes out of the solve rather than being assumed.
  **Two things bound it and both are measured.** The model is a *sheet*: one current per location,
  so it cannot carry the different currents a real strip's upper and lower faces carry, nor the
  current down its sides. Against the quasi-static kernel's independent thick-strip calculation on a
  re-bisected 50 Ω line, the full-wave answer comes out at **0.63 of it on 1.6 mm FR-4 and 0.73 on
  100 µm GaAs** — under-reading, consistently, and **converging**: refining the mesh at the
  conductor rim changes it by under 1% per step, so this is the model's own limit and not a
  resolution you can mesh your way out of. **The ground plane's share IS included** — see
  [The ground plane's own loss](#ground-loss) below.
  **How much it matters depends entirely on the substrate**, and the FR-4 figure everyone quotes is
  the one where it matters least:

  | Substrate | conductor loss as a share of the total, at 2 / 10 / 20 GHz |
  |---|---|
  | 1.6 mm FR-4, 35 µm Cu, tanδ 0.02 | 6.4% / 3.0% / 2.1% |
  | **MMIC starter — 100 µm GaAs, 3 µm Au, tanδ 0.0006** | **98.5% / 96.2% / 94.6%** |
  | Low-loss laminate 0.508 mm, 35 µm Cu, tanδ 0.0015 | 72.2% / 53.7% / 45.1% |

  On FR-4 dielectric loss dominates and always did. **On the MMIC technology the conductor is
  effectively all of the loss** — which is why "the metal is nearly lossless" is the wrong intuition
  to carry from one to the other.
  **On an antenna this lands on radiation efficiency**: the power the metal absorbs is itemised in
  the power budget as its own term rather than left inside the dielectric residual, and
  [Antennas](antennas.html#numbers) says which way each correction pushes. A measured example — a
  half-wave patch — loses **0.28 points** of radiation efficiency to 35 µm copper on FR-4 at
  2.4 GHz and **4.12 points** to 3 µm gold on GaAs at 60 GHz.
- <a id="ground-loss"></a>**The ground plane's own loss**, in both kernels. The laterally infinite plane the
  stack terminates on is a real conductor: it takes the conductivity and thickness of whichever
  stackup conductor this run returns through, and the run's notes name that layer and its σ. It is
  **not meshed** and costs no unknowns — it enters as a surface impedance on the boundary the solver's
  own Green's function terminates on, which is why it is free.
  **It is worth about a fifth to a quarter of the conductor term** — measured on a re-bisected 50 Ω
  line as **21% on 1.6 mm FR-4, about 11% on the MMIC technology and 25% on a low-loss laminate** —
  so on the MMIC technology, where the conductor term is nearly all of the loss, the plane alone is
  about a tenth of a line's total attenuation.
  Two independent formulations agree on it: the full-wave kernel's surface impedance and the
  quasi-static kernel's incremental-inductance rule come out within **6%** of each other wherever the
  substrate is electrically thin (k₀·h ≤ 0.07). It scales as 1/√σ, as a skin-effect term must, and it
  is **additive** with the signal metal's — the two surfaces do not double-count each other.
  **A ground layer with no conductivity set is a perfect plane, as it always was**, and the run says
  so rather than leaving you to infer it. Set σ on that layer in the technology editor's
  [Stackup](stackup.html) tab to carry the term.
  **In the power budget it is not separable from the dielectric loss** and the line is named for both
  — see [Antennas](antennas.html#numbers). The plane has no basis function to integrate over, so what
  it absorbs can only be reported as part of the residual; on a low-tanδ substrate that is most of
  what the line reads.
- **Arbitrary planar shapes**: lines, bends, tapers, stubs, spirals, pads, coupled sections.
- **Multiple metal levels**, with **vias** carrying z-directed current between them. A via is either
  a placed via primitive or a **drawn region** — a rectangle or polygon on the via entry's drawing
  layer, which is how a plate-sized connection is expressed. A via may pass through any number of
  dielectric layers between its two metal levels; no metal is needed at an interface for it to cross.
  See [Vias](stackup.html#vias).
- **A ground plane** at the bottom of the stack, or an open boundary.
- **Discontinuities and the coupling between them** — which is the entire point.
- **Frequency sweeps**, with [adaptive sampling](#adaptive) so a resonant response does not need a fine
  uniform grid.
- **Radiation.** The top of the stack is an open half-space and the radiation condition is exact — no
  airbox, no absorbing boundary — so an antenna is an ordinary run with one checkbox added. Far-field
  pattern, directivity, gain, radiation efficiency, the itemised power budget, beamwidth per plane and
  polarization all come out of the same solve. See [Antennas](antennas.html), which also carries the
  limits that bound every one of those numbers.

### Cannot

<div class="callout warn">
<span class="label">Read this list before you trust a result</span>
<p>A user who discovers a limit by getting a wrong answer has been failed by the documentation.</p>
</div>

- **Anything genuinely three-dimensional.** A wirebond arcing through air is not a planar structure. Use
  [wBond](wbond.html), which is a separate 3D kernel built for exactly that.
- **Finite substrate extent.** The dielectric layers are laterally **infinite**. A board edge, a cavity
  wall, a shielding can — none of these exist to this solver.
- **A finite ground plane.** The plane is laterally infinite too, so there is no field behind it at all:
  no back radiation, no front-to-back ratio (the metric is present and refused by name), and a
  directivity that reads **optimistic** against a real board, whose plane is finite and puts substantial
  power behind it. A run that can see your pour reports how large it is in wavelengths — the example
  antenna's is 0.78 λ₀ across, the measured board that prompted this work 0.41 λ₀ — but the analysis
  still terminates on the infinite plane. See [Antennas](antennas.html#cannot).
- **Apertures in the ground plane.** A slot in the plane is not representable, so a slot antenna, a
  CPW-fed slot and an aperture-coupled patch are out. Edge-fed, inset-fed and coupled-patch feeds are
  in — see [Antennas](antennas.html#feeds) for which feed to use instead.
- **A dielectric that stops somewhere.** This is the limit most often mis-remembered, because circuitRF
  *does* model **drawn** dielectric artwork — a thin-film (MIM) capacitor's patterned film, tied to its
  plate. That mechanism decides **whether** a layer is in the run, never **where it stops**: inside a run
  every dielectric is laterally infinite. So a radome, a conformal coating or a gain-raising superstrate
  drawn over the patch alone is modelled as covering the **whole run, to infinity** — which moves
  resonance, gain and surface-wave launch. A **uniform** cover above the topmost analysis level —
  passivation, solder mask, a coating, a radome — is in the solve as one more layer of the medium, and
  the run's notes name it with the medium's total height above that level. By default the space beside
  the metal is filled with the cover's material, so the modelled cover is the metal's own thickness
  plus the cover's, as a flat slab. That suits a solder mask, which fills the gaps between traces. For
  a coat deposited over the metal, such as passivation, tick **Conformal** on the cover's
  [stackup row](stackup.html#tab): here and in the uniform-line kernel the cover then starts on top of
  the metal with air beside the metal, and the note says where the cover starts. A 3D solve lays a ticked
  cover as it is deposited: on the metal's top, down its sides and on the floor beside it. For 1 µm of
  ε<sub>r</sub> 7 nitride over a 20 µm wide, 3 µm thick gold line on 100 µm GaAs, a 3D electrostatic
  solve puts the coat's effect on ε<sub>eff</sub> at +2.2 %, against +2.1 % for the same cover starting on
  the metal with air beside it and +6.8 % unticked. This kernel reads +0.9 % ticked and +6.8 % unticked,
  and moves Z<sub>0</sub> by −0.5 % ticked against −1.1 % in 3D. Both settings are flat slabs here: the coat
  on the metal's sidewalls and on the substrate beside it is not modelled, and at these proportions it
  moves ε<sub>eff</sub> by 0.02 %. A stack closed above, by a lid (`Stackup.Top = Ground`) or by a ground plane
  above the levels, ends at the topmost level instead, and the run warns, naming the layers it leaves
  out. See [Antennas](antennas.html#example). **An opening in a cover** (**Opened by**, a passivation
  opened over a pad) is the same limit again: the cover stays across the opening here, and the run's
  notes give the fraction of the layout the mask opens. A 3D solve cuts the opening; on a 200 µm stacked
  probe pad and its feed, opened to 180 µm under 1 µm of nitride and 5 µm of polyimide, the two read
  140.5 fF here and 144.0 fF in 3D. See [Covers and openings](stackup.html#covers).
- **Enclosures and absorbing boundaries.** There is no box. Real planar tools suppress port-to-port
  radiative and surface-wave coupling with box walls or absorbing boundaries; **this kernel has
  neither, by design**, and that is what sets the [de-embedding accuracy floor](#deembedding).
- **Vertical conductors other than vias.** A via is a z-directed current path through the stack. An
  edge-plated wall, a connector barrel, a heatsink is not. A via may cross any number of dielectric
  interfaces with no metal where it crosses, and is solved as one via; what it may not be is long. It
  carries one uniform current over its height, so one longer than k·ℓ = 0.3 at the top of the sweep is
  refused with the frequency to stop at: 39.6 GHz for a 105 µm through-silicon via.
- **Non-planar dielectrics.** A partially milled cavity, a moulded package body, a coating that follows
  the metal — the medium is stratified, so a dielectric is a slab spanning the whole plane or it is not
  representable.
- **Magnetic materials beyond a scalar µ<sub>r</sub> per layer.** No ferrites, no anisotropy.
- **Non-linearity of any kind.** This solves a linear problem and returns S-parameters.
- **A plate capacitance read off a mesh that does not resolve the plate gap.** A thin-film (MIM)
  capacitor's network, feeds and vias are solved normally, and since a port on upper metal
  de-embeds the capacitance itself is in the de-embedded answer — to within 10% of ε₀ε<sub>r</sub>A/d
  while the mesh cell is at most **five times** the plate separation, 1.46× at 12.5 and the wrong
  sign at 25. The shipped MMIC technology's default mesh sits outside that and the run says so in a
  note. Two things that are no longer limits, because they were fixed: the plate sheets used to be
  separated by the capacitor dielectric *plus the lower plate's own metal thickness*, and a port on
  upper metal used to be refused. See [A thin-film (MIM) capacitor](stackup.html#mim).

There is also a **quasi-static kernel** for the special case of a uniform transmission-line
cross-section, which is described below and which is far faster than the full-wave path where it
applies. Its own limits are narrower: no discontinuities, no bends, no stubs, no spirals, no radiation,
no resonance, and no coupling between non-parallel conductors. It models conductor loss through
Wheeler's incremental inductance rule over every lossy surface **including the ground plane**, which
is a different calculation from the full-wave kernel's sheet — so the two do not agree exactly on a
uniform line, and the quasi-static one reads the higher of the two, by the 0.63/0.73 sheet factor
given above. **The ground plane's own term is in both of them now**, and where the substrate is
electrically thin the two formulations agree on it to within **6%** — see below.

## Resistive films {#films}

A film bound to a conductor level ([how](stackup.html#film)) is a surface impedance on the cells it covers: the real
constant `R_s`, frequency-flat, in the same sheet as the metal. Each cell carries its own, so a rooftop that crosses
the boundary takes each half's value, at 0 Hz as at every other frequency.

- **A port must sit on metal.** Its calibration standard is a line of the port's own metal, so a port on film is
  refused by name.
- **The film is not conductor loss.** `PowerFilm` reports what it dissipates, beside `PowerConductor` rather than
  inside it, and the dielectric residual subtracts both.
- **A rooftop merge never crosses a film boundary**, and the boundary between a film and its metal is a gridline with
  no graded fan, because it is not an edge of the conductor. The film's outer edges are graded like any other.
- **Under Band, a film on a curved or angled line is meshed as drawn too.** The film's outline is followed by the band's
  rows and triangles, so every band cell is wholly film or wholly metal; where the outline crosses a row of turned
  rectangles, the row is broken there by a short fan of triangles whose edges lie on the outline. A 40 × 20 µm film turned
  to 45° reads its DC resistance within 0.001 % of the same film at 0°.

## For advanced users: how circuitRF implements MoM {#implementation}

Two kernels ship. circuitRF chooses between them from the geometry and tells you which one it picked and
why.

### The quasi-static kernel — uniform cross-sections

When the selected geometry reduces to straight, mutually parallel, constant-width conductors, it is not
solved as a field problem at all. Its **cross-section** is solved for per-unit-length RLGC, and
everything else follows in closed form.

The unknowns are **charge density on boundary segments** — free charge on conductor perimeters, bound
polarisation charge on dielectric interfaces. Carrying bound charge explicitly is the decision that
makes this cheap: the Green's function stays the **free-space 2D logarithmic potential**, so there are
no Sommerfeld integrals and no special functions, and an arbitrary number of dielectrics costs nothing.
A ground plane is one image.

From there:

```text
[C]  from the real stackup, with ε* = εr(1 − j·tanδ) carried through  →  C = Re(C), G = −ω·Im(C)
[C₀] from the same geometry with every dielectric replaced by air
εeff = C/C₀                    [L] = µ₀ε₀[C₀]⁻¹        (the TEM identity)
[R]  from Wheeler's incremental inductance rule, summed over EVERY lossy surface — including the ground plane
γ = √((R+jωL)(G+jωC))          Z_c = √((R+jωL)/(G+jωC))    →  ABCD of a length-ℓ line  →  S
```

**[C], [C₀] and ∂L/∂n are frequency-independent.** A 1001-point sweep is therefore *one* matrix solve
plus 1001 closed-form evaluations — effectively instantaneous. An optional closed-form
Kirschning–Jansen dispersion correction extends the useful frequency range without needing a solver.

The one place it can be quietly wrong is that dielectric interfaces are laterally infinite and must be
truncated. The truncation distance is a visible setting with a sensible default, and extending it must
not move Z₀ — which is a convergence test you can run yourself.

### The full-wave planar kernel

The general case. It solves the mixed-potential integral equation over the metal.

**Green's function.** The spatial-domain Green's function for a layered medium requires inverting the
spectral form through a **Sommerfeld integral** — oscillatory, slowly convergent, with branch points
and surface-wave poles. circuitRF uses **DCIM** (the Discrete Complex Image Method): the spectral
Green's function is approximated as a sum of complex exponentials by matrix-pencil fitting, and each
term inverts in closed form by the Sommerfeld identity. It is validated against direct Sommerfeld
integration — a second, independent formulation — over ρ/λ from 10<sup>-4</sup> to 10 on both starter
substrates. As a fraction of the free-space kernel at the same ρ, which is what a matrix fill actually
experiences, the error is **≤ 6 × 10<sup>-3</sup> across that span**; strict relative error is
≤ 10<sup>-2</sup> out to ρ/λ ≈ 1, beyond which the fit **refuses** rather than extrapolating.

**Basis functions and mesh.** Rectangular **rooftop** basis functions on a **tensor-product grid**.
Near a diagonal or curved edge the metal leaves the grid and is meshed as drawn, by a band of rotated
rows, curved rows and triangles — see [Boundary cells](#boundary-cells). The unknown count is basis functions, not cells: a rooftop spans
a pair of adjacent cells. Two settings change what the grid's cells are: a via-joined region can be one
sheet, and the grid can be local rather than shared — see
[Stacked regions and the local grid](#mesh-scale).

**Edge mesh.** Current density has a 1/√d singularity at a conductor edge, and a uniform mesh
under-resolves it badly — which shows up directly as wrong loss and wrong Z₀. So every conductor edge
gets 2–4 geometrically graded cells, the outermost a small fraction of the conductor width and growing
inward by a ratio of about 1.5–2. The reference length for that grading is the **conductor width**, and
that choice is measured rather than assumed: on the FR-4 reference structure it lands 0.18% from the
converged limit at N = 552, where the alternative reference needs N = 7,562 for a comparable answer.

Which edges get a graded fan: an axis-parallel edge long enough to carry the crowding (at least a fifth
of its conductor's extent across it), an edge that ends the conductor (both of its corners convex — an
end cap or a line's open end), and both edges at every **re-entrant corner** where a horizontal edge
meets a vertical one: an inset feed's notch, a step in width, a T-junction. The current is most strongly
singular at a re-entrant corner, so that is where the fan matters most. An edge shorter than the
detail floor gets none. A diagonal or curved edge gets the same graded rows a horizontal or vertical
edge of the same metal would get, built along it by the band; on the staircase it gets none, since a fan
on a staircased edge does not help. The mesh report says how many re-entrant corners were graded. Copper drawn as several shapes
that overlap or share an edge is merged into one conductor before any of this is decided, so how the
artwork was drawn — one polygon, or abutting pieces from an import — does not change which fans it gets.

**The fill.** With a rectangular mesh and source and observer in one plane, the **inner integral is
closed form** — six of them, checked against adaptive quadrature to 10<sup>-12</sup>. That is why the
classic "nearly touching cells" problem is not where the difficulty lives here: only the outer integral
is numerical, and it sees a continuous function with a kink, which is a quadrature-order question.
Against an ε<sub>r</sub> = 1 reduction where the kernel is exact, the assembled matrix is right to
**5.0 × 10<sup>-6</sup>**.

**Vias.** A via carries one uniform current over its whole height. Its integral over that height is
split the same way the in-plane one is: the part that is singular where two points of the via come
close is integrated in closed form, and the smooth rest by quadrature. A via that passes through
several dielectric layers is integrated layer by layer, and where its two layers meet, the term that
crosses the interface is taken in closed form too. The charge the dielectric step induces on the via
needs no term of its own, because the layered Green's function already carries it. Against a 3D solve, a
via through ε<sub>r</sub> 10 and ε<sub>r</sub> 3 agrees as closely as the same via through one
dielectric does.

**The solve.** A dense complex factorisation per frequency, or — optionally — an iterative solve
against a grid-accelerated matrix–vector product. The dense one exploits the fact that the matrix is
symmetric: it factors it **in place**, in half the arithmetic a general solver would use, across
every core your core-count setting allows. The accelerated path computes the same answer a different way,
to its own accuracy gates; its win is **working-set memory**, roughly 4× less past about 900 unknowns,
while the *time* crossover is much later, around 3,700 unknowns. Below that the dense path is faster.
**Its unknown ceiling is never below 12,000 on a single-metal-level structure with no vias**; past
that it is the count your memory allows, as for the dense solve.

**De-embedding.** A two-line calibration; see [De-embedding](#deembedding).

### Which kernel ran, and why

The EM Setup panel names it, with the reason. The quasi-static kernel is chosen when the geometry
reduces to a uniform cross-section — and when it does, the panel shows you the cross-section it
extracted: *"uniform 2-conductor cross-section · W = 2.9 mm · ℓ = 20 mm"*. If it does not reduce, the
refusal is specific: *"this geometry has a bend at (x, y)"*, not a vague failure.

## Ports {#ports}

### What a port is

A port is where power enters or leaves the structure. In this engine every port is the same thing: a
**voltage source impressed across a cut in the metal**, driving the current that crosses that cut. The
solve excites one port at a time to build the S-matrix.

The two port types differ in **where the cut is** — at the end of a conductor, or in the middle of one
— and everything else about them follows from that one difference.

### How you define one

**A port is a label, not a new kind of shape.** The Port tool (<kbd>P</kbd> in the layout editor) places an
ordinary layout label with its port flag set, which is why a layout carrying ports is still just a layout.

- **Numbering comes from the label's own text.** `1`, `P1`, `p2`, `#3`, `Port 4` all parse. A label that
  names no number is auto-numbered to the lowest free one rather than refused.
- **Two labels naming the same number is a refusal by name**, not a silent win for one of them.
- **The direction is inferred from geometry where it can be, reported, and refused when it cannot.** A
  label at the exact corner of a conductor is equally close to two edges — and guessing reverses the
  direction of current into the structure, which is a hard π in S₂₁: smooth, plausible, and completely
  invisible in a magnitude plot. So it is named and refused: *"Port 1 is ambiguous… Move the label."*
  Every resolved port reports the cut it landed on and which way current flows in. **Read that report.**
- **The type lives on the label; the reference impedance lives in the EM setup**, per port. A cut across
  the middle of a trace is a different port from one driven at its end, so it is drawn; 50 Ω against 75 Ω
  is one port measured twice, so one layout can be measured at either by two setups. Where every kind
  of port is stored is [Where a port is stored](em-setup.html#port-storage).

### The three port types

| Type | Where the cut is | Is it de-embedded? | Use it for |
|---|---|---|---|
| **Edge port** *(the default)* | One mesh cell in from a conductor's **end face**, referenced to the ground plane | **Yes** — the [two-line calibration](#deembedding) removes the port discontinuity, so what you get back is your structure's own response | Anything power flows **into or out of**: a line, a bend, a filter, a matching network, a coupler — every structure you would measure on a fixture or a probe station |
| **Internal delta-gap port** | An **interior cut** of a conductor, with metal on both sides, at the mesh gridline nearest where you put the label | **No, and it cannot be** — there is no feed outside the cut to remove. Its S-parameters are reported at the gap, in the reference impedance you set | A **series** element embedded in the metal (a series R, L or C you will attach in the schematic), or a **device terminal in the middle of a structure** |
| **Internal port** | Between the metal **and the ground plane**, at the point you put the label. It does not cut the trace. With its **Return** set to another layer, between the metal it stands on and that layer's metal | **No, and it cannot be**, for the same reason. Its S-parameters are reported there, in the reference impedance you set | Anything that returns to **ground**: a bypass capacitor, a grounded resistor, a device terminal that returns to ground. With a Return layer: a part **between two levels** |

**The decision rule is two questions.**

1. **Does the power cross the boundary of your drawn metal?** If it comes in from a connector, a probe,
   or the next block along — it is an **edge port**, on that boundary.
2. **If not: does your component go IN LINE with the trace, or DOWN TO GROUND?** In line means breaking
   the conductor and putting something across the break — an **internal delta-gap port**. Down to
   ground means an **internal port**, placed on the metal at the point that goes to ground.

**A part between metal on two levels** — a capacitor from a pad on the top level to a pad on a buried
level — is an **internal port** on one pad with its **Return** set to the other pad's layer. See
[Putting a component between metal on two levels](#two-level-part).

<div class="callout note">
<span class="label">You do not have to draw the via</span>
<p>An internal port's second terminal is the ground plane, so its current has to <em>get</em> there —
and in a planar solver the only thing that carries current downward is a via. <strong>That via is the
solver's job, not yours.</strong> Put the port on the metal at the point you want referenced to
ground:</p>
<ul>
<li><strong>If you drew a via there, the port drives your via</strong>, at the size and shape you drew
it.</li>
<li><strong>If you did not, one is built for you</strong> before meshing, and the run's notes say so
and give its size.</li>
</ul>
<p><strong>How big is the built one?</strong> A square of <strong>your technology's default via
drill</strong> — 0.305 mm on the PCB starter, 60 µm on the MMIC one. If the technology declares no
default via size, a quarter of the substrate height is used instead and the notes say that is what
happened. <em>It is deliberately not a mesh cell</em>: that path is real metal and its inductance is
part of what the port sees, so sizing it from the mesh would make your answer move when you refine
the mesh — which is the one thing refining a mesh must never do.</p>
<p>Either way the path is <strong>in the answer</strong>. If its size matters to you, draw the via and
the solver will use yours.</p>
<p>The built path runs straight down to the plane. Metal of a lower level under the port is not joined to
it, so an internal port on a pad that has another level's metal beneath it is not a port between those
two pads.</p>
</div>

<div class="callout note">
<span class="label">Where the negative terminal actually is</span>
<p>The ground plane an internal port returns to is <strong>not</strong> chosen per port: it is the
ground-designated conductor in your technology's stackup, and it is the negative terminal of
<em>every</em> port in the run — edge ports included. Which conductor that is, and how to change it,
is <a href="stackup.html">The stackup</a>.</p>
</div>

### The Uncalibrated Port {#uncalibrated-port}

An edge port can be made an **Uncalibrated Port**: the **Uncalibrated port** box in its Properties
([Ports](layout-editor.html#ports)), `PortUncalibrated` on its label. Every port a
[cut cell instance](em-setup.html#cell-instances) gets is one, always.

**What it is.** An edge port driven against the ground plane at its cut, and **never de-embedded**. Its source returns
through the plane at every frequency, whatever the setup's edge-port return says, and its S-parameters are reported at the
cut in its own Z₀. It is not an internal port (that one does not cut the trace) and not a delta gap (that one has metal on
both sides): it is an edge port with the calibration taken away. The run's notes name each one (*"It is an Uncalibrated
Port: driven against the ground plane at its cut and not de-embedded, so its launch is in the result"*), and so does the
Touchstone's port line: `edge, uncalibrated (not de-embedded)`.

**What the result carries that a calibrated port removes.** The launch: the half mesh cell beyond the cut, and the grounded
source's own small series impedance and shunt admittance — the planar counterpart of a 3D lumped port's sheet. Against the
de-embedded answer of the same layout, on isolated lines on 100 µm GaAs:

| Line | 5 | 10 | 15 | 20 | 25 | 30 GHz |
|---|---|---|---|---|---|---|
| 72 µm wide, 1200 µm long: max \|ΔS\| | 1.5e-2 | 2.6e-2 | 2.7e-2 | 1.3e-2 | 2.3e-2 | 2.3e-2 |
| 10 µm wide, 300 µm long: max \|ΔS\| | 5.4e-3 | 1.0e-2 | 2.1e-2 | 3.4e-2 | 4.2e-2 | 7.0e-2 |

So within 5.4e-3 … 7e-2 of the calibrated answer from 5 to 30 GHz, and passive at every point. The difference depends on
where the line's standing wave puts the launch: a 72 µm line 600 µm long reads 5.6e-2 at 20 GHz. Judge it against your
band and the size of the effect you are looking for.

**Why it exists, and when to choose it.** A calibrated port needs its feed clear of other metal: the calibration standard is
an isolated uniform line, and it is only the feed's own neighbourhood when the feed is isolated
([The validity condition](#validity)). On a GaAs stack that is hundreds of µm — 5 substrate heights from a neighbour that
carries a port of its own, 2 from one that does not. No device's pins can be that far apart. This was measured on a
three-pin site — lines meeting a vacated device from the left, the right and below, an edge port on each face:

| Pin spacing | 20 µm | 40 µm | 80 µm |
|---|---|---|---|
| Calibrated edge ports | refused before meshing | refused before meshing | refused before meshing |

The refusal is the feed-isolation rule: the source line runs 5, 15 and 35 µm from the gate's and the drain's feeds, where
500 µm is needed, and a perpendicular pin cannot be grouped into one calibration. A source grounded on a via, with no port
of its own, did not help: a passive neighbour still needs 200 µm. Two pins facing each other in line do calibrate. The same
site with every port uncalibrated solves, passive and reciprocal. Choose an Uncalibrated Port where a calibrated one is
refused for nearby metal, or where the launch is small next to what you are measuring.

**What it costs and what it saves.** It grows no feed lead, solves no calibration lines, and is never refused for nearby
metal. A run past memory only because it calibrates its drawn ports is solved with them uncalibrated, and says so
([the budget](#budget)). A run with uncalibrated ports is 3–8× faster than the calibrated one, which solves its standards beside the
structure (4.0 s against 13.8 s, and 4.9 s against 39.3 s, on the lines above). What it costs is the launch, above.

**On a thick substrate the port radiates.** The port's current runs from the ground plane up to the line. On a substrate a
quarter of a wavelength tall that is a short antenna, and the power it radiates is in the result, as it would be for a via
of that height. The post's own inductance is not: a 756 µm via under each end of a 140 µm line adds about 1 nH, and the port
adds none.

| Ports in phase, 140 µm line on 750 µm of silicon | 20 GHz | 32 GHz | 40 GHz |
|---|---|---|---|
| Resistance, Uncalibrated Ports | 0.2 Ω | 10.8 Ω | 25.3 Ω |
| Resistance, a drawn via under each end and an internal port at its foot | 0.3 Ω | 10.8 Ω | 25.3 Ω |

Ports driven against each other nearly cancel it, so a spiral whose two leads leave side by side keeps its series
inductance and resistance. Past a quarter wavelength in the dielectric the run's notes name the port, its height and the
frequency the quarter wavelength falls at.

**At a cut cell instance's pins.** The faces a cut leaves are Uncalibrated Ports. Cutting a 200 µm section out of a 72 µm
line and putting it back as an ideal line of its length reads 6.1e-2 against the whole line at 20 GHz, where calibrated
faces read 1.7e-2. In 3D a cut instance's ports are lumped sheets from the face to the return, and the sheet's height is
part of the result: the same cut reads 8.0e-2 at 20 GHz on EMerge, almost all a phase lag of about 30 µm of line per face
([A cell instance cut out](em-3d.html#cell-instance-ports)).

### What each one looks like in the layout

{{ui: ports-edge}}

A Klopfenstein taper with an edge port on each end — the ordinary two-port setup, and what a correct
one looks like. Each port draws **a bar across its own end face** (where current crosses into the
structure) **and an arrow along the direction it flows in**. A dashed leader ties the label to the bar
when the two are not in the same place, so the mark stays readable wherever you put the text.

Three things worth reading off this picture:

- **Each bar is the width of the metal at ITS OWN end**, not the width of the part. On a taper those
  are very different numbers, and the bar is how you check the solver agrees with you about which face
  you named.
- **The labels sit at the centre of each end face**, not at a corner. A label at a corner is equally
  close to two edges, and the run refuses it rather than guessing — because guessing reverses the
  direction of current into the structure, which is a hard π in S₂₁ and invisible in a magnitude plot.
- **Both arrows point inward**, at each other. Current flows *into* the structure through every port;
  that is what a port's direction means, on both ends of a two-port.

{{ui: ports-internal-gap}}

A 50 Ω line with the same two edge ports on its ends and an **internal delta-gap port in the middle** —
where a series component would go. Holding the width constant is what makes the comparison readable:
the only thing that differs between port 3's mark and ports 1 and 2's is the mark itself.

An internal delta-gap port is drawn as a **different mark on purpose**: two bracketed bars facing each
other across a break in the metal, overhanging the conductor top and bottom, with the arrow running
through the break. An edge port's mark says *a boundary, and which way in*; a gap's says *a break, and
which way across*. At a glance they are not each other.

The gap is drawn **where you placed the label**, because that is where the cut is. An edge port's bar
is always snapped to the conductor's end face, however far from it you put the text.

{{ui: ports-internal}}

The same line with an **internal port** at its centre — where a bypass capacitor or a grounded
resistor would attach. (A via is drawn here as well, to show the case where you have one; the port
does not need it.) Its mark is deliberately unlike the other two: **a plain ring round the point.**

The reason is that the other two marks are statements about a plane the current crosses *in the
layout* — an edge port's bar across an end face, a gap's brackets either side of a break — and both are
oriented by the direction current flows. **An internal port has no such direction**: its current
leaves the metal downward, out of the plane the layout draws. The ring says *the port is here*,
without claiming a direction the port does not have.

The ring used to carry a schematic ground symbol hanging below it. It said *the other terminal is the
plane* — which is true of every internal port and never varies, so it was ink on every one of them
that told none of them apart, and over dense artwork it read as clutter. The ring alone carries what
actually varies.

Its **polarity is fixed and you do not set it**: the + terminal is the metal and the − terminal is the
ground plane. Rotating the label does nothing, because there is nothing for a direction to mean.

**Like the gap's break, the ring is drawn at the real thing once a mesh exists.** Before you compute
one it is a fixed fraction of the conductor's width — a legible glyph, not a dimension, so do not
measure it. After, it is drawn round the **actual footprint the mesh resolved**: the cells the port
drives, centred on them, with a dashed leader back to your label when the two are not in the same
place. That is how you see a via that meshed smaller than you drew it, or the size of the path the
solver built for you. Editing the layout drops the mesh and the ring reverts to its glyph size.

### How wide is the gap, really?

**The gap is the mesh's, not the artwork's.** The cut is a mesh gridline, and the excitation drives the
pair of cells either side of it — so the length of conductor the gap occupies is those two cells, set by
*Cells per wavelength* and the rest of the mesh settings. **Nothing you can draw changes it.**

The drawing follows that, and says which of the two things it is showing:

- **Before you compute a mesh** there is nothing to measure, so the break is drawn at a fixed fraction
  of the port's width — a legible glyph, not a dimension. Do not measure it.
- **Once the mesh is computed** the break is drawn at **the real thing**: the two cells either side of
  the cut, with the brackets on the mesh's own gridlines so you can read them against the overlay.

{{ui: ports-gap-mesh-width}}

The mark also moves to the cut. A gap can only fall on a gridline, so if your label sits between two,
the brackets go to the gridline that was chosen and a dashed leader runs back to your label — **the
snap, drawn**, rather than only reported in the notes.

**If you edit the layout, the mesh is dropped and the break reverts to its glyph width.** That is
deliberate: a stale width left on screen would look exactly like a live one.

**Refine the mesh and the gap gets shorter**, which is what makes it a better approximation to a point
discontinuity. There is no other lever.

<div class="callout warn">
<span class="label">Do not draw a slot in your metal for an internal port</span>
<p>The conductor stays <strong>continuous</strong> and the port cuts it. Drawing a physical gap makes
two separate conductors with two end faces — which is a pair of edge ports, and a different structure.</p>
</div>

### How to choose, in practice

- **Two-port and multi-port passive structures** — everything from a bend to a Wilkinson — are **all
  edge ports**. This is the overwhelmingly common case.
- **A structure you will attach a component to in the middle** — a series capacitor breaking a line, a
  resistor across a gap — gets an **internal delta-gap port** at the break, plus edge ports wherever
  power actually enters. Simulate the metal in EM, connect the component in the schematic, and the two
  meet at the gap.
- **A component that returns to ground** — a bypass capacitor, a grounded resistor — gets an **internal
  port** at the point it attaches, plus edge ports wherever power enters. Drawing the via is optional;
  the solver builds one if you have not.
- **An active device embedded in your artwork** is the same pattern: an internal port at each terminal
  you will attach the device model to — a delta gap where the terminal sits in the trace, an internal
  port where it returns to ground.
- **If power crosses your metal's boundary, use an edge port.** The two types report at different
  planes and give different answers; which one is right is set by where the power actually goes, not
  by which is cheaper to compute.

<div class="callout note">
<span class="label">What an internal port costs you, stated plainly</span>
<p>A delta gap is <strong>one mesh cell wide</strong>, and the cut lands on the nearest mesh gridline
to where you put the label — not exactly where you clicked. The run reports how far it moved, and
refining the mesh there is what closes both gaps: it puts the cut closer to where you asked, and it
makes the gap a better approximation to a point discontinuity.</p>
<p>An internal port's cost is the same in a different currency: it drives the cells of the via
footprint that the mesh resolved, so a coarse mesh drives a smaller via than the one that is there.
The run reports the area it got.</p>
<p>Neither has a calibration to fall back on, so the mesh is the only lever for both.</p>
</div>

### Setting the type

**EM Setup panel → Ports.** Each port gets a row with its reference impedance and a **type** dropdown —
Edge, Internal delta gap or Internal. The rows come from the port labels in your layout, so the port *count* is
the geometry's. The impedance is the setup's; a type chosen in the row is written to the port's label, so every
setup on that layout sees the same type.

**The type only appears for a full-wave planar analysis.** Both internal port types are full-wave
features, and the uniform-line (quasi-static) kernel has neither — the row shows a reference impedance
and nothing else there.

That is a property of what the uniform-line kernel *is*, not a gap in it. It never meshes the plane at
all: it solves a **cross-section** for per-unit-length RLGC and forms the network of a length-ℓ line in
closed form, so its ports are the two ends of that line by construction. There is no gridline in the
middle to cut, no pair of cells to drive across, and no mesh whose refinement could shrink a gap. (It is
the same fact that makes de-embedding a no-op there: the reference planes are the line's ends exactly,
so there is no port discontinuity to remove.)

**If you need an internal port on a uniform line, set Analysis to the full-wave planar kernel
explicitly.** Do not leave it on Auto for this. A uniform line with a gap or a via on it is still a
uniform *cross-section* as far as the geometry is concerned, so Auto picks the cheaper uniform-line
kernel — and that kernel has nowhere to put the port. **circuitRF refuses that combination by name rather than
running it**, because the alternative is a complete, plausible two-port answer for a line without the
gap you asked for. The refusal names the remedy: change the analysis, or change the port back to an
edge port.

Three rules the panel enforces:

- **An internal port must sit on the metal**, not just near it. An edge port's label may sit slightly off
  the end face it names; an internal one cuts the conductor, so it has to be on the conductor.
- **A delta-gap port must state its direction.** For an edge port the direction can be inferred from the
  nearest conductor boundary. A label in the middle of a conductor is roughly equally far from all four
  edges, so there is nothing to infer from — and the direction is what decides which way positive
  current crosses the gap. Rotate the port to point the way current should flow across the cut.
- **An internal port states no direction at all**: its terminals are the metal and the ground plane,
  so the polarity is decided by what the port is — + is the metal, − is the plane. Rotating the label
  does nothing. It does need to be **on the metal**, because that is where its + terminal is.

A gap in the middle of a conductor is a **series** source: it drives the two halves in antiphase, so a
gap at the centre of a symmetric line gives S₁₃ = −S₂₃, not +. That sign is real physics, not a
convention you can flip, and it is why the direction is required rather than guessed.

### Component ports {#component-ports}

A **component port** is a port across a placed part's own two pads, named in the EM setup by the part's
reference designator ([Component ports](em-setup.html#component-ports)). Nothing is drawn for it, and on this
engine it is an internal delta-gap port. A placed **cell instance** that is not a footprint part is cut out instead: its
metal leaves the problem and each connected pin's face is an [Uncalibrated Port](#uncalibrated-port)
([Cutting out a cell instance](em-setup.html#cell-instances)).

A delta gap cuts metal, and between a part's two pads there is none: the part itself bridges them on the
board, and the solver does not mesh it. So the setup's problem gains **a strip of metal across the part's gap**,
on the pads' layer and as wide as the two pads share across it, and the strip is **cut at its middle by an
internal delta gap**. The port's + side is one pad, its − side the other, and its current flows through the
strip. The strip and the cut exist in the solved problem only; the layout is not changed, and the run's notes
say what was built for each part.

A part is left out, with a warning naming it and why, when no such strip can be built: its pads do not face
each other along x or y, they share no width across the gap, they are on one net, copper runs across the gap
between them, they are on two copper layers, or the strip would touch other copper. Its S-parameters are
reported at the cut, as any delta gap's are, and it is not de-embedded. Pads that the copper joins elsewhere, as a
Wilkinson's ring joins its resistor's, are not a reason to leave the part out: the cut is then one more cut in a
loop, which is what a delta gap is anyway, and the run warns that the 0 Hz row reads that loop
([A part across a loop](em-setup.html#component-port-loop)).

### Auto-ports and the feed extension {#feed}

**You do not have to add a feed line to your artwork.** Place a port on the part you drew and press
Simulate.

This matters more than it sounds. The de-embedding calibration standard is an isolated **uniform line**
of the port's cross-section, and the calibration is only valid if your metal looks like that line for
the distance the standard replaces. A taper's flanks are oblique from the first cell, so it does not. So
before meshing, each port's own polygon is **extruded outward from its drawn end face** by however much
uniform line the calibration is short of; afterwards the lead is removed exactly, as a matched section
in the line's own Z_c, using the propagation constant the calibration already measured.

Three properties of that are load-bearing:

- **The reference plane is still your drawn metal edge.** The lead moves where the *error box* is
  measured, never where the *answer* is reported.
- **A feed that is already uniform grows nothing**, so a structure that never needed this is unchanged
  bit for bit. Running out of metal counts as uniform — a short line is a short structure, not a flared
  one.
- **Every case it cannot be sure of is declined, not guessed.** An end face that is not a single
  straight segment, a port whose level is ambiguous, a lead that would run into other metal: all
  declined, with the warning you would have got anyway. Moving metal you drew would be a worse failure
  than the one being fixed.

An [Uncalibrated Port](#uncalibrated-port) grows no lead at all: it is not de-embedded, so it has no calibration to be
short of. Where metal leaves no room for a lead or a clear feed, it is the port that still builds.

### Port Z0

Default 50 Ω, editable per port in the EM Setup panel. It is a **renormalisation** applied to the
result, not a property of the geometry — the solve does not change.

### The ground reference — every port's negative terminal

**Get this wrong and everything downstream is wrong.**

**Every edge port and every internal port in a full-wave run returns through the same plane: the
stackup's ground.** It is not something you set on a port — it comes from the *technology*, by one
rule:

> the **top surface of the highest conductor marked as a ground reference that lies below the signal
> level**. If no conductor is marked, the stackup's bottom boundary condition is used instead, and the
> run says so.

**On a stackup with several metal layers this matters and is worth checking.** Which levels take *part*
in the analysis is yours to choose (the EM Setup panel's analysis-level checkboxes). Which one is
*ground* is not a port setting — **to return through a different conductor, designate that conductor as
the ground reference in the technology editor.** The run's notes name the plane it resolved, its height,
and the signal level it sits below.

**An internal delta gap may return through drawn metal instead.** Set its **Return** in the port's
Properties to **Coplanar ground** or **Second conductor**, click **Pick**, then click the conductor it
returns through. The port then cuts that conductor too, at the same station, and drives the two cuts
against each other, so what it measures is the loop between the two conductors rather than the loop
down to the plane. The return conductor may be on another level. The two cuts are two series sources,
one in each conductor: it is not a port from one level's metal to the other's.

Two consequences of the plane being the stackup's:

- **It is modelled as laterally infinite.** A finite ground pour is not that, and a via to a
  ground-designated conductor that is *not* the resolved reference is dropped by name rather than
  treated as the plane. **If you have drawn the pour, the run now measures it and tells you how big it
  is in wavelengths** — its size, its area, and, the number that actually matters, how far it extends
  *beyond* your own metal. The pour is still not meshed and reading it changes none of the numbers
  beside the note; what it buys you is knowing whether "laterally infinite" was a fair description of
  your board before you trust a result that assumed it. On a plane that is a fraction of a wavelength
  across it is not, and the errors all run the same way: no back radiation at all, and a gain and
  directivity that read high.
- **Any other reference is refused, not approximated** — an edge port returning through drawn metal,
  an internal port returning anywhere but the plane, a differential pair, or a port driven between two
  levels at a via. Each is named in the refusal.

Coplanar waveguide is the case people expect to work and it does not: its return is the adjacent
coplanar conductors, which is a different port model rather than a different layer, and this kernel
does not build one.

## De-embedding {#deembedding}

### What it does

A raw port excitation includes the **port discontinuity** — the local field disturbance where the
excitation is applied, which is an artefact of the simulation and not a property of your structure.
Reporting those S-parameters as the structure's response is simply wrong. De-embedding removes it.

circuitRF uses a **two-line calibration**: it simulates a short and a longer uniform reference line of
the port's cross-section, extracts the port's own reflection and the line's propagation constant, and
removes them.

<div class="callout note">
<span class="label">This is about edge ports. An internal delta-gap port is not de-embedded.</span>
<p>A two-line calibration removes a <em>feed</em>. An interior cut has metal on both sides, so there is
no feed outside it — nothing to calibrate against, nothing to remove, and no line impedance to
reference the answer to. An internal port's S-parameters are reported <strong>at the gap itself, in the
reference impedance you set for it</strong>, and the run's notes say so whenever one is present.
Everything below in this section concerns edge ports.</p>
<p>An edge port can opt out too: an <a href="#uncalibrated-port">Uncalibrated Port</a> is driven at its cut and reported
there, launch included, and every cut cell instance's ports are such ports.</p>
</div>

### Where the reference plane sits {#reference-plane}

A calibrated edge port is measured at the **drawn metal edge**. The port's
[De-embed distance](em-setup.html#deembed-distance) moves that plane into the port's line: the same calibration has measured the
line's γ and Z<sub>c</sub>, so the length between the edge and the new plane is taken off the answer exactly, its loss
included. A 20 mm line with one plane moved 8 mm in is the 12 mm line: on 1.6 mm FR-4 the two agree to
|ΔS| 1.4 × 10⁻³ and a VSWR of 1.003 between their reflections, up to 6 GHz.

What is taken off is **the port's own line, not the metal that is drawn there**. While the metal between the edge and
the plane is that line, the two are the same thing. Past a width step, a bend, a tee or metal closer than the
calibration's clearance they are not, and the run says so: which port, how far in the change is, and how much of the
distance lies beyond it.

<div class="callout warn">
<span class="label">An inset-fed patch: stop at the patch's edge</span>
<p>Moving the plane along the feed to the patch's edge is exact. Inside the inset the feed runs between two pieces of the
patch and is a different line, coupled to them. On a 2.4 GHz patch on 1.8 mm FR-4 with an 8 mm inset, the plane moved
to the inset's end was compared with a port to ground there and no feed: a VSWR of 1.7 between the two reflections at
the match, and 2 to 24 across the rest of 2.3–2.5 GHz. For the patch's own impedance at that point, draw the patch
without its feed and put an Internal port there.</p>
</div>

The planes are drawn over your layout, and each moved plane is in the run's notes and in the Touchstone file's header.

One more property of the method, worth stating because it is a property and not a gap: **the
de-embedded S-matrix is referenced to the line's own Z_c, and the calibration cannot determine it.**
Z_c is recovered from γ and the per-unit-length capacitance, differenced between the two standards so
the end effects cancel exactly. The assumption that C is frequency-independent is that route's real
cost, and it is measured at 0.4% / 2.3% / 6.3% at 1 / 5 / 20 GHz.

### The accuracy limit is radiation, not the algebra

The calibration algebra is **exact**: a de-embedded uniform section comes out perfectly matched at the
two lengths the calibration was solved from (|S₁₁| = 8.5 × 10<sup>-16</sup>), and two independent routes
to γ agree to between 2.5 × 10<sup>-4</sup> and 3.9 × 10<sup>-3</sup> across 2–10 GHz.

What limits the answer is **direct radiative and surface-wave coupling between the two ports**. It
decays only algebraically, and there is no term for it in a "box + matched line + box" model. Measured
on 1.6 mm FR-4, a section that *should* be perfectly matched reads:

| Frequency | \|S₁₁\| of a section that should read zero |
|---|---|
| 2 GHz | 3.9 × 10<sup>-4</sup> |
| 10 GHz | 6.0 × 10<sup>-3</sup> |

That is an f² scaling — and, importantly, it is **not monotone in the standard's length**, which is how
it was identified as coupling rather than as calibration error.

<div class="callout note">
<span class="label">What that means for you, in one line</span>
<p>A de-embedded answer here is good to <strong>a few parts in 10<sup>3</sup> at 2 GHz and a few parts
in 10<sup>2</sup> at 10 GHz</strong>, and <strong>a longer feed does not improve it</strong>. Real planar
tools suppress this with box walls or absorbing boundaries; this kernel has neither.</p>
</div>

### Rules of thumb for port setup

All of these follow from one fact: **de-embedding accuracy is limited by radiation, so a port whose feed
radiates cannot be cleanly de-embedded.**

- **Keep ports apart.** Port-to-port coupling is the error floor, and it grows as f². If you can place
  the two ports on opposite ends of the structure rather than on the same side, do. *Rule of thumb: at
  least a few substrate heights of separation, and more at the top of your band.*
- **Do not lengthen the feed to fix accuracy.** It does not work — the coupling is direct, not through
  the line — and it costs solve time. This is the counter-intuitive one, and it is measured.
- **Keep the feed's own cross-section uniform for the calibration's run.** The solver grows the uniform
  lead it needs, but **a lead lengthens a feed, it cannot move a neighbour sideways.** A neighbour that
  **carries a port of its own** inside the calibration's run is never just a warning: if its port is at
  the **same reference plane** as yours the two are [calibrated together](#group), and otherwise the run
  is **refused**. One that carries no port is **reproduced in the standard** instead, as long as it runs
  straight past the port — see [the validity condition](#validity) directly below.
- **Use a feed width the mesh can resolve.** The edge mesh needs several cells across the conductor; a
  feed narrower than a few cells is under-resolved exactly where the port excitation is applied. *Rule
  of thumb: at least 3–5 cells across the feed width, which is what the default mesh settings give you
  if you leave them alone.*
- **Port the *end face*, not a corner.** A label at a corner is ambiguous and will be refused; a label
  on a clean straight end face resolves without a guess.
- **None of this applies to an internal delta-gap port**, which is not de-embedded at all. Its accuracy
  is set by the mesh at the cut, not by radiation between feeds.
- **Watch the band, not just the centre.** Everything above degrades with frequency. If your structure
  is fine at 2 GHz and strange at 12 GHz, suspect the port before the geometry.

### The validity condition: the standard has to be the feed's own neighbourhood {#validity}

The calibration standard is a **uniform line of the port's own cross-section**. That is not a tolerance,
it is what the standard *is* — so when the standard's cross-section is not the feed's, the error box is
measured on a structure that is not the one being corrected, and the peel divides that mismatch by a₂₁²,
which is of order 10⁻⁴ at 1 GHz.

**The error that produces is not mild.** Measured against the exact cross-section answer on two straight
254 µm microstrips 246 µm apart on 0.9 mm FR-4, ports at all four ends:

| f | S₁₁ (exact) | S₁₁ (de-embedded) | S₂₁ (exact) | S₂₁ (de-embedded) |
|---|---|---|---|---|
| 1.0 GHz | −19.09 dB | −0.08 dB | **−0.11 dB** | **−22.75 dB** |
| 3.4 GHz | −9.91 dB | −0.85 dB | −0.84 dB | −13.23 dB |
| 7.0 GHz | −6.52 dB | −4.01 dB | −1.88 dB | −13.07 dB |

Non-passive at 48 of 51 frequencies, and **a finer mesh does not help** — it computes the wrong error box
more accurately. Doubling the cells per wavelength on a real board moved S₁₁ by at most 0.19 dB and left
the answer non-passive at every point.

**That table is what the two-line calibration does on this geometry when it is forced to describe it
with one scalar per port.** It is the size of the error the condition below exists to prevent — not
what circuitRF publishes for this structure, which [calibrates those four ports as a
group](#group) and comes back at the accuracy floor.

**So the clearance is a condition, it is enforced, and it is two numbers:**

| The nearest other conductor | Clearance it needs | Inside it |
|---|---|---|
| carries a port of its own, at the SAME reference plane | **5 substrate heights** | **calibrated together, as one group** |
| carries a port of its own, somewhere else | **5 substrate heights** | **refused** |
| carries no port (a passive trace, a ground pour) | **2 substrate heights** | **put into the standard** |

Both are measured across the port's own profile, over the run of line the standard reproduces, and both
scale with **substrate height** — not with line width, and not with the neighbour's width. That was
measured rather than assumed: a 4× change in line width moves the threshold by 5%, and a 5 mm ground pour
behaves like a 254 µm trace to within 2%. A neighbour carrying a port needs 2–3× the clearance of one
that does not, because it brings a second port's error box and the mutual terms with it; one number for
both cases would either refuse designs that are fine or pass designs that are 18 dB wrong.

#### A neighbour that carries no port is reproduced, not refused {#passive-neighbour}

A conductor that is merely *there* — a passive trace, an adjacent net, a ground pour — leaves **one
driven mode** at the reference plane, so the error box can stay what it has always been. The standard is
therefore **widened to contain it**: the neighbour is copied out of your own mesh, at your own gridlines,
with the gap between the two conductors reproduced as a gap, and it is driven by nothing in the standard
exactly as it is driven by nothing in your structure. The run says what it took in, and the clearance
margin then reads clear because everything inside a port's profile *is* reproduced.

On the 246 µm case above, with the neighbour's ports deleted, that takes the answer from **18.0 dB out in
S₁₁ and non-passive at 3 of 7 frequencies** to **within the two kernels' own agreement floor and passive
at every one**.

Three things are declined by name rather than guessed at, and each falls back to the refusal:

- **A neighbour that bends, ends or changes width** inside the run the standard reproduces. A standard is
  a uniform extrusion; guessing what such a conductor should become in it would be inventing metal you
  did not draw.
- **A neighbour on another conductor level.** Nothing has been measured about one, so nothing is assumed.
- **A neighbour carrying a port.** Two driven conductors support two modes at one reference plane and the
  per-port error box is one scalar — reproducing the metal does not give it a second mode to describe.
  That case has its own treatment: [a calibration group](#group).

<div class="callout warn">
<span class="label">The widened standard has a resonance of its own, and the run names it</span>
<p>The neighbour in the standard is <b>open at both ends</b>, so it is a resonator: where the standard is
a half wavelength long the neighbour's own standing wave dominates it and the two-line calibration stops
measuring a single mode. <b>Your neighbour does not resonate there</b> — it is whatever length you
drew — so this is a property of the instrument, and the frequencies within 25° of it are listed in the
run's notes. Everything outside those points comes back at the accuracy floor. Narrow the sweep past
them, or give the feeds the clearance and have no neighbour reproduced at all.</p>
</div>

A wider profile is also a **wider standard on every frequency of every run**, and standards already
dominate a de-embedded solve. On the fixture this was developed against they go from 4.6× to 9.1× the
DUT's own unknowns. The run reports both numbers.

#### Two ports on coupled conductors are calibrated TOGETHER {#group}

Where the neighbour **carries a port of its own at the same reference plane**, reproducing it is not
enough: two coupled conductors support **two modes** there, with different propagation constants and
different characteristic impedances, and no pair of scalars can describe them. Those ports form a
**calibration group** instead, and the group — not the port — becomes the unit of calibration:

- **one standard carrying every conductor of the group**, built from your own mesh at your own
  gridlines exactly as a one-conductor standard is, with a port on each conductor at each end;
- **one MODAL error box** whose blocks are N×N, solved from that standard's own cascade;
- **one propagation constant and one characteristic impedance per mode**, both reported.

On the same 246 µm pair as above — the case this whole section opened on — that takes the answer from
**22.6 dB out in S₂₁ at 1 GHz and non-passive at almost every point** to **inside the two kernels'
own agreement floor at every frequency**, with S₂₁ within 0.04 dB of exact. It is measured on a
symmetric pair, an **asymmetric** pair and a **three**-conductor group, because a symmetric pair is
the one case where assuming even and odd modes would also have worked.

**The modes are extracted from the standard, never assumed.** Even and odd is the right answer for
two identical lines and the wrong answer for almost anything else — unequal widths, unequal spacings,
three conductors — so the modal basis comes out of the standards' own cascade, and **how far apart
the modes are is reported on every run**. That number is the one everything else rests on.

<div class="callout warn">
<span class="label">Modes that are too close together are refused, not approximated</span>
<p>If two of a group's modes have nearly the same electrical length, there is no arithmetic that can
tell them apart: the answer would be smooth, plausible and wrong, which is the failure this whole
section exists to remove. The run <b>refuses</b> instead, at setup, naming the separation it measured
and the floor it needed — and the remedy is the same one the clearance refusal names: separate the
feeds, or move the port plane to a station where the conductors are not coupled. Measured: three
conductors of <i>equal</i> width at 246 µm are refused; the same three at 254 / 432 / 660 µm are
calibrated.</p>
</div>

A group is declined — and the run falls back to the clearance refusal — when its conductors do not
all cross one plane, when one of them carries no port (a driven conductor and a floating one cannot
share one standard), when one is not uniform over the run the standard reproduces, when the port
needed an [automatic feed lead](#feed) (a lead is a matched length of ONE propagation constant, and a
group's port region has one per mode), or when the group would be larger than three conductors.

**The group's own cost is the surprise**: its standard carries the same metal a widened one does, so
it is the same mesh and the same **9.1× the DUT's unknowns**, and a four-port coupled pair runs about
8 % slower than the two-port passive case. What it adds is one port excitation per conductor on a
mesh that was going to be solved anyway, and a second electrostatic solve with the dielectric
removed, which is what the modal impedances need.

<div class="callout note">
<span class="label">There is an application note about exactly this</span>
<p><a href="../app-notes/an01-ports-and-coupling.html">AN-01 — Coupled lines, EM ports, terminations
and de-embedding</a> is the worked version of this section: which kernel a coupled pair wants in the
first place, where its four ports go, what the calibration group prints when it forms, what to do when
it cannot, and how to compare two port arrangements without fooling yourself. It runs on a committed
fixture, so every number in it is one command away.</p>
</div>

<div class="callout note">
<span class="label">What the group's answer is referenced to</span>
<p>Each mode's characteristic impedance is <code>γ/(jωC)</code> with a modal capacitance, which is the
same construction a single line's is — so it inherits the same quasi-static limitation, and the run
reports how far the full-wave and quasi-static propagation constants disagree <b>separately</b> from
everything else. A run where that number is large has a perfectly good de-embedding and a reference
impedance that is out by about that much; they are two different things and one figure of merit would
hide which.</p>
</div>

Three things are deliberately **not** neighbours:

- **Metal on the port's own net** — a flare, a pad, the structure the port is attached to. That is what
  [the automatic feed extension](#feed) is for, and it removes its lead exactly.
- **A coplanar port's own return conductor**, and everything else inside the port's declared
  cross-section. All of it is reproduced in the standard.
- **Metal outside the run of line the standard reproduces.** A coupled section several millimetres down
  a clean feed is part of your circuit, not part of the port's neighbourhood.

**Every de-embedded run reports its margin**, breached or not, in substrate heights — the variable the
error was measured to follow. There is deliberately **no error bound**: nothing the solve already
computes tracks the size of this error. The de-embedding residuals cannot, structurally — they are
computed from the two standards and the DUT is not an input, so they are bit-for-bit identical between a
run that is 22 dB wrong and one at the accuracy floor. σ_max detects the failure well and estimates it
not at all; it is not even monotone in the error.

What to do about a refusal, in the order worth trying: check whether you need the full-wave kernel at all
(a uniform cross-section is solved exactly and far more cheaply by the
[uniform-line kernel](#can-cannot)); move the **ports** to where the line is already isolated and
de-embed the extra length in the circuit; or give the feeds an isolated run in the artwork. The two
switches in [Solver options](em-setup.html#deembedding) are the ways to get a number out of the geometry
as drawn — the raw solve, or the de-embedded answer with the file marked.

### What a good and a bad de-embedded result look like

| | Good | Bad |
|---|---|---|
| **Passivity** | σ<sub>max</sub>(S) ≤ 1 at every frequency | σ<sub>max</sub> > 1 — the analysis, not the design |
| **Σ\|S\|²** for a low-loss structure | Slightly below 1, decreasing smoothly with frequency | Above 1, or wandering |
| **A section you know is matched** | \|S₁₁\| in the 10<sup>-4</sup>–10<sup>-2</sup> range, rising smoothly with f | \|S₁₁\| near 1, or jumping between adjacent frequency points |
| **∠S₂₁** | Smooth, monotone, ≈ −βℓ | Discontinuous, or with a hard π step (a reversed port side) |
| **Refining the mesh** | Moves the answer a little, and in one direction | Moves it a lot, or in different directions each time |

<div class="callout warn">
<span class="label">A non-passive result is reported, not shipped quietly</span>
<p>A de-embedded sweep that publishes σ<sub>max</sub>(S) > 1 says so — at the frequency, and by how
much. <strong>The excess is the analysis, never the design</strong>, and you need to know that before you
read the plot. A famous example: a 2000 mil 50 → 12 Ω Klopfenstein taper once came back as
|S₁₁| = 1.0000, |S₂₁| = 0.0008, Σ|S|² = 1.06 — a non-passive open circuit — because the calibration
standard did not resemble the taper's own flanks. That is what the automatic feed extension exists to
prevent, and what the passivity check exists to catch if anything like it ever happens again.</p>
</div>

The warning, and the caveat line the `.sNp` carries, name the ports the excess is on: the incident wave that comes back
largest at the worst point, read as each port's share of its power (*"The excess is carried by port 2 (… of the wave that
gains most)"*). Where the run cannot say why, and the substrate under the top metal is more than a tenth of a wavelength
thick at the worst point, it gives that thickness in wavelengths instead of saying the cause was not identified.

### On a conducting substrate {#deembedding-conducting}

A dielectric that [states a conductivity](stackup.html#conducting-substrate) has a different permittivity at every frequency, so the
electrostatic solve behind C<sub>pul</sub> runs once per frequency rather than once per sweep, and Z<sub>c</sub> = γ/(jωC) keeps C's imaginary part.
That imaginary part is as large as the real part at 10 Ω·cm, and leaving it out gives Z<sub>c</sub> the wrong sign of phase. The air-filled
half is still solved once.

Below the crossover, γ = √((R + jωL)(jωC)) takes L from the same geometry with the dielectric removed, which has no current in the silicon. Above about
10 Ω·cm that holds, because the magnetic field passes through the silicon to the backside metal. Below that, **a one-dimensional solve across the port's own
cells adds what the silicon does**, Z(σ) − Z(0), which raises R and lowers L. It agrees with a 2D finite-element solve of the cross-section within 0.6 % in R and
1.5 % in ΔL from 20 to 300 µm wide. Without it, a 1 mm line over 0.01 Ω·cm silicon read α 22 times low and β 44 % high at 20 GHz.

The same solve, with a static one for C, gives β at any frequency with no mesh. Below 10 Ω·cm it sizes the line separations and picks the 2π branch at every
point, so no point depends on the one before it: a sweep and each point run alone give the same answer on the same mesh. Sized from ε<sub>r</sub> alone, the
slow wave took a separation past half a wavelength, and the extraction read a negative α.

| Silicon | Worst \|ΔS\|, 1 to 40 GHz, grounded edge port | Series-gap edge port |
|---|---|---|
| 0.01 Ω·cm | 0.013, at 20 GHz | 0.014, at 20 GHz |
| 0.1 Ω·cm | 0.027, at 10 and 20 GHz, named in a warning | 0.035, at 20 GHz, named in a warning |
| 1 Ω·cm | 0.020, at 10 GHz, named in a warning | 0.024, at 20 GHz, named in a warning |

Those are on a 1 mm line over 2 µm of oxide on 100 µm of silicon, against a 3D reference. The warning covers the top two thirds of the range below the
crossover on a layer whose skin depth at the crossover is over half its thickness. There, γ has no dispersion, phase reads about 2 % low and loss about 3 % low,
and a longer line reads worse in proportion. The measured γ does not close it on the same mesh: at 0.1 Ω·cm and 20 GHz it reads 0.052. On a series-gap port at
1 Ω·cm, 1 GHz reads 0.034 with an estimated de-embedding error of 0.12, and the run reports that point as not passive.

**The term is for one strip over the floor.** A coplanar pair and a standard widened for a neighbour carry a second current, so they decline it, and the run warns
and names the range from where the skin depth is under twice the layer's thickness up to the crossover. So does a layer at 10 Ω·cm or above that is thick enough
to reach that skin depth. A coupled-port calibration group takes one capacitance, at the top of the sweep, so it warns across the whole sweep on a conducting substrate.

## Adaptive frequency sampling {#adaptive}

### The problem it solves

Fill is O(N²) and solve is O(N³) **per frequency**, because the Green's function is frequency-dependent.
So a sweep costs the number of points times the cost of a point. Sample finely enough to see every
feature and you have paid for that resolution across the whole band; sample coarsely and the sweep is
cheap but thin. Adaptive sampling breaks that link: it lets you **ask for a fine grid and pay closer to
what a coarse one costs**, because it solves only where the response is actually doing something.

### How it works

1. Solve a sparse subset of the requested frequencies.
2. Fit a **complex cubic spline** to what has been solved.
3. Solve a **midpoint** and compare it with what the model predicted.
4. Where they disagree, add samples there and refit. Where they agree, stop.

The tolerance is agreement to 10<sup>-3</sup> in |S|. Four properties are worth knowing:

- **Both ends of your sweep are always solved, and so is a DC point.** The first and last frequencies
  you asked for are the refinement's own starting samples, so neither end is ever modelled. A 0 Hz
  point is not part of the sampling at all: it is taken out of the sweep and answered as a conduction
  network — resistance only, no reactance — so the bias path an HB or s-parameter run reads off it is
  solved, not interpolated. Points low enough that the full-wave fit has no valid range carry that
  same answer, and the run says which ones did.
- **The published sweep is always exactly the grid you asked for.** Adaptive sampling changes which
  points are *solved*, never which are *reported*.
- **Every solved point carries the solver's own result, unchanged.** Nothing that was actually solved is
  replaced by the model.
- **It never adds a frequency you did not ask for.** So it cannot rescue a feature that falls *between*
  two of your requested points — a resonance narrower than your frequency step is lost with the setting
  on or off. Resolving a feature is the grid's job; adaptive sampling only makes a fine grid affordable.
  The one exception is the [resonance search](#resonance-search), which is off by default and which
  flags every point it adds.

### Choosing the sampler {#adaptive-sampler}

Adaptive sampling has two ways of choosing which points to solve. **Sampler**, under the check box, picks one
(`"AdaptiveSampler"` in the `.cem`, omitted at its default):

- **Bisection** *(the default)* — the steps above. Every interval it stops refining has cost one solve at its
  midpoint to confirm it, so even a perfectly smooth response costs nine solves or more, and a resonance needs
  several solved points of its own because the spline is local.
- **Rational** — fits **one rational function** to every solved point at once, shared by all the S-parameters
  (the AAA algorithm [1] in its set-valued form [2]), and keeps a cubic spline through the same points beside it.
  The next solve goes wherever the two disagree most over the points not yet solved [3]. It stops when the latest
  two solves each agreed, within the tolerance, with what the rational model predicted *before* they were solved,
  and the two models agree everywhere still unsolved. The points it did not solve are published from the rational
  model.

Everything listed above still holds for Rational: the stop is an error measured on freshly solved points, never
how well a model fits the points it was built from; both ends of the sweep are solved; the published grid is the
one you asked for; and a solved point carries the solver's own result. The resonance search works with either.

**When to pick it.** A fine grid over a filter, coupler, divider or line: the response is a few poles across the
band, which one rational function captures from far fewer points than a local spline needs. Bisection remains the
default, so every existing setup runs exactly as before.

**What it saves, measured.** Thirteen example layouts were each solved at every point of a 51- to 401-point grid,
and both samplers were then replayed on that data as if it were the solver (`tools/SweepReplay`):

| Tolerance | Solves over the 13, Bisection → Rational | Worst \|ΔS\| against every point solved | Stop claims that were wrong |
|---|---|---|---|
| 10<sup>-2</sup> | 491 → 223 (−55 %) | 1.8e-2 → 3.5e-3 | none |
| 10<sup>-3</sup> | 764 → 342 (−55 %) | 9.2e-4 → 3.9e-4 | none |
| 10<sup>-4</sup> | 1082 → 560 (−48 %) | 6.0e-5 → 2.3e-5 | none |

No layout needed more solves with Rational than with Bisection. Using a fixed-degree barycentric rational [4] as
bisection's model instead of the spline needed 31 % *more* solves at 10<sup>-3</sup>, and one of its stops was
wrong; a fit whose degree adapts to the data, checked against a second model, is what makes the difference.

> [1] Y. Nakatsukasa, O. Sète, L. N. Trefethen, "The AAA algorithm for rational approximation," *SIAM J. Sci.
> Comput.* 40(3), A1494–A1522, 2018. DOI [10.1137/16M1106122](https://doi.org/10.1137/16M1106122).
>
> [2] P. Lietaert, K. Meerbergen, J. Pérez, B. Vandereycken, "Automatic rational approximation and linearization
> of nonlinear eigenvalue problems," *IMA J. Numer. Anal.* 42(2), 1087–1115, 2022.
> DOI [10.1093/imanum/draa098](https://doi.org/10.1093/imanum/draa098).
>
> [3] R. Lehmensiek, P. Meyer, "Creating accurate multivariate rational interpolation models of microwave circuits
> by using efficient adaptive sampling to minimize the number of computational electromagnetic analyses,"
> *IEEE Trans. Microw. Theory Techn.* 49(8), 1419–1430, 2001. DOI [10.1109/22.939922](https://doi.org/10.1109/22.939922).
>
> [4] M. S. Floater, K. Hormann, "Barycentric rational interpolation with no poles and high rates of
> approximation," *Numer. Math.* 107(2), 315–331, 2007. DOI [10.1007/s00211-007-0093-y](https://doi.org/10.1007/s00211-007-0093-y).

### What the tolerance trades

Tighter tolerance means more solved points, so more time, and a curve that tracks the true response more
closely between the ones you asked for. Looser means fewer solves and a curve that may smooth a feature
the solver would have found.

Two things to know before turning either knob. The tolerance is a **local stopping test, not an error
bar**: it is checked at the midpoints the refinement probes, and the worst realised difference against a
fully-solved sweep can be up to about ten times it. And **reducing the number of requested points is
usually the wrong move** — with adaptive sampling on, how many points get solved is set by the structure
rather than by your grid, so a coarser grid mostly costs you resolution without saving much time. On a
20 mm microstrip over 1–20 GHz, asking for 401 points and letting it sample adaptively is *faster* than
asking for 101 and solving them all.

### How to tell it converged, and what to do if it did not

The run reports how many points it solved out of how many you requested. Two checks:

- **Solve fraction.** A response that is smooth *on the grid you asked for* converges after solving a
  fraction of it. A run that solved nearly every point is telling you the response is not smooth on that
  grid — which is information, not a failure, and on a wide band over an electrically long structure it
  is the normal answer, because the transmission phase alone rotates a long way between neighbouring
  points.
- **Re-run with the sampling off.** If the curve does not move, it converged. This is the direct test and
  it costs one full sweep; it is worth doing once per new class of structure, not once per run.

If it will not settle, the usual cause is a genuine sharp resonance. Narrow the band around it and sweep
that region on its own rather than fighting the whole span — or turn on the
[resonance search](#resonance-search), which is built for exactly this case.

Adaptive sampling applies to the full-wave kernel only. The quasi-static kernel evaluates in closed form
after one solve, so there is nothing to sample adaptively, and the control says so rather than sitting
there greyed out with no explanation.

## The resonance search {#resonance-search}

### The problem it solves

Adaptive sampling bisects *the grid you gave it*. That is what makes every published point yours, and
on a high-Q structure it is also what puts the answer out of reach: if the resonance is narrower than
your frequency step, there is no point refinement is allowed to look at that is near it. The symptom is
a sweep that solves nearly every point you asked for and still reports that it did not converge — all
of the cost, none of the saving, and the feature still invisible.

You cannot fix that by refining harder. Either the grid gets finer, or something is allowed to look
between its points.

### What it does

**The resonance search is the one setting in circuitRF that lets a sweep publish a frequency you did
not ask for.** It is off by default. With it on:

1. It looks for **Im(Z<sub>in</sub>) crossing zero** — which costs no solve, because it reads the same
   model adaptive sampling already built.
2. It **brackets each crossing by bisection**, solving as it goes, until f₀ is pinned to 1 part in
   10<sup>4</sup>.
3. It reports **f₀, Q, the resistance at resonance, the half-power bandwidth and the measured −10 dB
   bandwidth** as a diagnostic — so "where is it" comes back as a number rather than a curve you have
   to read off.
4. It then spends what is left of its budget **resolving the shape** of the curve around each
   resonance, on the same |ΔS| criterion adaptive sampling uses.

Three properties are worth knowing:

- **Every added point is flagged.** Your own grid is published exactly as it was — same frequencies,
  same values — with the found points spliced in between, each marked as found rather than requested.
- **It finds all of them.** A patch has higher-order modes; the search reports every resonance in the
  span, not the first or the strongest.
- **The number of added solves is capped, and the cap is reported when it binds.** A full-wave point
  costs tens of seconds, so this is a budget you are spending deliberately.

Q here is the **resonator's own Q** at that port — radiation and loss, everything inside
Z<sub>in</sub> — not the loaded Q of a matched system. It is the number that sets the bandwidth you can
achieve before any matching network is designed.

### What it cannot do

**It needs a sign to bracket.** The search finds a resonance your *solved* points straddle in sign; a
resonance whose entire reactance swing falls between two neighbouring solved points leaves nothing for
it to notice. When it finds nothing it says so in those words, rather than implying there is nothing
there.

So the search does not remove the need for a sensible grid — it removes the need for that grid to
**resolve** the resonance. Asking for a few hundred points across the band you care about, with both
adaptive sampling and the search on, is the combination this is built for: the grid notices the
feature, the search pins it, and adaptive sampling keeps you from paying for the rest of the band.

It needs adaptive sampling on, because it seeds itself from the model refinement builds. With adaptive
sampling off, the control is disabled and says why.

## Boundary cells: meshing the outline as drawn {#boundary-cells}

The mesh is a rectangular grid, and a grid fits horizontal and vertical edges exactly. **Boundary
cells** in the EM Setup panel's Surface mesh group decides what happens where an edge is oblique or
curved. Three choices:

- **Band** *(the default)* — the metal near an oblique or curved edge leaves the grid and is meshed as
  drawn. Small vias carry their current on their outline.
- **Staircase** — a cell is either in the metal or not, so a diagonal becomes a staircase. Vias are
  meshed solid.
- **Conformal** — the grid's boundary cells are cut along the edge, one straight cut per cell. Vias
  are meshed solid.

On artwork whose edges are all horizontal and vertical, and which has no via, the three give the same
mesh and the same answer. In a `.cem` the key is `PlanarMesh.BoundaryCells`; it is left out at the
default and written as `"Staircase"` or `"Conformal"` otherwise.

### The band {#band}

The interior of the metal stays on the grid. Along each straight oblique edge the band lays **rows of
rectangles turned to that edge**, graded exactly as a horizontal edge of the same metal would be: the
same narrow outer row, the same number of rows, the same growth. Around a circular arc it lays **curved
rows** that follow the arc, each cell a narrow trapezoid whose sides point at the arc's centre.
**Triangles** fill the joints where edges meet and the gap between the rows and the grid. In the mesh
view a curved line shows as rings of thin cells along each of its edges, a chamfered pad as rows along
the chamfer with a fan of triangles at each end, and the rest of the metal as the usual rectangles.

What it does to accuracy, measured on a microstrip line turned to an angle and compared with the same
line at 0°, which the grid meshes exactly:

| Turned 45° | Band | Staircase |
|---|---|---|
| Propagation constant β | within **0.1 %** of the 0° line | 3.9 % off |
| Conductor loss per metre | within **0.84 %** | 6.3 % off |
| DC resistance end to end | within **0.25 %** | 23 % off |

β holds within 0.1 % at every angle from 15° to 45°. The staircase's error comes from the line being
narrower and wider than drawn at every step, which refinement does not remove: it changes which shape is
simulated. A narrow curved line is not cut through by its own mesh on the band, because its rows follow
it; on a coarse staircase it can be.

What it does to the unknown count depends on the artwork. On arcs it usually costs less than the
staircase, because one curved row replaces many small staircase cells: a Wilkinson divider meshes at
2,814 unknowns against 5,290, an unequal-split divider at 9,829 against 13,552. A long smooth taper
costs more, because the band puts graded rows along its flanks where the staircase puts none: 1,657
against 760 for the shipped Klopfenstein taper. A coarse mesh of mitred bends (two cells across a line)
roughly doubles, because a mitre's triangles are no longer than they are wide.

### Vias on their outline {#via-walls}

At microwave frequencies a via's current flows on its barrel, not through its middle. Under **Band**, a
via footprint with 3 to 16 corners that is no wider than four times the via's length carries its current on its
**outline**: one vertical current per edge of the footprint, and no gridline of its own across the metal around it. The
footprint may be convex, or not convex as long as none of its edges is very short against the mesh around it (a slot, an
L). A **round via** drawn with more corners — a backside via flattened to 32 or 64 sides — is meshed as the 12-sided ring
of the same area. A larger or irregular footprint — a capacitor's via window, a region two metal levels are joined across,
a post running along a line — stays solid, as it is on the other two models.

Against a 3D solve of a 60 µm via through 100 µm of GaAs at 10 GHz, the outline model puts the via's
resistance at about twice the solid model's and within 20 % of the 3D answer, which the solid model
reads less than half of; the loop inductance is within 1.5 % of the 3D answer on both models. It also
takes out the gridlines a solid footprint forces across the metal around it: a chip with about a
hundred vias meshed 7.5 % smaller.

### What the band does not do {#band-limits}

- **A port must sit on a square end.** A port's feed is meshed on the grid. A port drawn on an oblique
  edge is refused with the edge named; draw a short feed square to the port's side at that end, or set
  Boundary cells to Staircase.
- **Vias on their outline need the band.** On Staircase and Conformal every via is solid.
- **A line drawn on two metal levels joined along its length is banded on both levels.** See
  [Lines on two levels](#stacked-lines). `"TwoLevelBand": false` in the `.cem` staircases it instead; the band still
  meshes the single-level metal, the films and the round vias around it.

Where a port's calibration reads the metal beside its feed (a passive neighbour, or a coupled port) and
the band lies in that window, the run solves on the staircase instead and says so in its notes.

`circuitrf check` and `circuitrf em --dry-run` report the band elements and the vias on their outline,
and how many of the unknowns they are; `circuitrf explain` says which model a setup uses and where that
came from.

### Conformal cut cells {#conformal}

Conformal keeps the grid and cuts each boundary cell along the edge: one straight cut through an
otherwise rectangular cell.

{{ui: mom-conformal-vs-staircase}}

Measured on a 96-sided disc refined from 316 to 3,964 unknowns, the meshed
outline matches the drawing exactly at every refinement, where the staircase's area is between 0.2 %
and 0.8 % wrong and changes at every step; the spread of the answer over the last three refinements is
0.279 % against the staircase's 0.669 %. It costs no more unknowns than the staircase.

It keeps the grid's pitch along an oblique edge, so it gives no graded rows there and cannot stop a
narrow curved line from being cut through. Where a shallow oblique rim crosses a cell, a whole basis
function can be dropped. Two further limits: **a Klopfenstein taper comes out slightly worse** at coarse
PCB settings (0.593 % area error becomes 0.766 %), and **the radiation pattern refuses a cut cell**
(choose Band or Staircase for an antenna).

#### Convex decomposition — the reflex-vertex fallback

The cut works by clipping a rectangular cell against the metal outline, and the result has to be a
region the fill's integrals can evaluate exactly. Where the clipped region fails that test — most often
because the outline **bends back on itself** inside a single cell — the cell falls back to the staircase
rule rather than producing an answer it cannot stand behind.

The consequence you can observe: on artwork with many reflex vertices, the number of fallback cells
**saturates**. Measured on a Klopfenstein taper at cells/λ of 20 / 40 / 80 / 160 / 320, the fallback
count runs 52 / 78 / **126 / 126 / 126** — and the outline has exactly 126 reflex vertices. Once each
reflex vertex owns a cell, refining the mesh cannot reduce the count any further.

**That is why "exact" holds for a bend, a linear taper and a disc but not for a Klopfenstein taper**, and
why refining does not fix it. It is a property of the artwork, not of the settings.

## Mesh as merged shapes {#merged-shapes}

### What it is

The surface mesh is a tensor-product grid, so every gridline crosses the whole part. The graded fan
one edge raises — a notch corner, a junction, a bend — runs the length of its gridline, and far from
that edge the cells it produces are much finer than the field needs. On real artwork over half the
unknowns can sit in such cells.

**Mesh as Merged Shapes**, in the EM Setup panel's Surface mesh group, keeps that grid and solves it
in a coarser basis where it is spread: along each row and column, rooftops lying in cells more than
four times finer than the local field asks for are grouped into runs along their own direction, and
one merged shape replaces every rooftop between two neighbouring runs. Three things never merge:
anything near the feature that raised a line, anything within the ports' calibrated end runs, and
anything within one conductor width of a corner of the artwork — a junction, a step, a bend or a jog —
and where the mesh knows the current's direction (the transmission-line mesh) only rooftops
transverse to it merge. The merged basis is a subspace of the elemental one, so current stays
continuous at every join by construction. The mesh overlay draws what is solved: an internal edge is
drawn only where it is still the face of its own unknown, so the picture matches the unknown count
beside it.

**It is ticked by default.** It applies to a single conductor level solved densely on the shared grid; with the accelerated
solve on, or on a layout with more than one metal level or a via, the checkbox is greyed, the
elemental mesh is solved and the mesh notes say so. It is greyed too while the
[local grid](#mesh-scale) is on, which is the default: the local grid already coarsens the cells it
would join. Turn the local grid off to use merged shapes.

### What it buys, and what it costs — measured

| | Elemental unknowns | Merged | Saving | Worst \|ΔS\| against the elemental mesh |
|---|---|---|---|---|
| Patch Antenna example, 20 cells/λ | 1,981 | 1,850 | 7 % | 3 × 10⁻⁵ |
| An internal test geometry, transmission-line mesh | 11,131 | 10,539 | 5 % | < 0.001 in every entry |
| An edge-coupled bandpass filter | 2,267 | 2,051 | 10 % | < 0.001 |
| A branch-line coupler | 2,034 | 1,899 | 7 % | < 0.001 |
| A stepped-impedance lowpass | 4,475 | 4,272 | 5 % | 0.002 |

The corner and direction exclusions are what make the last column read like that. Without them the
test geometry merged 23 % of its unknowns and paid for it: its two output reflections, near-total at
|S| ≈ 0.9, turned by 4 to 7° while every transmission moved by under 0.02 — the merged rows inside its
staircased bends and a shallow jog carried the current itself rather than its transverse part. With
them, the saving is modest — a few per cent of the unknowns on every geometry measured — and the wall
clock moves less than that, because the calibration standards and the frequency-independent geometry
cache are shared and are most of a run below a few thousand unknowns.

<div class="callout warn">
<span class="label">What to expect</span>
<p>A smaller matrix, the same answer to the mesh's own accuracy, and a mesh overlay that shows the
merged basis rather than the grid. If you want the elemental solve for a comparison, turn the setting
off; the <code>.snp</code> provenance hash carries it, so a result solved one way reads as stale under
the other.</p>
</div>

## Stacked regions and the local grid {#mesh-scale}

On a single line or a small part the shared grid costs little. On a chip it is most of the count:
every pad, via and trace edge runs a gridline across the whole layout, so a 1.4 mm MMIC carries about
800 lines in each direction, and a large region where a via joins two metal levels is meshed twice
over with a vertical unknown in every cell. Two settings in the **Surface mesh** group answer those
two costs.

### Stacked regions

**Stacked regions** (on by default) meshes a region where a via joins two metal levels across its
whole area — a via-joined plate, a MIM capacitor's window — as **one sheet on the lower level**,
carrying both levels' metal in parallel. A rim one cell wide inside the region's edge keeps every
level and every vertical unknown, so current reaches the region from either level as it does in the
metal. A region qualifies only when it is at least 30 µm and 18 cells across in both directions;
small vias and posts are meshed as drawn, and so is a region with a port beside it. Where another
via lands inside a region, the cells it covers keep every level.

| | Shared grid | Stacked regions | What moves |
|---|---|---|---|
| A 1.4 mm test chip with a 625 µm via-joined region | 941,867 unknowns | 524,066 | — |
| The same chip with MIM capacitors | 1,587,760 | 655,539 | — |
| A 250 µm test block with a 120 µm region | 11,655 | 9,382 | \|ΔS\| 3.7 × 10⁻⁴ at 10 GHz |

The DC resistance of a path that crosses a region reads about 3 % high: the rim is where current
moves between the two levels, and one cell is a short distance for it to do so. Untick it to mesh
every level everywhere; the `.snp` provenance carries the setting, so a result solved one way reads
as stale under the other.

### The local grid

**Local grid** (on by default) keeps each gridline only near the feature that asked for it. Away
from those features a cell is a block of the shared grid's own cells, so the drawn metal is tiled
exactly as before and an oblique edge keeps the same staircase. Where a fine cell meets a coarse
block the rooftop spans the shared face segment; the mesh summary line reports how many such
refinement steps the mesh has. A port's feed stays at the shared grid's pitch along the port and
carries only the feed's own lines across it, so its calibration standards are smaller too.

| | Shared grid | Local grid |
|---|---|---|
| A 1.4 mm test chip | 941,867 unknowns | 134,442 |
| A 0.6 mm test chip | 236,166 | 44,355 |
| The PDK spiral inductor example | 1,388 | 530 |
| The patch antenna example | 1,850 | 1,473 |
| A straight microstrip line | unchanged | unchanged |

On two 250 µm test blocks, solved de-embedded at 1, 5 and 10 GHz, the local grid moved S by
2.4 × 10⁻⁵ to 3.5 × 10⁻⁴ on one and 8.4 × 10⁻⁵ to 8.8 × 10⁻⁴ on the other. One step of mesh
refinement on the shared grid moves the first block by 7.6 × 10⁻⁵ to 7.5 × 10⁻⁴, so the local grid
costs about what the mesh's own resolution already does. The DC point, the current-density map and
the far field read the local grid too.

**On a small part the local grid does not follow the sweep.** It starts from blocks a guided wavelength over Cells per
wavelength wide at the mesh frequency, so on artwork one or two blocks across, where the first block edge fell used to be the
whole of the partition: a 140 µm spiral was cut in two at a 40 GHz mesh frequency and left whole at 22 GHz, and a point read
differently in a 1–40 GHz sweep than in a 16–22 GHz one. An axis whose artwork spans at most two blocks now starts from one
block across the artwork, so those two sweeps mesh it identically. Larger artwork is meshed as before. A result solved
before this on artwork that small reads as stale once. The run's mesh note says which applies: it names the frequency the
blocks were taken at (**Mesh frequency** when stated, above the sweep's top or below it, otherwise the top of the sweep),
and on artwork that small on both axes that the grid starts from one block across it, so Cells per wavelength and Mesh
frequency then set only how wide a block may grow.

A port calibration that takes in [a neighbouring conductor](#passive-neighbour) or
[a coupled port](#group) reads the metal beside the feed gridline by gridline, which the local grid
does not have; such a run is meshed on the shared grid instead, and its notes say so. On a small part
the local grid can be no faster per frequency, though it has fewer unknowns. Untick it to mesh on the
shared grid everywhere; with it off, when a mesh is past this machine's memory, the mesh notes name
**Local grid** and say how many unknowns it would mesh the same artwork at.

### Lines on two levels {#stacked-lines}

On many MMIC processes a line is drawn on both metal levels with a via (a post) along its whole length. It is meshed
as drawn, on two levels:

- **Both levels are meshed, and the post is a solid via.** Its vertical current is kept where current crosses between
  the levels: at the post's ends and bends, at a joint to metal on one level only, at a port and beside a
  [stacked region](#mesh-scale), and once every fifteenth of a guided wavelength along a run between them. On a 1 mm line
  at 30 GHz that drops 20 of its 65 vertical unknowns, and on a long meandered line 597 of 685, and S moves by a VSWR of
  at most 1.003. The vertical unknowns are the costly part of a stacked line's fill, so a frequency point takes less
  time. The mesh summary gives how many were kept. Set `"PostVerticalsPerWavelength": 0` in the `.cem` for a
  vertical current in every cell of the footprint.
- **The post's own metal conducts sideways.** Its footprint cells on the lower level carry the post's conductance as
  well as their own, so the line's DC resistance is all three metals in parallel. Without that a full-width post on
  3 µm gold would read a stacked line's resistance about 40 % high; at RF it moves the answer by a VSWR of about 1.001.
- **A port on a stacked feed is referenced to the ground plane at every frequency**, and the run's notes say so.
- **A stacked line is meshed by the band on both levels, and is not a stacked region** (it is too narrow for one): the
  post's outline is followed by the elements and a vertical current stands on each pair of elements inside the post (see
  below). `"TwoLevelBand": false` in the `.cem`'s planar mesh settings staircases its curves and angled edges instead. Meshing the two levels as one sheet was measured and rejected: on a 20 µm line over
  100 µm of GaAs it put the line's impedance 4.5 % and its propagation constant 2.5 % high, because a line that narrow is
  mostly fringing field, part of which stays between the two levels. On a curved 20 µm stacked line the staircase's own
  error measured a reflection VSWR of 1.02 to 1.04.
- **A stacked line up to about 5 mm long uses the fitted via kernel at 30 GHz.** The posts' vertical currents are short
  and high above the ground plane, so the range their kernel is validated over is wider than for a via down to the ground
  plane. Past that range, and for a backside via far from the posts or from another backside via, those pairs of vias
  take the kernel from direct numerical integration instead (see [Vias far apart](#vias-far-apart)).

To see what the band changes on your own stacked artwork, solve it once more with **Boundary cells** set to
**Staircase** and compare.

**The two-level band** (`"TwoLevelBand": true`, on by default) meshes an oblique or curved stacked line as drawn on
both levels. On a 20 µm stacked line over 100 µm of GaAs, against the same line along x, at the default four cells
across:

| | Two-level band, 15° | Two-level band, 45° | Staircase |
|---|---|---|---|
| Propagation constant, 10 / 20 / 30 GHz | −1.05 / −0.60 / +0.05 % | −0.98 / −0.56 / +0.08 % | 0.9–1.2 % high |
| Loss | within 0.005 dB/mm | within 0.005 dB/mm | 0.003–0.010 dB/mm low |
| Characteristic impedance, VSWR | within 1.011 | within 1.018 | within 1.014 |
| DC resistance | +0.03 % | +0.06 % | about 30 % high |

The band follows the line's direction, so its propagation constant stays near the straight line's at every angle. Its
characteristic impedance does not improve on the staircase's: at 45° it reads a VSWR of 1.018 against the straight line
where the staircase reads 1.0005. On a stacked Wilkinson divider the band takes about 3 % fewer unknowns than the
staircase, and the 1 mm stacked lines above 6–19 % fewer; a single short stacked arc between two ports takes about
18 % more. Where the top metal is wider than the bottom, the two levels' elements differ and few
pairs are joined by a vertical current; the run's notes give how many.

### Vias far apart {#vias-far-apart}

The kernel that couples one via's vertical current to another's is a fitted Green's function, validated up to a tenth of
a wavelength between the vias (half a wavelength for short posts high above the ground plane). **Pairs of vias farther
apart than that take the kernel from direct numerical integration**, and every other pair keeps the fit. The run's notes
name the pairs and what their tables cost. The tables are built once per frequency, whatever the number of vias:

- On 100 µm GaAs, two backside vias 1.9 mm apart cost about 18 s a frequency point, and the post pairs of a stacked line
  past its range about 45 s.
- On a 2 mm line with a backside via at each end, the answer with the fitted kernel and with direct integration agreed to
  10⁻⁷ in S at 10, 20 and 30 GHz. The fit's coupling between vias that far apart is wrong by up to a quarter. It is a few
  millionths of a via's own term, which is why S does not see it.
- `circuitrf em --dry-run` includes the tables' time in its estimate.

The **direct vertical (via) kernel** setting takes every pair of vias from direct integration, near or far.

### Small IC cells and via arrays

**With Auto on, a small cell of thick, narrow metal is meshed 2 cells across with one graded edge
cell.** The rule applies when the artwork is under a tenth of a guided wavelength across at the mesh
frequency and its narrowest metal is narrower than the thickest level is thick, which is a transistor
cell's pin stubs on a silicon process rather than anything on a board. On a 40 × 100 µm test cell with
1.5 µm stubs on 3 µm metal it meshes 3,152 unknowns instead of 5,559, and moves S by 5 × 10⁻⁴ to
1.2 × 10⁻³ at 10, 20 and 40 GHz, against 2 × 10⁻⁴ to 8 × 10⁻⁴ for one step of mesh refinement. The mesh
notes say when the rule applied. A **Cells across a conductor** or **Edge mesh** value stated in the
setup is used as stated instead.

A **Detail floor** you state is applied as stated. Left at its default, the floor is held at 2 % of
the artwork on a part much smaller than a wavelength; a stated one is held only below half the part's
smallest dimension.

**An array of identical via cuts is meshed as one region**: the rectangle around the cuts, with the
via's conductivity scaled by the fraction the cuts fill, so its DC resistance is the cuts' own. It
applies to rectangles of one size, at least four of them, each within twice its own size of another,
filling at least 20 % of the rectangle around them. On a 20 µm MIM capacitor with a 6 × 6 cut array it
halved the unknowns (3,382 to 1,819) and moved S by up to 2.2 × 10⁻³. The mesh notes list each array
merged; set `"MergeViaArrays": false` in the `.cem` to mesh every cut.

### What a medium MMIC costs

A 1.4 mm GaAs MMIC with two metal levels, backside vias and a large via-joined region meshes at about
**940,000 unknowns on the shared grid, and about 101,000 with both settings on — still about 100 GB for
each frequency point**, against about 40,000 unknowns on a 16 GB machine. What fits on 16 GB is a
sub-block of a few hundred micrometres: on the test chips a 0.3 mm block meshes at about 6,000 unknowns
and needs about 13 GB a frequency point with its calibration standards, and a 0.5 mm block already
needs about 35 GB. Pressing **Mesh** or **Simulate** on the whole chip says so within seconds:
the budget gives the unknowns on each metal level and the vertical ones, the memory a frequency point
needs, and the remedies that act on the count. When the structure alone is past the memory limit the
calibration standards are not priced, because nothing they add could change that, and the notes say
so.

## Mesh convergence, and how to check it {#mesh-convergence}

A mesh is a discretisation, so **an EM answer is only as good as its mesh, and the only honest test is
refinement**. The procedure:

1. Run at the default mesh. Note the unknown count and the answer at a frequency you care about.
2. Raise **Cells per wavelength** by roughly 1.4× and re-run.
3. Repeat until the answer stops moving by more than you care about.

What to look for:

- **A monotone, decreasing step.** Each refinement should move the answer less than the last, in the
  same direction. That is convergence.
- **A wandering value is not converging**, and on curved or oblique artwork meshed as a staircase it
  usually means the staircase is changing the shape at each refinement — see [Boundary cells](#boundary-cells).
- **Narrow, thick metal needs [Thick metal](em-setup.html#thick-metal), not a finer mesh.** A sheet has no side walls, so its loss
  stays low however fine the edge cells are.
- **Edge mesh matters more than cell size.** If loss or Z₀ is off, refine the edge cells before refining
  the whole grid; the edge singularity is where the error lives.

The **Mesh** button computes the mesh **without solving**, so the unknown count, the smallest and largest
cell and the truncation extent are all visible before you commit to a run. Use it.

## What makes a run infeasible {#budget}

The full-wave matrix is dense, complex and symmetric, and only its lower half is stored: N unknowns
is about N² × 8 bytes. **The matrix is most of what a frequency point costs; the
frequency-independent geometry cache and the working space the fill uses while it builds the matrix
are the rest** — so the figure the refusal quotes, and the one below, is all three together. For a
mesh you have already meshed the geometry cache is counted from that mesh, because how much of it a
structure needs depends on how much of its geometry repeats. The factorisation itself is free of charge: it is written into the matrix
rather than beside it.

| N | Matrix | **Held while one frequency solves** | Character |
|---|---|---|---|
| 500 | 2 MB | **4 MB** | A short line or a bend lives here |
| 2,000 | 33 MB | **56 MB** | Interactive: under a second per frequency |
| 5,000 | 0.2 GB | **0.31 GB** | Seconds per frequency |
| 10,000 | 0.8 GB | **1.0 GB** | About 20 s per frequency on ten cores |
| 20,000 | 3.2 GB | **3.9 GB** | Minutes per frequency |

A de-embedded run holds more again: its calibration standards are solved at the same time as the
structure, at every frequency, and each holds a matrix and a geometry cache of its own. Every memory
figure below counts them.

**The unknown ceiling is sized on this machine's memory**: the largest mesh whose frequency point —
the structure plus, de-embedded, its standards — fits this machine's physical memory, or the
**Memory limit** in Settings ▸ Solvers when one is set. On a 16 GB machine that is about 40,000
unknowns for a structure that de-embeds little. The predicted N and the ceiling are shown before you
solve, with an estimate of the factorisation time per frequency once N is past 10,000.

**Past that memory a run is not refused; you are asked.** The mesh report carries a warning, and
Simulate asks before anything is filled: **Simulate Anyway** starts it, **Don't Simulate** does not.
`circuitrf em` (and the MCP `run` tool) starts such a run only with `--force` (`force`), and its
`--memory-limit` (`memoryLimitGB`) stands in for the Settings ▸ Solvers limit. Short of that, past 75 %
of the memory the run carries a warning. A run past its machine's physical memory is likely to swap
heavily or be stopped by the operating system.

**A run past memory because it calibrates its drawn ports is solved with them uncalibrated.** Calibrating an edge port grows a
feed lead onto it and solves calibration lines beside the structure, each several substrate heights long. Over a thick substrate
whose ground is on the back — a silicon die, 750 µm of it under a few micrometres of interconnect — those dwarf the layout: one
cascode measured 87,692 unknowns with its two drawn ports calibrated against 1,940 without. When a run would be past memory and
it calibrates drawn edge ports, it is solved once more with every drawn edge port an [Uncalibrated Port](#uncalibrated-port),
and a warning names the ports and the figure that moved them. That run is judged as any other, so a structure too large on its
own is still asked about, by its own figure. Mark a port Uncalibrated yourself to keep the choice, or solve on a machine with the
memory to calibrate it. **Check**, `check` and the EM panel say the same before the run (*Port(s) … will be solved as
Uncalibrated Ports*), and the run keeps to it: where those ports' feeds are also too close to other metal to calibrate, which
on a die beside a device they usually are, the run solves them uncalibrated as the check said and names the feeds in its
warning, rather than refusing them for a calibration it was not going to do.

**A result that is not passive is said.** A row of the written Touchstone whose σ_max(S) is above 1 by more than 10⁻³ is not
a network a passive structure can be, so the excess is the solve, not the design. The planar solve says so of its de-embedded
points with its cause (*NOT PASSIVE: …*), and the Touchstone carries a caveat line; any other run, a 3D solver's included,
warns naming each such row's frequency and the worst value. Do not read those rows.

The memory limit belongs to the computer, not to an EM setup: it is set once, in
[Settings ▸ Solvers](settings.html#em3d), and holds the planar solver and the 3D solvers alike. Time
grows faster than memory — the factorisation goes as the cube of the unknown count — so doubling the
unknowns costs about eight times as long per frequency.

Two numbers that surprise people, both measured on 1.6 mm FR-4 at 10 GHz:

- **A 4 MB matrix is not a 4 MB sweep.** At N = 552, one frequency costs about 1.7 s once the
  frequency-independent core is built — so a 101-point sweep is about **three minutes**, not "instant".
- **De-embedding multiplies that by about 4.4×.** The calibration standards are not small — on that same
  structure they measure 2.58× the DUT's own unknowns — and they are **78% of the total cost**. A
  de-embedded 101-point sweep of that structure is about 13 minutes.

That is the arithmetic behind [adaptive sampling](#adaptive) being on by default: the per-point cost went
up 4.4× and the number of points did not.

The **accelerated solve** option buys memory first and time second: roughly 4× less working set past
about 900 unknowns, and a faster frequency point past about 1,100 — its frequency-independent state
is built once per structure and the dense factorisation's cost grows as the cube of the unknown count,
so the gap widens with size (about 2× at 1,900 unknowns, an order of magnitude at 3,700). Below the
crossover it is somewhat slower than the dense solve. Its unknown ceiling is never below 12,000. On a
structure with more than one metal level or a via, the vertical unknowns are solved densely beside the
accelerated part, so its memory grows with them as well as with N. Past this machine's memory by that
estimate, or when the estimate is only a lower bound (a near field too large to analyse, which can need several
times the figure), **Simulate** asks before starting (**Simulate Anyway**), and `circuitrf em` starts it only
with `--force`.

<div class="callout note">
<span class="label">It covers de-embedding's own reference-impedance step too</span>
<p>Working out a de-embedded result's reference impedance needs a separate static calculation on each
calibration standard, and a standard reproduces your port's own cross-section — so a <em>wide</em>
port's standard can be as large as the whole structure. With the accelerated solve on, that step is
accelerated as well and judged against the same ceiling as everything else. If a run is still refused
because a calibration standard is too large, coarsen the mesh at the port.</p>
</div>

## The accelerated solve, and when to use it {#aim}

**Accelerated solve** is a checkbox in the EM Setup panel, off by default. It changes *how* the linear
system is solved, not *what* is solved: the same mixed-potential integral equation, the same mesh, the
same basis functions, the same Green's function, checked against the dense path to its own accuracy
gates. What changes is that the matrix is never formed.

### What AIM is

The method is the **Adaptive Integral Method (AIM)** — the standard grid-based acceleration for
method-of-moments problems, and the same family as the pre-corrected FFT and IE-FFT schemes you will
find in the literature.

The idea in one paragraph. A dense MoM matrix is expensive because every basis function talks to every
other one, and the direct solve costs O(N³). But at any useful distance a basis function's field is
indistinguishable from that of a small cluster of point sources carrying the same low-order multipole
moments. AIM exploits that in three steps:

1. **Project.** Lay a *uniform* auxiliary grid over the structure and replace each basis function, for
   far-field purposes only, by weights on a small block of grid nodes chosen to reproduce the same
   moments. circuitRF projects three densities per basis — the x̂ current, the ŷ current, and the charge
   ∇·f — because the operator has two blocks with two different kernels and projecting the current
   without its divergence would accelerate half of it and quietly leave the rest dense.
2. **Convolve.** On a uniform grid the interaction is a convolution, so the whole far field is three
   **FFT convolutions** per matrix–vector product — two for the vector potential, one for the scalar —
   rather than an N² sum.
3. **Correct.** Near pairs — where the multipole approximation is not good enough — are computed
   *exactly*, as they are on the dense path, and the grid's approximation of them is subtracted back
   off. That correction is sparse and O(N).

The system is then solved iteratively (GMRES), preconditioned by the near-field block's own sparse LU.
No dense matrix is ever formed and nothing dense is ever factored.

Two details worth knowing, because they are the reason this works on a real mesh:

- **Your mesh is not the grid.** circuitRF's mesher is edge-graded and conformally cut, which is what
  buys accuracy at low unknown counts — a uniform mesh needs roughly twenty times the unknowns to
  match it. AIM keeps that mesh untouched; only the *auxiliary* grid it projects onto is uniform. This
  is not the "uniform mesh makes the matrix Toeplitz" trick, which would cost you the grading.
- **A non-converged solve throws.** GMRES has an iteration cap, and reaching it raises an error rather
  than returning a current distribution that is smooth, plausible and wrong. That is the backstop
  behind the higher unknown ceiling.

### When to turn it on

**Turn it on when the structure is large.** The switch buys memory first and time second, and both
thresholds are measured rather than estimated:

| Where you are | What the accelerator does |
|---|---|
| Below ~900 unknowns | Nothing useful. Working sets are megabytes either way. |
| Above ~900 unknowns | Roughly **4× less working set** than the dense path. |
| Above ~1,100 unknowns | Also **faster per frequency point**, and the gap widens with size: about 2× at 1,900 unknowns, an order of magnitude at 3,700. |
| Above 10,000 unknowns | Holds a fraction of the dense path's memory, and its ceiling is never below 12,000. |

Concretely, the cases where the answer is yes:

- **The mesh is past the unknown ceiling your memory allows.** The refusal or warning names the switch.
- **A long or wide board at a fine mesh** — anything where N is in the thousands. Measured on a
  length-growth ladder to N ≈ 12,900, the accelerator's working set went 53 MB → 188 MB; the dense
  matrix alone at that size would be 2.3 GB, which is why it is structurally unreachable.
- **A de-embedded run whose calibration standard was refused.** A standard reproduces your port's own
  cross-section, so a wide port's standard can be larger than the DUT. Both the standards'
  frequency-domain solves and their static capacitance step are accelerated, and are judged against the
  same ceiling as the structure.
- **A long frequency sweep on a big structure**, where the frequency-independent projection state is
  built once and reused at every point.

### When to leave it off

- **Small structures.** Below about 1,100 unknowns it is 1.3–1.5× *slower* than the dense solve, and it
  saves memory you were not short of. A bend, a short line, a single stub — leave it off. This is why
  off is the default.
- **A cross-section (quasi-static) setup.** There is no dense system to accelerate — that kernel's
  solve is closed-form per frequency — so the checkbox is disabled there too.
- **When you are checking a result you do not trust.** The two paths are separate implementations of
  the same operator, so running a suspect point both ways is a genuine cross-check. They agree to the
  accelerator's own gates; a disagreement is worth reporting.

### What it does not do

It does **not** change the mesh, the ports, the de-embedding or the physics, so it cannot fix an
accuracy problem — a mesh too coarse to resolve a gap is equally wrong on both paths. It does not raise
the ceiling for multi-level geometry. And it is not a licence to ask for an arbitrarily fine mesh: the
ceiling was set from a length-growth ladder that stayed healthy to N ≈ 12,900, while *refining the
resolution* at a fixed footprint was measured pushing GMRES from 5–8 iterations to 372 by cells/λ = 120
and failing to converge at 140. Growing the structure is well behaved; over-refining a small one is
where the iteration count goes.

## Faster solves {#faster-solves}

A planar frequency point is two jobs: **filling** the matrix and **factoring** it. Which one leads depends on the
layout. Four switches under **Solver options ▸ Faster dense solve** each make one of them faster. Two are on by
default, tabulating the derivative and sharing the shallow images, because they cost no memory to speak of; none changes the
mesh or the problem, and each moves S by round-off only. The sampler
([Choosing the sampler](#adaptive-sampler)) is the other half: it solves fewer points, and these make each point cheaper,
so the two multiply.

**Vector (SIMD) factor** (`"SimdFactor": true`). The dense factorisation's inner update runs on 256-bit vectors with
fused multiply-adds (128-bit where the processor has no wider ones). The factor grows as the cube of the unknown count,
so this matters on large meshes, from a few thousand unknowns up, where the factor is a large share of a point. The
answer equals the default factor's to round-off, not bit for bit: a fused multiply-add rounds once where the scalar
loop rounds twice.

**Tabulate the wall vias' derivative** *(on by default; `"WallDerivativeTable": false` turns it off)*. On a board whose vias are meshed on their
outline ([Vias on their outline](#via-walls)), the rows that touch a via evaluate one Green's-function derivative at
every quadrature node, and those rows are often the largest part of the fill. With this on, that derivative is built
once per frequency as a table of Chebyshev pieces in the radial distance, with its singular (logarithmic) part kept
exact. On a square coil of 1,477 unknowns with a bridge it takes a point from 8.3 s to 3.2 s. A layout without vias is
unchanged.

**Reuse the via weights across frequencies** (`"ReuseViaWeights": true`). A via on the grid (a solid footprint on a
layered part, such as a probe pad's) meets the metal near it through a four-dimensional quadrature over a radial table
of the Green's-function derivative: hundreds of thousands of points per entry, at every frequency. Where each point
falls on the table depends on the mesh only, so with this on the first frequency collects every near entry's points into
weights on the table's samples, and every later frequency's entry is one short sum over its own table. The first
frequency costs what it did, and the weights take memory for the whole run (about 70 MB on the Probe Pad example). The
memory check counts them before the run starts, from the size of each via and the metal near it, so a run they would
push past the memory limit is asked about like any other. A layout without grid vias is unchanged.

**Share the shallow-image integrals** *(on by default; `"ShareShallowImages": false` turns it off)*. The layered medium's Green's function is a sum of
images: copies of the source at (complex) depths below the metal, the terms of the DCIM fit and, under a thin film, the
film's own reflections. An image less than half a cell below the metal (a thin film's, such as a capacitor
dielectric's, or a substrate's that is thin next to large cells) is too sharp, seen from the metal, for the smooth
kernel the rest of an entry reads, so every pair of nearby cells integrates it exactly, on its own. That integral
depends only on the two cells' shape and offset and on the image's depth, so with this on it is worked out once for
every pair alike and read back by the rest. A thin film's images keep their depths from one frequency to the next, so
their integrals carry over too; a fitted image moves with frequency and is worked out again. It covers the cells on the
grid; the band along a diagonal or curved edge ([Boundary cells](#boundary-cells)) integrates its own as before. With
0.5 µm of film between a coil's two metals, a point of 3,326 unknowns takes 9 s instead of 20 s. A layout with no such
image is unchanged.

**The wall rows use every core** whichever way these are set: they are filled in parallel over their entries, so a
board with only a few wall vias no longer fills them on one thread. That one needs no switch, because the matrix it
gives is identical to the bit.

**A many-port point uses every core after the factor, too.** With many ports, the back-substitution that turns the
factor into one solution per port runs its ports in groups across the cores, and the radiation pattern reads each
grid cell's spectrum from factors worked out once per direction for every distinct cell size and position, not once
per cell. **The direct via tables** (the ones far-apart vias and vias through a layered part build at each frequency)
compute their samples across the cores. The band's shallow-image integrals, kept from one frequency to the next, are
kept only for the depths the next frequency asks for, so they no longer grow with the number of frequencies. None of
these needs a switch: each gives numbers identical to the bit.

**What they measured.** Three points per layout (the band's start, centre and stop, adaptive sampling off), the whole
run's wall time including meshing and set-up, one run at a time on a shared 10-core node with the core cap at 10:

| Layout | Unknowns | Switch | Off | On | Worst \|ΔS\| |
|---|---:|---|---:|---:|---|
| Broadband | 10,468 | Vector factor | 360 s | 167 s (2.2×) | 7.1e-11 |
| Patch 5×5 | 13,300 | Vector factor | 966 s | 558 s (1.7×) | 1.6e-13 |
| Lumped LC | 302 | Wall table | 43.0 s | 21.6 s (2.0×) | 0 |
| Filter Board | 907 | Wall table | 66.7 s | 23.2 s (2.9×) | 0 |
| Stage | 1,558 | Wall table | 120.5 s | 51.7 s (2.3×) | 1.4e-13 |
| TSV | 228 | Wall table | 172.1 s | 89.0 s (1.9×) | 2.9e-14 |
| Interdigital | 702 | Wall table | 125.4 s | 105.6 s (1.2×) | 0 |

The vector factor's gain on the whole run is smaller than on the factor itself, because meshing, set-up and the fill
do not change. Interdigital gains least from the table because its
band rows, not its wall rows, lead its fill. A 0 means S was identical to the bit.

The wall-table rows were measured with the wall rows still on one thread. The parallel wall block alone, with every
switch off, takes Lumped LC from 43.0 to 25.5 s, Filter Board from 66.7 to 25.4 s and TSV from 172.1 to 105.5 s, with S
identical to the bit; with the table on as well they run in 18.7, 16.6 and 84.4 s. A layout without wall vias (Hairpin,
8.8 s) is unchanged.

**What the via weights, the shallow images and the no-switch changes measured.** The same three-point runs, before
and after these changes, one at a time on a shared Linux node with 10 CPUs reserved:

| Layout | Unknowns | What changed | Before | After | Worst \|ΔS\| |
|---|---:|---|---:|---:|---|
| Patch 5×5 (25 ports, vector factor on in both) | 13,300 | back-substitution and pattern on every core | 716 s | 345 s (2.1×) | 0 |
| Microstrip Internal | 519 | direct tables on every core | 112 s | 61 s (1.8×) | 0 |
| Probe Pad | 750 | via weights (switch on), direct tables | 432 s | 215 s (2.0×) | 1.3e-10 |
| Interdigital (wall table on in both) | 702 | shallow images shared (switch on) | 159 s | 139 s (1.15×) | 9.0e-11 |

The via weights pay for themselves after the first frequency: on Probe Pad the first point costs what it did and every
later one is about five times cheaper, so a long sweep gains more than these three points show. The 1.3e-10 is at
1 GHz, where the pad is nearly lossless and the reflection moves that much under any change of arithmetic order.
Interdigital's shallow images are its substrate's fitted images, which move with frequency, so it gains within each
point and nothing carries to the next; its band, which leads its fill, is unchanged. Its times are the better of two
runs each, which differed by up to a quarter on the shared node; the switch was faster in both pairs.

**When to turn them on.** The vector factor on any mesh past a few thousand unknowns; the table on any board with wall
vias; the via weights on a layered part with grid vias and more than a couple of frequencies; the shared shallow
images on a layout with a thin film (a capacitor's dielectric) or with cells large next to the substrate's thickness.
Leave them off to reproduce an earlier result to the bit: a result made with any of them on is stamped with it, and
reads as stale against a setup with it off, naming the solver options.

## What the engine refuses, and why a refusal is better {#refusals}

A wrong EM answer is smooth, plausible and expensive — it goes into a design, and the board comes back
wrong. So this engine refuses rather than extrapolating, and every refusal names the specific feature
and says where the capability arrives.

The refusals you are most likely to meet:

| Refusal | What to do |
|---|---|
| **"This geometry has a bend at (x, y)"** — from the quasi-static kernel | Nothing: the full-wave kernel takes it. This message means the cross-section extractor declined, which is how the two kernels divide the work. |
| **The predicted unknown count exceeds the ceiling** | A warning, not a refusal: Simulate asks, and **Simulate Anyway** starts it. To fit, coarsen the mesh or simulate less of the structure. See [the budget](#budget). |
| **"Port n is ambiguous"** | Move the label off the corner onto a clean end face. |
| **Two ports naming the same number** | Renumber one. |
| **"Port n is an internal delta-gap port… not ON any conductor"** | An internal port cuts the metal, so it has to be placed on the metal. Move the label onto the conductor, or make it an edge port if you meant the end. |
| **"…an internal delta-gap port with no direction on it"** | Rotate the port to point the way current should flow across the cut. There is no nearby conductor end to infer a direction from in the middle of a trace, and the sign is not guessed. |
| **"Port n is an internal port… not ON any conductor"** | An internal port's + terminal is the metal, so it has to be on the metal. Move the label onto the conductor. |
| **"…there is nothing to build its path to the ground plane from"** | The rare case: no via drawn, no default via size in the technology, and no substrate height to fall back on. Draw a via, or give the technology a default via size. |
| **This run has no ground plane** | Every port's negative terminal is the stackup's ground-designated conductor, so a stackup without one cannot be solved at all. See [The stackup](stackup.html). |
| **"…the conductor under it has no interior cut to gap"** | The conductor is only one cell long where you put the gap, so there is no pair of adjacent cells to break between. Raise Cells per wavelength, move the port into the middle of a longer run, or make it an edge port. |
| **The DCIM fit is outside its validated range** | The structure is electrically larger than the fitted kernel covers at that frequency. Narrow the band. |
| **Vias farther apart than the vertical kernel's direct tables can afford** | Rare: the run already takes direct integration for the vias that need it, and refuses only when its tables would cost more than about 30 minutes a frequency point. In order of cost: lower the sweep's top (the refusal names the frequency that brings every pair inside the fitted range), turn on the **direct vertical (via) kernel** to accept the cost, or bring the vias closer together. |
| **No stackup** | An EM run refuses without a technology rather than inventing one — the one place a missing technology is not degraded gracefully. |

A refusal you can read is worth more than a number you cannot check.

## Using EM results in a circuit simulation {#cosim}

**An EM run produces a Touchstone file.** That is the whole co-simulation story, and it needs no new
machinery.

1. Lay out the structure — a matching network, a coupler, a bias tee.
2. Set up and run the EM analysis. It writes an `.sNp` to a predictable path derived from the layout and
   setup names.
3. Drop an [SnP component](components.html#snp) into your test bench and point it at that file.
4. Run harmonic balance with the real device model beside it.

### Putting a component in the middle of the metal

An [internal delta-gap port](#ports) is how a component gets *into* the metal rather than beside it. The
workflow is the ordinary one with one extra port:

1. Draw the conductor as **one continuous piece** — do not draw a slot where the component goes.
2. Put edge ports where power enters and leaves, and an **internal delta-gap port** where the component
   goes. Three ports, so the EM run writes an `.s3p`.
3. Drop that `.s3p` into a schematic and **connect the component to the gap's port**.

{{ui: em-series-gap-cosim}}

Ports 1 and 2 are the line's ends. The 1.2 pF capacitor sits on **port 3** — the gap — and it is in
**series** in the metal: everything that gets from port 1 to port 2 goes through it.

<div class="callout note">
<span class="label">It looks like it goes to ground. It does not.</span>
<p>Port 3's two terminals are the two lips of the cut — neither of them is the ground plane. The
schematic draws every port of an N-port against a shared ground because that is how an N-port is
written down, not because one lip is grounded.</p>
<p>What matters is the constraint, and it is the right one: terminating port 3 with an impedance
imposes <em>V₃ = −Z·I₃</em> on the <strong>gap</strong> voltage and the current <strong>crossing the
gap</strong>, which is exactly "put Z into the cut". Ground here is bookkeeping.</p>
<p>For a component that genuinely does return to ground — one that takes current from the trace down
to the ground plane — the port you want is an <strong>internal port</strong>, placed on the metal
where it attaches. Same schematic step, different port: there, port 3's − terminal really is the
plane.</p>
</div>

### Putting a component from the metal down to ground

Same three steps, one port type further:

1. Draw the conductor. (You may draw the via to ground where the component attaches, and the port will
   use it — but you do not have to; the solver builds that path if it is not there.)
2. Put edge ports where power enters and leaves, and an **internal port** where the component attaches.
   Three ports again, so the run writes an `.s3p`.
3. Connect the component between that port and ground in the schematic.

Port 3's + terminal is the metal and its − terminal is the ground plane, so the connection in the
schematic means what it looks like this time. The EM run models the whole path down to the plane,
**including its inductance**; your component model is only the component. Which conductor the plane is
comes from [the stackup](stackup.html).

Two practical notes, for either kind of internal port:

- **Leave port 3's reference impedance at 50 Ω** unless you have a reason. It is a reference the answer
  is expressed in, not a property of the gap; the `.sNp` header records it and the schematic reads it
  back, so the two cannot disagree.
- **Use it for anything the gap can carry**: a series R, L or C, a measured 2-port of a real part, or a
  device terminal. The EM run models the artwork; the schematic models the part. Neither approximates
  the other, which is the whole point of splitting them.

### Putting a component between metal on two levels {#two-level-part}

Put an **internal** port on one pad, and in its Properties set **Return** to the layer of the pad above or
below it. The port's + terminal is the pad it stands on and its − terminal the other pad. Connect the
component across that port in the schematic, as for the series gap: its − terminal is the other pad, and
the shared ground the schematic draws is bookkeeping.

- **The port is a gap in the via joining the two pads.** Draw that via if you want its size; otherwise
  the run builds one at the technology's default via size, at the label, and says so. The two pads have
  to overlap across it. The via's inductance is part of what the port sees, as a part's own leads would be.
- **The two levels need not be next to each other.** With analysis levels between them the via runs through
  them, with its own cross-section on each, as a drawn via through several levels does. The port is the gap
  next to the pad it stands on. A built via needs a clearance on each level between: metal there is refused,
  naming the level, because a via through it would connect to it. A via you draw is used as drawn, and it
  has to reach the whole way.
- **A 3D setup of the same layout reads the same Return**, so the two solvers build the same port. A 3D
  port table that states a different Return for it is refused, naming both.
- **An internal port with no Return set, over metal on a lower level**, is refused: the path the run would
  build to the ground plane would pass through that metal without connecting to it. The refusal names the
  layer to set as its Return when that is the adjacent one.

A two-level fixture solved both ways (pads 300 µm square, 100 µm and 200 µm of εᵣ 3) agrees with 3D to a
worst |ΔS| of 0.002 at 1 GHz and 0.023 at 10 GHz, closer than 3D's own two mesh densities agree with each
other; with 0.5 pF across the port, |S21| agrees within 0.04 dB. With a third level between the two pads
the agreement is the same, 0.002 to 0.019, and a capacitor or a short across the port agrees as closely. With
the port left open the two lines couple more strongly in the planar run than in 3D (|S21| 0.16 against 0.12
at 10 GHz). The planar via's piece on the level between stays joined to the − pad, closer to the + pad than
anything in 3D's port, which is a sheet with no metal in it.

### Everything else about co-simulation

Three consequences, all good ones:

- **The artefact is inspectable and portable.** It is a Touchstone file: plot it, archive it, hand it to
  a colleague, diff it against a measurement.
- **Re-running is a file update**, so the schematic picks up a new result the same way it picks up any
  changed source.
- **Staleness is detectable.** The file's header is stamped with the stackup, the mesh settings, the port
  definitions and a hash of the geometry — hashed separately, so a warning can say *which* of the three
  moved. A stale `.sNp` sitting beside an edited layout is reported rather than silently wrong.

The EM result also carries a **diagnostics group** alongside `S` and the per-port `Z0`, and the two
kernels deliberately do not share its name: the quasi-static kernel's is `tline` (Z_c, γ, ε_eff,
attenuation, R/L/G/C per unit length) and the full-wave kernel's is `planar` (γ, Z_c, ε_eff,
attenuation, C per unit length, and the calibration's own residual and usability flags). A per-unit-length
quantity from a 2D quasi-static solve and one back-solved from a de-embedded full-wave S-matrix are
different claims. They agree on a uniform line, and they diverge with frequency — which is dispersion,
and is a *result*.

## Worked example: a microstrip line with a bend {#worked}

A 50 Ω line on the PCB starter technology, with a right-angle bend in it. The point of the exercise is
that the bend is exactly what a circuit model handles badly and an EM solve handles well.

### 1. Draw it

New layout on the PCB starter technology — 1.6 mm FR-4, ε<sub>r</sub> 4.4, tanδ 0.02, 1 oz copper,
bottom ground. Display unit mil.

A 50 Ω line on that stack is **W ≈ 2.9 mm (114 mil)**. Draw two rectangles on Top Copper:

```text
horizontal arm:   from (0, 0)          to (400 mil, 114 mil)
vertical arm:     from (286 mil, 0)    to (400 mil, 400 mil)
```

They overlap in the corner square, which is what makes it one conductor. Leave the corner square — an
unmitred bend is the thing being measured.

{{ui: mom-bend-layout}}

### 2. Set the stackup

Nothing to do. The stackup comes from the technology, and the EM Setup panel shows it back to you:
`FR-4 1.6 mm εr 4.4 tanδ 0.02` between `Top Copper 35 µm` and the ground plane. Check the **Ground
reference** row reads the ground plane and not something else.

{{ui: mom-bend-stackup}}

The cross-section prints every thickness in the technology's own display unit, which on this board is
**mil** — so the core reads 62.99 mil, which is the 1.6 mm above, and each copper reads 1.378 mil,
which is 1 oz. If anything there is not what you expected, that same drawing is live at the top of the
Technology Editor's **Stackup** tab: click a band to land on its fields and change them in place — see
[The stackup](stackup.html#cross-section).

That is the whole stack this run sees. The soldermask, the silkscreen and the outline are drawing
layers with no stackup band, so they are not in the solve at all — see [The stackup](stackup.html) for
which drawing layers become physics and which do not.

### 3. Place ports

Port tool; click the horizontal arm's left end face, then the vertical arm's top end face. Two labels,
`1` and `2`. Check the notes: each port should report the edge it resolved to and the direction current
flows in. If either says "ambiguous", the label is on a corner — move it.

Leave both reference impedances at 50 Ω.

{{ui: mom-bend-ports}}

The two ports are on **different faces** here, which is the arrangement de-embedding likes: they are
as far apart as this piece of artwork allows, and neither feed runs alongside the other. A structure
whose two ports leave the same edge is the one to look at twice — see
[De-embedding](#deembedding), whose rules of thumb are all consequences of one fact, that port-to-port
coupling is the error floor.

### 4. Choose a mesh

Leave the mesh on its defaults for the first run and press **Mesh** — not Simulate. Read the mesh
report:

- **Unknowns**: expect a few hundred. Well under the ceiling.
- **The largest cell, and what set it**: the report names whichever of the two caps was binding, which
  is the question every later mesh change turns on.
- **The finest cell**: a small fraction of 114 mil — that is the edge mesh doing its job. The notes say
  how many graded cells it put at each edge and what they cost.

{{ui: mom-bend-mesh-settings}}

Those are the numbers "defaults" means, and the summary under them is the report. The two you will
change first if you change anything are **Cells per wavelength** and **Cells across conductor** — and
which of the two actually binds depends on the geometry, which is what **This metal is** decides. On
this structure the two land within 2 % of each other — λ_g/20 is 28.1 mil and the 114 mil width over
4 cells is 28.5 — so the wavelength cap wins by a whisker, and the report says which.

Pressing Mesh also draws the grid over the artwork, which is worth looking at once:

{{ui: mom-bend-mesh}}

The arithmetic behind it: at 10 GHz on this stack λ_g is 563 mil, so λ_g/20 is 28 mil — about 14 cells
along each 400 mil arm and 4 across the 114 mil width, which the edge mesh then refines to 9 by adding
three graded cells at each edge. That comes out at **351 cells and 654 unknowns**, which is the few
hundred the step above says to expect. A number wildly different from that means something is wrong
with the geometry or the layer mapping, not with the mesh settings.

### 5. Set the sweep and run

1 to 10 GHz, 101 points. Leave adaptive sampling on. Press **Simulate**.

Expect roughly a minute or two — most of it in the calibration standards, not the structure. The run
reports how many points it actually solved.

### 6. Read the result

The result opens in the [Data Display](data-display.html). Two plots are worth making, and they answer
different questions.

**S₁₁ on a Smith chart** says what KIND of mismatch this is, which no magnitude plot can:

{{ui: mom-bend-smith}}

It is one clean spiral. At 1 GHz the point sits almost exactly at the centre — a 50 Ω line into 50 Ω
is matched, and the bend is electrically tiny — and it winds **clockwise** and **outward** from there.
The winding is the two arms' electrical length, which is why it is one full turn across the band; the
outward drift is the discontinuity itself, growing with frequency. An ideal corner between two
perfectly matched lines would sit at the centre for the whole sweep, so **everything you can see here
is the bend**, and how far out the locus has travelled by the top of the band is how much of it there
is.

**Magnitude and phase against frequency** is where the numbers are. Put |S₁₁| and |S₂₁| in dB on the
left axis and both phases on the right — the trace card has a left/right toggle for exactly this, and
without it the dB curves flatten into the bottom of a frame scaled for ±180°:

{{ui: mom-bend-mag-phase}}

| What to look for | What it means | What this run gives |
|---|---|---|
| \|S₂₁\| close to 0 dB at 1 GHz, falling smoothly | Ordinary conductor and dielectric loss on FR-4 | −0.05 dB at 1 GHz, −2.9 dB at 10 GHz |
| \|S₁₁\| low at 1 GHz, rising with frequency | The bend's shunt capacitance beginning to matter | −39 dB at 1 GHz, −7.1 dB at 10 GHz |
| A smooth ∠S₂₁, roughly −βℓ | The electrical length of the two arms | −36°/GHz at the bottom of the band steepening to −45°/GHz at the top, 360° in all — one wrap. The steepening is dispersion |
| Σ\|S\|² slightly below 1, smooth | Passive and lossy, as expected | 0.989 at 1 GHz falling to 0.70 at 10 GHz |

Your own numbers will not match these to the last digit — the mesh is a function of the cell sizes
your build's defaults produce — but every one of the four shapes should be there, and a result that
breaks one of them is a setup problem rather than a physics one.

### 7. Sanity-check it against the circuit model

This is the step people skip and should not.

Build the same thing in a schematic from [MLIN](components.html#mlin) and
[MBEND](components.html#mbend) with the same widths, lengths and substrate, and run an S-parameter
analysis over the same band. Overlay the two in one Data Display — the EM result is a Touchstone file,
so [add it as a second data source](data-display.html#free-floating) and put both traces on one plot.

Give each MLIN **286 mil** of length, not 400: the bend model owns the corner square, and its reference
planes are that square's two edges. 400 − 114 = 286 either side. Leave every substrate parameter
unstated — the microstrip family's own defaults are 1.6 mm of ε<sub>r</sub> 4.4 FR-4 with tanδ 0.02 and
35 µm of copper, which is this stackup exactly, and restating them is a second place for the two to
disagree.

{{ui: mom-bend-em-vs-circuit}}

They should agree closely at the bottom of the band and separate at the top, and they do: on this run
the two S₁₁ phases are 2° apart at 1 GHz and 46° apart at 10 GHz, and the two magnitudes cross at
4.4 GHz. Below the crossing the closed-form bend reads a few dB **more** reflection than the solve
(−29.9 dB against −39.4 dB at 1 GHz — a difference between two numbers that are both negligible);
above it the solve keeps climbing while the model levels off, and by 10 GHz the model is reading
−8.0 dB where the structure gives −7.1 dB. **That divergence is the whole reason to own an EM
solver**: the formula was fitted on a family of bends and has a validity range, and the top of this
band is at the edge of it.

**If they disagree at 1 GHz, something is wrong with your setup, not with the physics** — check, in
this order: the line width (is it really 50 Ω on this stack?), the substrate (does the schematic's
MLIN carry the same ε<sub>r</sub> and h?), the arm lengths (286, not 400), the ground reference, and the
port sides.

### 8. Refine once

Raise cells per wavelength by 1.4× and re-run. If |S₁₁| at the top of the band moves by less than you
care about, you are converged. If it moves a lot, refine again — and if it moves *differently* each
time on a mitred bend, check that **Boundary cells** is **Band**, the default — see
[Boundary cells](#boundary-cells).

### 9. Run it again without the GUI

Once the setup is right, it does not need the window any more. `circuitrf em Bend.cem` runs the same
extraction, the same mesh and the same solve, and writes the **same two files** to the same place — so
a re-extraction after a technology edit is one line in a script, and the schematic that references the
Touchstone picks the new result up with no further action. See
<a href="cli.html#em">the command line, EM section</a>.

<p class="small">See also: <a href="em-setup.html">EM Setup</a> — the panel, control by control ·
<a href="layout-editor.html">The Layout Editor</a> · <a href="cli.html#em">Running an EM setup
headless</a> · <a href="wbond.html">wBond</a> (3D bondwires) ·
<a href="components.html#mlin">The microstrip component family</a> ·
<a href="data-display.html">The Data Display</a> ·
<a href="../app-notes/an01-ports-and-coupling.html">AN-01</a> — coupled lines, where their ports go,
and how two coupled feeds are de-embedded together.</p>

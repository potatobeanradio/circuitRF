# circuitRF — RF passives: one plan per topology

**Status:** built; each part below simulates, draws, goes through Update Layout and LVS, and has its tests ·
**Date:** 2026-11-16

- **Sections** (§1): line, tee, curve, mitred or square corner, gap, taper, cross, open end, coupled pair or
  interdigitated set, N coupled strips (§3.6), broadside pair (§3.10) and radial stub (§3.5).
- **Elements:** MRADIAL, the radial and butterfly stub (§3.5); MCLINN, N coupled lines (§3.6).
- **Shared pieces:** sites, with an optional `Footprint` (§3.7); `PlanRoute`, a line folded to a phase at F (§3.8).
- **Dividers and couplers**, with their options:
  - MWPD, the Wilkinson divider: `K`, `N` to seven with `Band` (§3.1), `Corner` (§3.4);
  - MGPD, MBPD and MTPD, the Gysel, Bagley polygon and tee dividers: `Corner` on the rings, MBPD's `N`, MTPD's `K` (§3.9);
  - MBLC, the branch-line hybrid: `N` to four (§3.2);
  - MRRC, the rat-race hybrid: `Corner` (§3.4), `Meander` (§3.12), `Form` = `CoupledLine` (§3.13);
  - MCLC, MIDC and MCBL, the coupled-line coupler, interdigitated coupler and balun (§3.3): MCLC's `Sections`,
    `Broadside`, `Tandem` and `Compensation`, MIDC's `Fingers` (§3.10);
  - MSPS, the Schiffman phase shifter: `Reference` (§3.11);
  - MDLY, the delay line: `Style`, `Corner`, `Coupled` (§3.12);
  - MRPAD, the resistive attenuator and splitter: `Form` (§3.14).
- **Filters**, three families that store geometry: MCRC, the coupled-resonator filters (§3.15); MLAD, the microstrip
  ladder (§3.16); MCLA, the coupled array (§3.17).
- **Lumped realisations** of MWPD, MBLC, MRRC and MCBL, `Realization` = `Lumped` (§3.14).

Dividers, couplers, baluns and planar filters on microstrip, each one built-in part that is defined once and read the
same way by the schematic, the layout, LVS and EM. Each part has its own subsection in §3.

## 1. The idea

**Every part is a plan.** A part is a short list of standard sections — straight lines, tees, curves and coupled lines —
joined at numbered nodes and placed in the part's frame. One model stamper (`MicrostripPlanModel`) simulates any plan,
and one PCell drawer (`PassivePlanPCells.Draw`) draws any plan, each section through the existing part's own model and
its own generator. A new topology is therefore only a new plan function: it writes no model and no drawing code, its
circuit and its copper cannot disagree, and LVS and EM read the specs it was planned from. That is what makes the set
one standard, generic design rather than a set of one-off parts. The rest of this section is how each piece works.

**A plan made of sections.** Each topology has one pure function in Core, `src/Core/Devices/Microstrip/<X>Plan.cs`, that
takes the part's specs and the substrate and returns a `PassivePlan`: the part's pin names, and a list of sections. A
section is an EXISTING microstrip part placed in the passive's frame — an MTEE (`PlanTee`), an MCURVE (`PlanCurve`), an
MLIN (`PlanLine`), an MMITER or MBEND corner (`PlanBend`), an MCLIN or a set of interdigitated strips
(`PlanCoupledLine`), N coupled strips (`PlanCoupledStrips`, §3.6), an MGAP (`PlanGap`), an MTAPER (`PlanTaper`), an
MCROSS (`PlanCross`), an MRADIAL (`PlanRadialStub`, §3.5), a BCLIN or MBCLIN pair (`PlanBroadsideLine`, §3.10) — with
the plan node each of its pins joins and a pose (where its pin 1 sits, a turn in quarters; a cross's centre, its own
origin). Nothing in a plan is a new kind of line: it is the
vocabulary circuitRF already has, arranged. The one term that is not a part of its own is a line's open end
(`PlanOpen`), below. Every dimension is held on a 2 nm grid
(`PassivePlan.OnGrid`), so halves are whole database units and two pieces that meet in the plan meet to the last unit
in the artwork.

**One model for every plan.** `MicrostripPlanModel` stamps each section through that part's own model
(`MicrostripTeeModel`, `MicrostripCurveModel`, `MicrostripLineModel`, `MicrostripCoupledLineModel`,
`MicrostripMiterBendModel`, `MicrostripBendModel`, `MicrostripGapModel`, `MicrostripTaperModel`, `MicrostripCrossModel`,
`MicrostripMultiLineModel`, `MicrostripRadialStubModel` and the broadside pairs' models, with their own validity
warnings; an open end is `MicrostripOpenEnd`'s capacitance on MLIN's or MCLIN's own line) into a `LocalAdmittanceBlock` on the plan's nodes and Kron-reduces the internal nodes away — the way
MTEE already stamps the arms it draws (`JunctionArms`).
The block is shared with MTEE for that reason. A topology therefore writes no stamping code at all.

**One drawing path from the same plan.** `PassivePlanPCells.Draw` draws each section through that part's own generator
(`MTeePCell`, `MCurvePCell`, `MlinPCell`, `CoupledLinePCells`, `MMiterPCell`, `MBendPCell`, `MGapPCell`, `MTaperPCell`,
`MCrossPCell`, `MRadialPCell`; an
open end draws nothing), turned and moved to its pose, and takes the passive's
pins from those parts' own pins. So the model and the layout are the same pieces by construction, not by two
implementations agreeing.

**Gaps, tapers and open ends.** Three sections the filters are built from: a ladder of series lines, gaps, tapers and
shunt stubs, coupled-resonator chains and coupled arrays. Each takes any widths and any pose, and numbers its nodes as
the others do. Tests: `PlanSectionsSParamTests` (each in a small plan is its parts wired by hand to 1e-9, the open end
as a capacitor; the stub below), `PlanSectionsPCellTests` (each draws its own generator's artwork) and
`MicrostripOpenEndTests` (the closed form against an independent solve; a gap's refusal and warning).

- **`PlanGap`, a series gap.** Two line ends of width W, S apart: `MicrostripGapModel` (Cg across the gap, Cp to ground
  at each end) and `MGapPCell`, which draws no copper, only the two ends, so the lines either side end exactly S apart.
  S ≤ 0 is MGAP's own refusal, a ratio outside its fit MGAP's own warning. Its two nodes are separate copper, so a plan's
  DC islands stop at it. End-coupled resonators and DC blocks are lines and gaps.
- **`PlanTaper`, a linear taper.** W1 to W2 over L: `MicrostripTaperModel`'s cascade of MLIN sections and
  `MTaperPCell`'s trapezoid.
- **`PlanOpen`, an open end.** A line end with nothing attached holds charge in the field fringing past it, and without
  it every stub and resonator in a plan would resonate high. (A section's pin left free with no `PlanOpen` now takes
  the same open end, at static Z0 and εeff, as a placed part's free pin does: `MicrostripPlanModel.AddOpenEnds`.) No term for it existed. MGAP's shunt capacitance levels off
  past S/W = 1, but as a clamp of its even-mode fit rather than an open end: 8.9 fF at W = h = 508 µm on εr 3.66, where
  the gap's own electrostatic reference (`testdata/microstrip-gap`) puts 13.4 fF in one open end, and only for W/h 0.5
  to 2. So `MicrostripOpenEnd` is Kirschning, Jansen and Koster's end extension Δl
  ([10.1049/el:19810088](https://doi.org/10.1049/el:19810088), §7), a closed form in W/h, εr and the static εeff, stated
  for 0.01 ≤ W/h ≤ 100 and εr ≤ 128 (12.85 fF in that case). Δl is geometry and is evaluated once; the end stamps as the
  capacitance that length of line holds, C = Δl·√εeff/(c·Z0), at MLIN's dispersive Z0 and εeff at each frequency. On one
  strip's end node that C goes to ground. On the two end nodes of a `PlanCoupledLine` pair, given S, each mode takes the
  same Δl form at its own static εeff, and its own C from MCLIN's Kirschning–Jansen modes: Ce to ground at each end and
  (Co − Ce)/2 between them, so the pair driven alike sees Ce and driven opposite Co. On 20 mil RO4350B a 50 Ω end is
  0.217 mm, and it moves a quarter-wave stub's null from 2.4253 to 2.3969 GHz, where the bare stub 0.217 mm longer has
  it, to within 0.1 % of the shift. A stub's open end has a near-zero self admittance at resonance and the local block
  does not pivot, so a plan numbers it first of its internal nodes, as MCBL does.

**Specs are the stored parameters; geometry is a readout.** A part stores what a designer specifies — Z0 and F, and where
the part has them N (sections), `Coupling` or `ZL` — plus the few layout choices no spec decides (`Gap`). Widths, lengths and radii
are derived on the technology's substrate, every time, by the plan. The Properties editor shows them
(`ParameterEditorViewModel.DividerReadout.cs`, which calls the plan itself), and they are never stored, so a design moved
to another board re-derives its lines rather than keeping the wrong ones. This is MKLOPF's shape (Z1/Z2 stored, widths
derived), not MLIN's (W stored). The filters (§3.15 to §3.17) are the exception, on purpose: they store geometry, which
a synthesis fills.

**Lumped parts stay ordinary parts on pins.** A topology that needs a resistor, a capacitor or a via has a pin pair for
it and the part is placed on those pins in the schematic, with its own land pattern. It is then a real device to LVS, the
BOM, yield and the layout: a Wilkinson's isolation resistor is a resistor of 2·Z0 on `R2`–`R3`, and Update Layout from
Schematic lays its 0402 across the ring's gap because `Gap` is the land pattern's pin span. A PCell has no sub-instances
(`PCellResult`), so a resistor inside the part would need a contract change and would hide the part from all of these.
Each such place is a plan's *site* (§3.7), which the readout lists and Place Site Parts fills.

## 2. Why a standard pattern and not one-off parts

- **Consistency.** Every topology has the same parameter style, the same readout, the same pins-for-lumped-parts rule
  and the same refusals (`device.<topology>.*`), so a user who has placed one has learnt them all.
- **Less code per part.** A new topology is a plan function and registration rows (§4). The stamping, drawing, pin
  handling and readout plumbing exist once.
- **LVS and EM read the same parameters.** The generated cell carries the specs it was drawn from, so LVS compares
  Z0, F and Gap against the schematic (an F mismatch is one `lvs.property.mismatch`), and the EM solves the copper the
  model describes.
- **Tested against hand-built parts.** Because a plan IS existing parts, each composite has an exact oracle: the same
  sections wired by hand as explicit MTEE/MCURVE instances must give the same S-matrix to 1e-9
  (`WilkinsonSParamTests.TheDivider_IsItsSectionsWiredByHand`). Its numbers are checked against the closed form
  (`WilkinsonPlanTests`), its layout through Update Layout and LVS (`testdata/schematic-to-layout/F8-wilkinson-divider`),
  and its board against Planar MoM, EMerge and Palace (`examples/Dividers and Couplers`).

## 3. The parts

### 3.1 MWPD, the Wilkinson divider

Pins `1` (input), `2`, `3` (outputs), `R2`, `R3` (the resistor's ends). The plan: an input tee whose branch is pin 1, two
arms of √2·Z0 (a straight run on the tee, then a 180° MCURVE) coming back face to face across `Gap`, and an output tee at
each arm's end whose branch leaves outward to pin 2 or 3; the output tee's inner end is R2 or R3. Widths are MLIN's at F
(its dispersive Z0); each arm is λg/4 at F in MLIN's dispersive εeff, measured between the junctions' reference planes,
which fixes the curve radius. Each port pin sits one 50 Ω width of line beyond its junction.

| Parameter | Stored | Meaning |
|---|---|---|
| `Z0` | yes, Ω | Port impedance. Arms √2·Z0, isolation resistor 2·Z0. |
| `F` | yes, Hz | Centre frequency: each arm is λg/4 here. |
| `Gap` | yes, m | The isolation resistor's pin span; the ring closes across it. 1.35 mm is an 0402 at nominal density. |
| `SignalLayer`, `GroundReference` | yes | The usual layer choices; empty follows the technology. |
| `K` | yes, 1 | Split ratio, P3/P2 = K² (below). |
| `N` | yes, 1 | Sections, 1 to 7; the pins are 3 + 2·N (below). |
| `Band` | yes, 2 | f2/f1 of the multi-section design, centred on F. |
| `Corner` | yes, a name | `Curve` (the default), or `Miter` / `Square`: the ring a rectangle of MMITER or MBEND corners (§3.4). |
| `Realization`, `Arm` | yes, names | `Distributed` (the default) or `Lumped`, and the lumped arm, `Pi` or `Tee` (§3.14). |
| `Footprint` | optional | The resistor's land; when set, its span replaces `Gap` (§3.7). |
| W, arm W, L, ring radius, isolation R | readout | Derived by `WilkinsonPlan.Build` on the substrate; for a variant, every line and resistor. |

Refusals: a non-positive spec, an impedance no width reaches on the substrate, and a quarter wave too short to make a
ring (high F or a wide Gap).

#### The variants: the same part, the same pieces

Both variants are MWPD with a parameter, not new parts. At `K` = 1, `N` = 1 the plan is the equal split's to the last bit
(`WilkinsonPlanTests.TheEqualSplit_IsUnchangedBitForBit` fingerprints every number of it, taken before the variants
existed), so no placed divider moves.

**What they reuse unchanged.** Every variant is still MTEE and MCURVE sections: no new section kind, so
`MicrostripPlanModel` and `PassivePlanPCells.Draw` did not change. A transformer is an output tee's branch; a further
section is a tee's through arm; a junction with no metal past the through line is MTEE's straight-line case. The
composite-against-its-parts test is the same function over any plan. LVS reads `K`, `N` and `Band` off the artwork like
`Z0` and `F` (a `K` or `Band` mismatch is one `lvs.property.mismatch`). The readout prints the plan's own list of lines and
resistors.

**Unequal split, `K`** (Parad and Moynihan). Arms of Z0·√(K(1 + K²)) to port 2 and Z0·√((1 + K²)/K³) to port 3 leave the
arms' ends at K·Z0 and Z0/K, so they sit at equal voltage while carrying powers in the ratio K²; a λg/4 transformer of
Z0·√K and Z0/√K on each output tee's branch brings them back to Z0, and the resistor is Z0·(K + 1/K). The arms' εeff
differ, so their quarter waves differ in length. The plan keeps one curve radius (so R2 and R3 still face each other
across `Gap`) and takes the difference up in the input tee's two through lengths, which puts the gap's centre a little
off the input's axis. At K = 1 the transformers are Z0 lines and are left out, which is what keeps the equal split
bit-exact; the cost is a 90° step in the outputs' phase between K = 1 and a K just off it.

**Multi-section, `N` = 2 to 7** (Cohn). The even-mode half is a chain of quarter waves from 2·Z0 to Z0, made equal-ripple
over the band f1 = 2F/(1 + Band) … f2 = 2F·Band/(1 + Band) and symmetric (z_k·z_(N+1−k) = 2), so one unknown, z_1, is
found by bisection where the reflection vanishes at the first Chebyshev zero, cos θ = cos θm·cos(π/(2N)), θm = π/(1 + Band).
The odd-mode half is a short at the input, the same sections, and half of each resistor to ground at every junction; the
resistors make that half's admittance exactly Z0⁻¹ at the even mode's own zeros (θ1 and, by the lines' symmetry,
π − θ1; for N = 3 also π/2), N real equations in N conductances solved by Newton's method from all ones. Matched in both
modes there, every port is matched and the outputs isolated. The tests hold the N = 2 solve to an independent closed
form (the two-section transformer's z_1 = √(A + √(A² + 2)), A = 1/(2·tan²θ1), and the two resistors from the odd-mode
match), and the N = 2 to 7 solutions on ideal TLIN lines to |S| < 1e-9 at every zero. Above three sections the
bisection has more than one unknown, so `WilkinsonPlan.ChebyshevSections` solves the same two conditions for any N: the
⌊N/2⌋ free impedances by Gauss–Newton on the reflection at the Chebyshev zeros below π/2 (with the symmetry each zero is
one real condition, and having all of them makes the transformer the equal-ripple one), and the N conductances by
Newton's method. A plain start fails for four or more sections in narrow bands, where the zeros crowd together near π/2,
so both are continued from f2/f1 = 10, where they converge from evenly spaced impedances and resistors of 4, to the band
asked for in 5 % steps, each step starting from the last one's answer. N = 2 and 3 keep the bisection, so their numbers
and fingerprints stay bit for bit; the general solve gives them to eleven places. Below f2/f1 = 1.1 the odd mode's
equations are nearly dependent (seven sections lose the solution at 1.05), so four or more sections there are refused
(`device.wilkinson.sections-unsolved`). The ring is the section next to
the input; each further section is a pair of straight lines run on from the ring's output tees, parallel either side of
the gap's centre line, and every junction is a tee whose branch reaches the gap's edge. Resistors are numbered from the
outputs, as the paper numbers them: resistor 1 on R2–R3, resistor k on `R2_k`–`R3_k`.

**What they needed beyond the pattern.**

- **Per-arm planning.** The equal split plans one arm and mirrors it; an unequal split plans each arm and balances them.
- **A pin count that follows a parameter.** MWPD's symbol is variadic on its PIN count, 3 + 2·N, the way the Combiner's
  follows its N: `EditableSchematic.PortCount` reads a plain-number `N`, and `SymbolPortDefs.For` and
  `BuiltInSymbols.Primitives` answer any other count, the one-argument default included, with the five-pin divider, so
  every caller that does not know about N keeps getting what it always got. `GeneratedCellStore` checked a generated
  cell's pins against the symbol's default list, which refused the seven-pin cell; it now asks the symbol at the
  generated pin count, which a fixed symbol ignores. `InstanceNetContract` states the plan's pin count, so a short
  `.cnl` line is refused.
- **A small solver inside a plan.** The multi-section impedances and resistors have no closed form for N = 3, so
  `WilkinsonPlan.BroadbandSections` bisects and runs a 3 × 3 Newton, and above three a continued Newton of up to 7 × 7
  over about fifty band steps. It is still pure and well under a millisecond, fast enough for the readout.
- **The ground pour counts the part.** `GroundPourPlanner` covered only the line generators, so a divider beyond its
  lines (the second divider of a tree) was left off the plane.

**Why one part with `N` rather than a separate kind per section count.** Separate kinds keep a fixed pin list each, but
cost every registration row in §4 twice more and two more palette tiles for one topology. The variadic pins are a few
lines in three places that already handle the Combiner, the pin-contract fix applies to any generator, and the
catalogue and the `.cnl` contract keep one token. The cost: `N` cannot be an expression (an expression is the five-pin
divider in the symbol), and the catalogue states the one-section terminals, with the terminals note saying how `N` adds
pairs.

**N-way: not built, on purpose.** Wilkinson's N-way divider joins N resistors at one star point. Counting the board's
edge as a node (every output's line must reach its port), the input, the star point and the edge each connect to every
output: for three or more outputs that contains K3,3, which has no planar drawing, so any layout needs a crossing (air
bridge, second layer, or a resistor over a line). The two-way case is K3,2 and planar. The practical answer is a tree of
two-way dividers (the example's `FourWay` cell is three MWPDs) and, for three equal ways, an unequal MWPD with K² = 2
followed by an equal one.

**EM.** The example's dividers run on a coarse recipe: Planar with the edge mesh and the local grid off, EMerge and
Palace on their Draft presets with no mesh refinement, eleven log-spaced points from F/2 to 2F. It holds |S21| to the
model within 0.04 dB at F. The 3D isolation null is shallow and low mostly because of the mesh: at twice the tetrahedra
both nulls move up towards F and deepen, still short of the model's. The unequal split's 0.2 mm arm needs Planar at 2
cells across a conductor, and its 3D runs send port 2 0.5 to 0.9 dB too much, which EMerge's Standard preset moves by
only 0.09 dB; the cause is open. The studies are in `src/Design/RESOLVED.md`.

### 3.2 MBLC and MRRC, the branch-line and rat-race hybrids

Both are plans of the shared sections and nothing else, so they stamp through `MicrostripPlanModel` and draw through
`PassivePlanPCells.Draw` with no model or drawing code of their own: `BranchLinePlan` and `RatRacePlan` are the whole of
each topology, and the PCell generators are three-line wrappers.

**MBLC, the 3 dB branch-line (90°) hybrid**, one to four sections. Pins `1`–`2` and `4`–`3` are the two through lines;
driven at 1, 2 is through, 3 coupled and 4 isolated. Sections: an MTEE at each junction (four, or six for two sections),
a `PlanLine` for each series and shunt arm, and a `Z0` `PlanLine` feed to each pin, in line with the through line. One
section: series arms Z0/√2, shunt arms Z0. Two sections: series arms Z0 and shunt arms (1 + √2)·Z0, √2·Z0, (1 + √2)·Z0.
The synthesis method is Levy and Lind's and Muraguchi, Yukitake and Naito's (§7); these values come from its even/odd
conditions, in normalised admittances (match and isolation b = 2at²/(1 + a²), 3 dB b/t² = 1/√2, with t = 1), and the
circuit model checks them (`HybridSParamTests`: matched, isolated and 3 dB at F). Every arm is λg/4 at F between the
reference planes of the tees it joins.

Three and four sections keep the series arms at Z0, as two do, and solve the shunt arms from the same conditions
(`BranchLinePlan.ShuntAdmittances`). At F each half is a chain of quarter waves with an eighth-wave stub of j·y at every
junction; its A = D, it is matched when B = C, and the split is 3 dB in quadrature when |B| = 1/√2. Three sections
(y1, y2, y2, y1) have a closed form: B = j(y2² − 1) gives y2 = √(1 − 1/√2), and B = C then y1 = √2·y2·(√(1 + 1/√2) − 1),
shunt arms of 4.26·Z0 and 1.85·Z0. Four (y1, y2, y3, y2, y1) solve both conditions in closed form given y3 —
y2 = (1 − √(1 − y3/√2))/y3 and a quadratic in 1 − y1·y2 — and y3 is set where the even half's reflection is also flat at
F (ρ = Γ/(jT), real on the real axis, with ρ' = 0), by bisection on a central difference: shunt arms of 7.40·Z0, 2.55·Z0
and 1.99·Z0. A maximally flat design that frees the series arms as well (computed for comparison, not built) needs
higher outer arms still, 5.3·Z0 and 10.6·Z0 for three and four sections, for a few per cent more band, so the series arms
stay at Z0. Both keep port 3 a quarter period behind port 2.

The outer arms are the cost. 213 Ω in a 50 Ω system is 1.3 µm wide on 20 mil RO4350B, which the line model accepts
and no board draws, and its conductor loss takes 1 dB of the split; on 60 mil PTFE it is 70 µm, and there the
three-section coupler is matched and isolated to −43 dB at F. Four sections' 370 Ω is outside the line model and
refused by name; the tests take a 35 Ω system on the PTFE board, 259 Ω and 11 µm.

**MRRC, the rat-race (180°) hybrid.** Pin `1` is Σ, `4` is Δ, `2` and `3` the outputs. Sections: four MTEEs on a ring
of √2·Z0, `PlanLine` runs between them and two 180° `PlanCurve`s; each pin is the tee's branch, one W0 long. The pins
sit in ring order 2, 1, 3, 4, spaced λg/4, λg/4, λg/4 and 3λg/4 between reference planes.

| Parameter | Part | Stored | Meaning |
|---|---|---|---|
| `Z0` | both | yes, Ω | Port impedance; the arms' impedances follow from it. |
| `F` | both | yes, Hz | Centre frequency: every arm or spacing is λg/4 (or 3λg/4) here. |
| `N` | MBLC | yes | Sections, 1 to 4. |
| `Corner` | MRRC | yes | `Curve`, `Miter` or `Square`, as MWPD's (§3.4). |
| `Meander`, `Form`, `Coupling` | MRRC | yes | The meandered ring (§3.12) and the coupled-line form (§3.13). |
| `Realization`, `Gap` | both | yes | The lumped hybrid and its series sites' span, which a `Footprint` sets (§3.7, §3.14). |
| `SignalLayer`, `GroundReference` | both | yes | As for MWPD. |
| W and L of each arm; the ring's width, λg/4 and bend radius | — | readout | `BranchLinePlan.Build`, `RatRacePlan.Build`. |

**What the hybrids needed beyond the shared pieces, and why.**

- **`PlanLine`, a straight MLIN section.** A branch-line's arms and feeds are straight lines between junctions, and so
  are the rat-race's runs. It is one record in `PassivePlan.cs`, one case in `MicrostripPlanModel.Build` (the MLIN model)
  and one in `PassivePlanPCells.Draw` (`MlinPCell`), the cost §4 states for a new section kind.
- **A stub in each tee's branch.** MTEE simulates a tee whose branch ends at the through line's edge as a straight line
  with a pin on it, with no junction. Each branch-line tee therefore carries one W0 of its shunt arm, and the arm's
  `PlanLine` starts there. `BranchLinePlan.Layout` takes the dimensions directly, stub included, so the one-section plan
  on the `C2-branch-line` fixture's numbers with no stub is that hand-drawn network to 1e-9.
- **One span for the shunt arms.** Both through lines are straight, so a two-section coupler's three shunt arms share one
  span although their εeff differ; each takes the mean of their quarter waves (about ±1.5 % on 20 mil RO4350B).
- **A ring of quarter turns.** A section's pose turns only in quarters, so the rat-race's ports cannot sit 60° apart on a
  circle. The ring is two straight runs and two half-turns, three tees on one run and one on the other; closing it fixes
  the half-turns, π·(R − 0.2·W) = λg/4 − W0.
- **Two shared fixes.** `InstanceNetContract` now states a planned passive's net count (its plan's pins), which MWPD also
  lacked. The ground pour counts the planned passives' generators: without them it covered only the lines placed beside
  the part, which left the rat-race's half-turns off the plane.

Refusals: `device.branchline.*` (a non-positive spec, `N` other than 1 to 4, an unreachable width, an arm too short for
its tees' stubs) and `device.ratrace.*` (a non-positive spec, an unreachable width, a ring too small for F). Tests:
`HybridPlanTests` (closed forms, reference planes, every plan node one point, refusals), `HybridSParamTests` (each part
equals its sections wired by hand to 1e-9; the C2 fixture; the split, match, isolation and phase at F; DC), the
`F9-branch-line-hybrid` and `F10-rat-race-hybrid` schematic-to-layout fixtures, and an LVS clean run plus one spec
mismatch for each. The generators' versions follow MTEE's, MLIN's and MCURVE's, as MWPD's do.

**EM.** Palace refines the hybrids' mesh twice (`AdaptiveMaxIterations` 2): on the Draft mesh alone it read the
branch-line's |S21| 1.2 dB low. Refined, the 3D solvers still read the branch-line's through port 0.33 to 0.40 dB below
the model, and a series reactance per port in the model, standing in for the 3D lumped sheets, moves the split the
other way; the cause is open.

For the maintainer: the names MBLC and MRRC (microstrip branch-line and rat-race coupler) are circuitRF's own.

### 3.3 MCLC, MIDC and MCBL, the coupled-line parts

The coupled-line coupler (MCLC), the four-finger interdigitated coupler (MIDC) and the coupled-line balun (MCBL) are
three more plans on the same pieces; MCLC's and MIDC's options are §3.10, and MCBL's lumped lattice is §3.14. What they
added to the shared structure, and why:

- **One more section kind.** `PlanCoupledLine` is `W`, `S`, `L` and a finger count. With two fingers it is an MCLIN,
  nodes in MCLIN's own order; with more, alternate strips are the two conductors of an interdigitated section, nodes
  listed strip by strip. It is one case in `MicrostripPlanModel.Build` and one in `PassivePlanPCells.Draw` (an MCLIN
  through `CoupledLinePCells`, each finger through `MlinPCell`); the balun's joining line is the hybrids' `PlanLine`. So
  the three parts wrote no stamping and no drawing code of their own.
- **One shared synthesis.** `CoupledLineSynthesis` turns a coupling and Z0 into Ze and Zo (Ze·Zo = Z0²), and Ze, Zo and
  F into `W` and `S` by inverting MCLIN's own Kirschning–Jansen modes at F — two nested bisections over the model's
  published range, so a pair outside it is a coded refusal rather than an extrapolation. The length is λg/4 in the mean
  of the two modes' εeff. All three plans call it; they differ only in which Ze and Zo they ask for: the coupler's from
  its coupling, the interdigitated coupler's adjacent pair from Ou's equations, the balun's from its match condition.
- **DC by copper island.** The Wilkinson's pins are one piece of copper; a coupler's two strips are not. The model now
  joins each section's strip ends and declares a tree of DC shorts per island, so a coupler passes DC along each strip
  and not across.

| Part | Stored | Derived (readout) | Pins |
|---|---|---|---|
| MCLC | `Coupling` dB (10), `Z0`, `F` | `W`, `S`, `L`, modal εeff, Ze, Zo | 1 in, 2 through, 3 coupled, 4 isolated |
| MIDC | `Coupling` dB (4), `Z0`, `F` | finger `W`, `S`, `L`; the pair's and the coupler's Ze, Zo | 1-4 as MCLC; `J1`-`J4` jumper landings |
| MCBL | `Z0`, `ZL` per output (200), `F`, `Gap` | `W`, `S`, `L` per section, Ze, Zo | 1 in, 2 and 3 out, `G2`, `G3` to ground |

**What the topologies needed beyond the shared pieces, and why.**

- **Finger jumpers on pins (MIDC).** The inner fingers are separate copper: on a board they are joined across the
  finger between by bond wires, which are parts with their own model, assembly and LVS. So the inner fingers' ends are
  pins `J1`-`J4`, and a jumper goes from pin k to Jk, as the Wilkinson's resistor goes on R2-R3. The model then has to
  give those pins something to stand on: Ou's equations describe the coupler as two conductors, so each finger stamps
  its own share of each mode's admittance (an outer finger the adjacent pair's own, an inner one its screened share),
  paired with its mirror finger in the other conductor. With ideal jumpers the shares add to Ou's pair to 1e-9; a real
  jumper carries its finger's current, and a missing one leaves a solvable, weaker coupler.
- **Grounds on pins (MCBL).** The coupled strips' outer ends go to ground through vias, which LVS, the BOM and EM must
  see, so they are pins `G2` and `G3` for an ordinary VIAGND each. Update Layout places each via beside its pin.
- **A layout choice the specs do not decide (MCBL's `Gap`).** The two sections are joined by a line, and the outputs face
  each other across it; its length is stored, like the Wilkinson's `Gap`, and the plan models it.
- **Kron order.** The balun's open end has a near-zero self admittance at F (a quarter-wave null), and the block
  eliminates without pivoting, so the plan numbers it to be eliminated last.

**What the board builds** (20 mil RO4350B, 2.4 GHz, a 75-100 µm gap rule). MCLC: 10 dB needs 115 µm, 8 dB 65 µm.
MIDC: 3 dB needs 138 µm fingers 69 µm apart, too tight; 4 dB needs 105 µm, so the part opens there. MCBL: 50 Ω on each
output needs −4.8 dB sections, under the model's S/h = 0.1, and is refused; the match fixes 1/Zo − 1/Ze =
√(2/(ZL·Z0)) whatever the impedance level, and 200 Ω on each output (−9.5 dB) needs 102 µm.

**Limits.** In microstrip the odd mode outruns the even mode: the coupler's directivity is about 11 dB at 10 dB coupling
(under 5 dB at 20 dB), and the balun's outputs are about 16° short of 180° (exactly 180° as TEM pairs). Ou's equations are
TEM, nearest-neighbour, with the pair's εeff. Ideal `Short` jumpers close a loop of DC shorts with the fingers, which the
DC solve cannot take (two ideal lines in parallel are the same case); a jumper with any resistance solves.

**EM.** The example's coupler and balun run on the same three solvers as the Wilkinson, but not on its coarse recipe: a
0.1 mm gap needs Planar's edge mesh (−10.72 dB coupling against the model's −10.49; −11.96 with it off) and refined 3D
meshes (EMerge Standard with three adaptive passes, Palace Draft with three refinement passes, both still about 1 dB
stronger than the model; their Draft presets read 3 to 5 dB too strong). Planar refuses the balun: its two ground vias
are 0.71 λ apart at the band top, past the via kernel's validated 0.1 λ. MIDC has no example cell yet: Planar cannot
cross a finger with a jumper, and the 3D view needs its bond wires drawn by hand.

### 3.4 Corners: MWPD and MRRC as rectangles

`Corner` = `Miter` or `Square` replaces each 180° MCURVE of a ring with two 90° `PlanBend`s and a straight `PlanLine`
between them: an MMITER at its own default chamfer (the Douville-James optimum for W/h, capped where its table ends) or
an MBEND with no chamfer. Every spacing still counts every piece. A corner's electrical length is its insertion phase
at F between two lines of the arm's impedance, from the corner's own model stamped as a one-section plan
(`PlanSection.LineLength`), as a length of that line; the straight runs are shortened by it, so the plan stays a pure
function of the specs and the substrate. MWPD: the input tee's line, 2·rise + across and two corners make λg/4. The
rectangle keeps the curved ring's height, the upper run across at the half-turn's top (from the curved plan of the
same specs), because the plan models no coupling between the arms: a rectangle as low as the tees allow would run
the two λg/4 arms side by side, about Gap + 2·W0 apart, where the curved ring keeps them a diameter apart. The run across
takes what is left, about (π − 2)·R less the corners; the arm needing more line rises and falls by half the
difference on top, so the gap stays on the input's axis for any K. MRRC: each end's two corners and side make λg/4 − W0. Every K and N has this geometry, so no
combination is refused; a ring with no straight run left is `ring-too-small`. A corner's pins are where its generator
puts them (`PlanBend.Arm`, rounded to 1 nm as both generators round), so pieces meet to the unit.

At `Curve` both plans are unchanged bit for bit (`WilkinsonPlanTests.TheVariants_AtCurvedCorners_AreUnchangedBitForBit`,
`HybridPlanTests.TheRatRace_AtCurvedCorners_IsUnchangedBitForBit`, taken before the corners existed). `Corner` is a name,
as a filter's `Response` is: the elaborator keeps it as text, Update Layout hands it to the generator as text, and LVS
compares it as a string (a mismatch is one `lvs.property.mismatch`). On the example board at 2.4 GHz a mitred corner
stands for 0.567 mm of the 70.7 Ω arm; with it taken out, the mitred divider's |S11| and |S23| at F are −52 and −36 dB
(curved: −48, −36; square corners, whose own reflection limits the match: −29, −34), and left in they would be −30
and −26 dB. Tests: the cornered plans
against their quarter waves and joined (`WilkinsonPlanTests`, `HybridPlanTests`), each equal to its MMITER, MBEND, MLIN
and MTEE sections wired by hand to 1e-9 and divided, summed and isolated at F (`WilkinsonSParamTests`,
`HybridSParamTests`), and `testdata/schematic-to-layout/F8d-wilkinson-mitred` through Update Layout and LVS.

### 3.5 Radial stub (MRADIAL), an element and a section

The ladder filters' radial and butterfly stubs and a bias tee's RF ground need a stub circuitRF did not have, so MRADIAL is
a new element rather than a plan: a sector of angle α whose narrow end is the feed's width `W`, open at `Ro` from its
apex, on one pin, the shunt node; `Sides` = 2 is a butterfly, two sectors back to back on that node. It is registered as
MGAP is (factory, net contract, registry, symbol, `MRadialPCell`, LVS kind, ground pour), and `PlanRadialStub` is a
section kind with one case in `MicrostripPlanModel.Build` (the element's model) and one in `PassivePlanPCells.Draw` (its
generator), so a plan can hang it on a tee's branch.

**The method.** Between the sector and the plane the dominant wave is cylindrical, and per unit radius the line's
series impedance is jωμh/(α·r) and its shunt admittance jωε·α·r/h. Open at the arc, the input impedance at the
narrow end's radius r_i = W/(2·sin(α/2)) is March's closed form,
Z = j·(η·h/(α·r_i))·[J₀(k·r_i)·Y₁(k·r_o) − Y₀(k·r_i)·J₁(k·r_o)] / [J₁(k·r_i)·Y₁(k·r_o) − Y₁(k·r_i)·J₁(k·r_o)], which
for a thin sector far from its apex is an open stub's −j·Z·cot(k·L). Fringing enters as an effective permittivity, MLIN's
(dispersion included) for a line as wide as the chord at the mean radius, (r_i + r_o)·sin(α/2), as March takes it, and
an effective radius, the arc moved out by that line's open-end length (Kirschning, Jansen and Koster). Loss is cheap: the
radial line's conductor loss per unit length and its loss tangent do not depend on r, so they are constant fractions δc,
δd of the series and shunt terms, and the equation keeps its Bessel form with k = β·√((1 − jδc)(1 − jδd)) and the level
scaled by √((1 − jδc)/(1 − jδd)); δc and δd are the equivalent line's own attenuations over β/2. The Bessel functions
are the Planar MoM engine's complex-argument ones, moved to RfCore so Core reaches the same code.

**Its limits.** One radial wave: a feed at the middle excites the sector's next symmetric mode once the arc is about a
guided wavelength, and the instance says so. MLIN's range is reported for the equivalent line. The impedance level is
the sector's arc width, as March's is, with no fringing along the straight edges: on 20 mil RO4350B at W = 1.1 mm,
Ro = 8 mm and 60° the equivalent line's own impedance is about a fifth below that level at the mean radius. That sets
the stub's slope near resonance rather than where it falls. The feed junction is not modelled, and a butterfly's two
sectors do not see each other.

**Tests.** No numerical example of either paper is reproduced here; the closed form is held instead to its own
equations, integrated by Runge-Kutta with loss, to 1e-7. The shunt stub's |S21| minimum falls at the closed form's zero
(3.86 GHz on the board above, two thirds of a straight quarter wave past the narrow end); a butterfly is two stubs to
1e-9; a `PlanRadialStub` on a `PlanTee` is MTEE and MRADIAL wired by hand to 1e-9 (`RadialStubTests`). The drawn
outline's flattened area is the sector less the triangle behind its narrow end, and a plan's stub lands edge to edge on
the tee's branch (`MRadialPCellTests`, which also places the defaults on the GaAs die). `F14-radial-stub` runs a sector
and a butterfly through Update Layout and LVS, and an `Angle` changed on the schematic is one `lvs.property.mismatch`.

**Possible enhancements.**

1. **The straight edges' fringing as an apex shift.** A wide strip's fringing widens it by about a constant, so moving
   the apex back by (W_eff − W_eq)/α, with W_eff the equivalent line's planar-waveguide width, carries it in the same
   Bessel form. Why: the level sets the stub's admittance slope, which is a stub filter's bandwidth, and it reads about
   20 % high on the board above.
2. **The planar-circuit model as a reference.** Giannini, Sorrentino and Vrba's mode expansion carries the sector's
   higher modes and its edges. Why: it would check wide angles and long arcs, where the single-mode closed form warns,
   without an EM run.
3. **An EM cell.** A coarse Planar MoM run of `F14-radial-stub`'s stubs. Why: the closed form is checked against its own
   equations and the layout against LVS, but not yet against a field solve.
4. **Grips for `Ro` and `Angle`.** Why: the other microstrip cells have them, and tuning a stub by dragging its arc is
   the usual gesture; the cell draws none yet.

### 3.6 The N-line coupled section (`PlanCoupledStrips`, MCLINN)

A strip of an interdigital or combline filter, or of any array of coupled lines, couples to both neighbours at once and
more weakly to the strips beyond them. A cascade of two-line MCLIN sections cannot say that, and Ou's equations
(MIDC) keep only neighbours. The N-line section is the one piece that does: N strips, each of its own width `W[k]`,
with a gap of its own `S[k]` below each but the last, all of length `L`, on the part's substrate.

**The method** (Tripathi and Lee, [10.1109/22.20041](https://doi.org/10.1109/22.20041); Paul,
[10.1109/9780470547212](https://doi.org/10.1109/9780470547212)). `MicrostripMultiLineModel` builds the cross-section as
MLIN's: the strips at H to H + T over a ground plane, the substrate below them, air above. `QuasiStaticSolver2D`, which
the broadside pairs already use, solves it twice: with the dielectric (the Maxwell C) and without it (C₀), and
L = μ₀ε₀·C₀⁻¹. Loss: R is MLIN's Wheeler form per strip, R_kk = 2·Rs·Kr/W_k, which gives a symmetric pair's modes
exactly MCLIN's conductor loss; G = ω·tanδ·εr/(εr − 1)·(C − C₀), MLIN's filling-factor form in matrix form (exactly MLIN's
per mode, and ω·tanδ·C in a homogeneous dielectric). The 2N-port is the modal one. The lossless modes of L·C give Tv and
Ti, each mode is an ordinary line of Zc = √(Zm/Ym) and γ = √(Zm·Ym), and the short-circuit admittance is
Σ_m Ti[:,m]·y_m·Ti[:,m]ᵀ/e_m, with y_m the mode's coth and csch terms (`CLineModel.Modal`, shared with CLIN's).

**One copy of the modal math.** The MoM quasi-static kernel already had it (`ModalDecomposition`, `RlgcToSparams`),
in Engine, which Core cannot reference. It moved to RfCore as `MulticonductorLine`: the lossless eigenproblem and its
ordering, the `Ti` normalisation, the per-frequency modal Z and Y with their coupling residual, and the block sum, which
gives the open-circuit Z over Tv and the short-circuit Y over Ti. Engine's classes keep their public shape and call it,
and the kernel's tests pass unchanged.

**Solved once per geometry.** The solve runs at the first stamp, not per frequency, and is cached process-wide by the
exact widths, gaps and substrate, as `BroadsideCoupledPair` caches its pairs. It takes about half a second in the debug
build for three strips on a board.

**Its limits, and what it says.** It is quasi-static, so there is no dispersion: each mode keeps its static εeff and
Zc at every frequency. Past a cross-section of a tenth of the wavelength in the dielectric, the instance says so
(`BroadsideCoupledPair.ReportQuasiStatic`, the broadside pairs' check, now shared). The solver's stated accuracy holds:
C within about 0.5 % for strips with thickness, Z up to about 1.2 % low for zero-thickness ones, which it also says.
Loss rides perturbatively on the lossless modes (Route A, with its residual), and the per-strip R leaves out current
crowding between close strips. The solver's grid is not mirror-exact, so a symmetric set of strips is symmetric to about
1e-3 in its modes and its S-parameters. Against MCLIN on 20 mil RO4350B at 1 GHz, with W = 1.1 mm and S = 0.2 and
0.5 mm, Ze and Zo agree within 0.4 % and 1.2 %, the modal εeff within 0.4 %, and a 45 mm pair's S-parameters within 0.008
(`MicrostripMultiLineTests`).

**As a plan section.** `PlanCoupledStrips` carries `W` and `S` as lists; its nodes are `PlanCoupledLine`'s, each strip's
near end and then its far end, top strip first. The model's pins are every near end and then every far end, so strip
k's nodes 2k − 1 and 2k are its pins k and N + k (`ModelNodes`). `MicrostripPlanModel` stamps it through the N-line model
and counts each strip as its own copper island; `PassivePlanPCells.Draw` draws one MLIN per strip, strip k's centre
below strip k − 1's by their half widths and the gap between them, which for equal strips is exactly the old
k·(W + S). `PlanCoupledLine` is unchanged: two fingers are MCLIN and an even set is Ou's interdigitated section, so the
parts built on it stamp and draw bit for bit as before. A plan asks for the N-line model by placing a `PlanCoupledStrips`,
for any N and any widths, two strips included.

**As a part, MCLINN.** The same model is a built-in element: N (3), W, S, L, with `W[k]` and `S[k]` rows for a strip or a
gap of its own, as the Combiner's `IL[k]` are. Its 2N pins follow N (`EditableSchematic.PortCount`,
`SymbolPortDefs.For`, `BuiltInSymbols.Primitives`, `InstanceNetContract`'s `N` rule), the near ends down the left and
the far ends down the right. Its layout cell is a one-section plan through the same drawer, and LVS compares its
parameters, the indexed ones included (`F15-coupled-lines`: a changed `W[2]` is one `lvs.property.mismatch`). Tests:
`MicrostripMultiLineTests` (MCLIN at N = 2; three equal strips reciprocal, end-to-end and mirror symmetric, passive, with
the odd, even and middle modes; a section with an internal node equal to MCLINN and MLIN wired by hand to 1e-9),
`CoupledStripsPartTests` (registration, pins, artwork, the cross-section on the RFIC stack).

**Which parts use it.** MCLINN; MDLY's meander with `Coupled` (§3.12); MCRC with `Coupling = Full` (§3.15); and the
coupled array, MCLA (§3.17): interdigital, combline and pseudo-interdigital filters. It is also what MIDC's
non-adjacent fingers and MWPD's side-by-side section pairs need (§5, §6); neither uses it yet, which keeps them as
they were.

**Possible enhancements.**

1. **Dispersion.** A per-mode frequency correction, or a full-wave cross-section solve, would track the modes' εeff as
   it rises with f·h. Why: a long resonator's quasi-static phase runs a few percent fast at the top of a board's range;
   it is part of the 0.5 % by which MCRC's `Full` sits above `Pairs` on Cohn's hairpin (§3.15), and of the 1.26° a
   coupled MDLY meander keeps with its legs far apart (§3.12).
2. **Loss from the solved field.** The solver already returns ∮σ² over every conductor, and the broadside pairs' loss is
   built on it. The full R matrix from it would count the current crowding on facing edges. Why: the per-strip Wheeler
   R misses that crowding, and it matters most in narrow-gap filters.
3. **Coupled open ends.** The open-end Δl generalised to N strips, from the solved cross-section. Why: an array's strip
   ends (an interdigital array's open ends, a combline's loaded ends, §3.17) sit beside their neighbours', and the
   single-strip Δl misses the mutual fringing that sets the resonators' frequency to about a percent.
4. **A "+" for `W[k]` and `S[k]`.** An indexed group in the Properties editor (`UserParamTemplate`). Why: the rows are
   typed by hand today, as the Combiner's are, and the group would add a strip's width and gap in one click.
5. **A mirror-symmetric grid.** Grading the solver's grid out from the cross-section's centre. Why: a symmetric set of
   strips would then be symmetric to round-off, so that a test, or an even/odd readout, could ask for exact symmetry.

### 3.7 Sites, and an optional `Footprint`

**The rule.** A lumped element of a planned passive is a *site*: a pin pair (series) or a pin to ground (shunt),
filled by an ordinary part. On a board that part is an SMT R, L or C; on a die a TFR, MIMCAP or SPIRAL; a ground is a
VIAGND, a crossover a bond wire or an AIRBRIDGE. The parts already worked this way by hand (MWPD's R2/R3, MIDC's J1-J4,
MCBL's G2/G3); a plan now says so. `PassivePlan.Sites` lists each `PlanSite`: its role (R, L, C, via, jumper, or the load the
part drives), its pins, series or shunt, the span between the pins where the plan sets it, and the value the design wants
there. Sites are metadata, not copper: no section reads them, so every existing plan is unchanged bit for bit (the
fingerprints in `WilkinsonPlanTests` and `HybridPlanTests` still pass). What each part declares:

| Part | Sites |
|---|---|
| MWPD | an R site per resistor, R2-R3 and R2_k-R3_k, `Gap` apart, of that resistor's value (2·Z0, Z0·(K + 1/K), or Cohn's) |
| MIDC | a jumper from each pin k to Jk, two finger pitches, 2·(W + S), across |
| MCBL | a via on G2 and on G3; the balanced load across 2-3, `Gap` apart, of 2·ZL |
| MLAD | a via on each shorted stub's G pin, and each `site` of its list, a series one `Gap` apart (§3.16) |
| MCLA | a via on each shorted end, and a C site of the strip's `C[k]` on each loaded end, on its `E` pins (§3.17) |
| the lumped realisations, MRPAD | every L, C and R of the network, the series ones `Gap` apart (§3.14) |

The Properties readout lists them under the part's numbers. MGPD's grounded resistors, the coupled-line rat-race's
grounds and MCLC's compensation capacitors and tandem jumpers are pins with no site declared: a user places their
parts by hand.

**`Footprint`.** `Gap` stays a length and stays the default. The parts whose site span is that parameter (MWPD, MCBL,
MLAD, MRPAD, and MBLC and MRRC for their lumped sites) also take an optional `Footprint` in the R/C parts' own spelling,
`smt:<case>[@density]` or a cell path, chosen with the R/C parts' own picker (two-pad lands only). When it is set the
site span is that land's: where a line meets each pad's outer edge (`PadJoint`), so for a built-in land its outer span
as `ChipLandPatternGenerator` draws it, IPC's Z (1.35 mm for an 0402 at N, the default `Gap`), and for a cell path the
distance between its two pins' joints. A footprint that does not resolve
leaves `Gap` and says why. Those parts are `MicrostripSubstrateInjection.SetsSiteSpan`; `HasSiteFootprint` holds
them and MCLA, whose `Footprint` only chooses its capacitors' land, since its sites are shunt and have no span (§3.17).

**Where it is resolved, and why there.** In the Design layer, at the seam where the substrate is injected
(`MicrostripSubstrateInjection.SiteSpanMeters`, `ApplySiteFootprint`), so every Core plan still takes a plain length.
Every consumer of `Gap` passes through it:

- the schematic's extraction (`NetExtractor`): the run, `circuitrf netlist`, and LVS's schematic side, which reads the
  extracted netlist's values;
- a hand-written `.cnl` (`CnlTechnologyBinding`), against the netlist's own folder and technology;
- Update Layout's PCell parameters (`SchematicLayoutPlanner.ResolveComponentLayout`), so the generated cell, its stored
  parameters and LVS's layout side carry the span;
- EM, which solves that layout's copper.

`Footprint` is consumed there, as a layer choice is: the line carries the span as `Gap`, so a netlist written from a
schematic runs the same from any folder and is not resolved twice. Moving `SmtCaseTable` down to Core was the other route;
it was not needed, since the seam reaches all four, and a cell path needs the file system, which Core never touches.

**Misfit.** The part on a site must have the passive's footprint when one is set. The geometry is Update Layout's existing
bridge report (`ChainPlacer.BridgeFit`): an 0402 on a divider stating `smt:0603` is centred between the ring's ends, an
0603's 2.4 mm apart, and reported as a part bridging them whose pads span 1.35 mm. LVS adds one property check on the drawing,
`lvs.property.site-footprint`: a part on a series site of a passive that states a `Footprint`, with another footprint or
none, is one error naming the passive, the site and both footprints.

**Place Site Parts** (the schematic context menu and a button under the readout). `PassiveSites` reads each passive's
plan from its elaborated model, so a site's value is the run's, finds each site's nets and the parts already across them,
and `PlaceParts` adds a part on each empty one: a resistor, inductor or capacitor of the site's value, with the passive's
`Footprint`, else a built-in land whose span is the site's (an 0402 for MWPD's default `Gap`), else the technology's R/C
default; a VIAGND on a via site. A series part whose pins are a part's span apart in line, with no other pin between,
lands on them as a resistor dropped on MWPD's R2-R3 does; otherwise it stands beside them, outward, with a wire to each.
A shunt part stands on its pin, pointing away from the passive. Jumpers and the load are left, each with a note. The
whole is one undo step (`PlaceSitePartsCommand`). Tests: `PlanSiteTests` (each plan's sites), `PassiveSiteTests` (the
span, the extraction and a `.cnl`, the F8 divider with `smt:0603` through Update Layout and LVS, the misfit, Place Site
Parts on MWPD and MCBL with undo, the readout).

### 3.8 The route helper

`PlanRoute.Build` lays a run of width W that is θ long at F from a start pose, as existing sections, for parts that need
a line folded to fit (a compact rat-race, a phase shifter's reference line, a meander part):

- `Straight`: one `PlanLine`, the same record a plan would write by hand;
- `Corner`: two equal legs and one 90° corner of the given `PlanCorner` (an MCURVE of `Radius`, 3W when none is given; an
  MMITER at its Douville-James chamfer; an MBEND);
- `Meander`: k + 1 equal parallel legs joined by k turns back, stacked `Pitch` apart towards `Side`, each turn the other
  way, so an odd k ends heading back; a turn is a half-turn MCURVE of radius Pitch/2, or two corners and the line across.

It returns the sections, the next free plan node, the end pose and the copper's extent (centre lines widened by W/2).
**The length holds θ through the corners**: the legs share what is left of θ at F after each corner's own insertion
phase at F, as a length of the line (`PlanSection.LineLength`, the cornered rings' rule, now on every two-pin section).
Lengths follow the line's causal phase at F, MLIN's `PhaseRadPerM` (its dispersive β plus the phase its loss comes with),
through the one helper `PlanarLineAngle.LengthMeters(MicrostripLineParameters, θ)` that the route, MDLY, MSPS's reference
line, the ring dividers' quarter waves, the tandem's leads and the inductive compensation all size by. Every dimension is
on the 2 nm grid. **Close turns**: legs under 3W apart edge to edge are a
warning, `device.route.runs-coupled`, since they are stamped as separate lines. Built `coupled`, a meander's legs are
one `PlanCoupledStrips` instead (§3.12), and the warning is not given. A plan passes a route's warnings on in
`PassivePlan.Warnings`, which `MicrostripPlanModel` reports with its sections' own. Refusals:
`device.route.spec-not-positive`, `device.route.pitch-too-small`, `device.route.too-short`. Tests (`PlanRouteTests`,
`PassiveSiteTests`): θ = 90° meanders and corners of every corner kind hold S21 at −90° within 0.5° in the plan model,
on a board and on a GaAs die; every node is one point; a straight run is one `PlanLine`, field for field; the drawn
copper's ends and extent are the route's.

### 3.9 MGPD, MBPD and MTPD: the Gysel, Bagley polygon and tee dividers

Three more dividers, each a plan of the shared sections and nothing else, so they stamp through `MicrostripPlanModel` and
draw through `PassivePlanPCells.Draw` with no model or drawing code of their own.

| Part | Stored | Derived (readout) | Pins |
|---|---|---|---|
| MGPD | `Z0`, `F`, `Corner` | the three lines' W and λg/4, the ring's turns, R = Z0 | 1 in, 2 and 3 out, `R2` and `R3` the isolation nodes |
| MBPD | `Z0`, `F`, `N` (odd, 3 to 9), `Corner` | the input arms' and sides' W and λg/4, the ring's turns | 1 in, 2 … N + 1 out, the count following `N` |
| MTPD | `Z0`, `F`, `K` | each transformer's W and λg/4 | 1 in, 2 and 3 out |

**MGPD, the Gysel divider** (Gysel 1975). The ring runs 1, 2, R2, R3, 3: quarter waves of √2·Z0 from the input to each
output, quarter waves of Z2 from each output to an isolation node, and a half wave of Z3 between the nodes, each node to
ground through an ordinary resistor on its pin. The numbers come from the even/odd analysis about the line through 1 and
the half wave's middle. Even: the middle is an open, so each isolation node, a quarter wave away, is a short and its
resistor carries nothing, and the isolation arm, a quarter wave further, is an open at the output; the output sees its
input arm alone, which matches 2·Z0 to Z0 at √2·Z0. Odd: 1 and the middle are grounds, the input arm and the half line
are shorted quarter waves, opens at the output and at the node, and the output sees Z2²/R, Z0 when R = Z2²/Z0. Z2 is
free; Z0 makes R = Z0, and makes the Z0 line each resistor lands on matched by it. Z3 does not enter at F; on ideal
lines a lower one widens the band (|S11|, |S22| and |S23| under −20 dB over ±9 % of F with Z0, ±11 % with Z0/√2, ±12 %
with Z0/2), and the plan takes Z0/√2, whose width stays within about twice the port line's. On the example board the
divider is matched and isolated to −50 dB at F and under −20 dB from 2.11 to 2.65 GHz, with any `Corner`.

**MBPD, the Bagley polygon** (Sakagami et al. 2007; Bagley's own design is unpublished). The outputs are the corners of a
polygon of half-wave sides of Z0; the input feeds the middle of the closing side, a quarter wave from the first and last
corners. A half wave repeats its voltage inverted, so every corner has one amplitude and neighbours are opposite, and N
must be odd for the two ways round to agree. Equal voltages into equal loads divide the power equally; the corners'
currents sum to N·V/(2·Z0) at the first and last corners, which a quarter wave of Z_a turns into Z_a²·N/(4·Z0) at the
input, Z0 for Z_a = 2·Z0/√N. The sides' impedance does not enter at F; Z0 gives the widest input match at three ways
(±17 % on ideal lines, against ±13 % at Z0/√2 and ±15 % at √2·Z0). Only the input is matched.

**MTPD, the tee divider** (Pozar §7.2, a textbook, no DOI). One MTEE whose through arms are quarter-wave transformers of
Z0·√(1 + K²) to 2 and Z0·√(1 + K²)/K to 3, so the junction sees Z0·(1 + K²) and Z0·(1 + K²)/K² in parallel, Z0, split as
K². No isolation and only the input matched: there is no resistor.

**What they needed beyond the shared pieces, and why.**

- **One ring builder for both rings (`RacetrackRing`).** The Gysel's ring and the Bagley's polygon are both the
  rat-race's racetrack: tees on two straight runs and a turn at each end. The builder takes each run's stops (a tee with
  its branch pin, or a line), carries the shorter run's difference as a line at each of its ends, makes each turn and
  those lines the span it must have between the tees it joins, and turns on half-turns (π·(R − 0.2·W)) or on two corners
  at their own electrical length (`PlanBend.LineLength`) and a side, as MRRC's. MRRC itself is left as it is, so its
  plan stays bit for bit; it is the same geometry.
- **Where the Bagley's corners go.** For N = 2m + 1 the input and its nearest ⌊(m + 1)/2⌋ corners each side sit on the
  upper run and the rest on the lower, which leaves the runs within about a half wave of each other for every N; the side
  between the two runs goes round the turn.
- **Grounded resistors on pins (MGPD).** Each isolation node is a pin for a resistor to a ground via, as MCBL's G2/G3
  are for its vias, so LVS, the BOM and EM see each resistor; Update Layout places the resistor on its pin and the via
  beside its far pad (`F16-gysel-divider`). The two pins sit 600 apart on the symbol, so no resistor dropped there spans
  both.
- **A second variadic pin count (MBPD).** N + 1 pins, as MWPD's 3 + 2·N: `EditableSchematic.PortCount` reads a plain odd
  `N`, and `SymbolPortDefs.For` and `BuiltInSymbols.Primitives` answer any other count with the three-way divider
  (`BagleyPlan.WaysForPinCount`).

Refusals: `device.gysel.*`, `device.bagley.*` (also an even `N`, or one outside 3 to 9) and `device.teedivider.*`: a
non-positive spec, an unreachable width, a ring too small for F. Tests: `DividerPlanTests` (the closed forms; each
spacing walked round the ring between reference planes; every piece joined; refusals), `DividerSParamTests` (each part
equal to its sections wired by hand to 1e-9; at F the Gysel matched and isolated and split 3 dB in phase, the Bagley a
third to each output in alternate phase, the tee split as K²), `DividersOnMmicTests` (each plans, draws and divides on
the GaAs MMIC technology), the `F16`–`F18` schematic-to-layout fixtures and an LVS clean run plus one spec mismatch each.
The generators' versions follow MTEE's, MLIN's and MCURVE's (and MMITER's and MBEND's for the rings' corners).

For the maintainer: the names MGPD, MBPD and MTPD (microstrip Gysel, Bagley polygon and tee power divider) are
circuitRF's own.

### 3.10 MCLC's options and MIDC's fingers

Each option is a parameter of the existing part, off by default, and with every option off the plan is the single
section's to the last bit (`CouplerOptionsPlanTests.OneSection_IsThePlainCoupler_ToTheBit`). They are one at a time:
a second is `device.coupled-line-coupler.options-combined`. All of them are plans of the shared sections; two needed a
section kind and one a drawer case, each with its one model case, as §4 states.

| Parameter | Part | Default | Builds |
|---|---|---|---|
| `Sections`, `Band` | MCLC | 1, 2 | n (odd, to 9) pairs in a row, equal-ripple over `Band` |
| `Broadside` | MCLC | 0 | one BCLIN or MBCLIN pair on the signal layer and the conductor below |
| `Tandem` | MCLC | 0 | two couplers of the weaker coupling, joined around both ends; pins J1-J4 |
| `Compensation` | MCLC | `None` | `Capacitive`, `Inductive` or `Wiggly` |
| `Fingers` | MIDC | 4 | 4, 6 or 8 fingers; 2·N pins |

**Sections** (Cristal and Young). With Ze·Zo = Z0² in every section a TEM coupler is matched and isolated at every
frequency and couples the reflection of its even-mode chain z_1 … z_n between unit loads. For a symmetric chain of odd
n, Γ/T = jQ(sin θ) with Q an odd polynomial of degree n, so the optimum — the coupling rippling equally about its mean
over the band — is the odd polynomial that ripples equally about a constant on sin θ1 ≤ sin θ ≤ 1. `EqualRipple` finds
it by Remez exchange in u = sin²θ (extremes refined by Newton's method on the error's derivative), scales it until the
coupling's mean in dB is the spec, and fits the chain's (n + 1)/2 impedances to it at as many points by Newton's
method, which fixes them; Q of a chain is `ChainQ`, Im(B − C)/2 of its ABCD. The tables are this design worked; no
number is copied from them. The three-section case has a closed form (a cubic minimax, extremes at s1, √((1 + s1 +
s1²)/3) and 1), and the tests hold the solve to it to 1e-9; five sections are held to an equal ripple on a fine grid.
Each section is then `CoupledLineSynthesis`'s pair, λg/4 at its own mean εeff, the sections centred on one gap centre
line. The width steps between sections are modelled strip by strip, each as a single line's step
(`MicrostripStep`), without the coupling across the gap.

**Broadside.** One section kind, `PlanBroadsideLine`: W, O and L and the stack (`BroadsideStack`), stamped by
`StriplineBroadsideCoupledModel` on a stack with a ground above and below, `MicrostripBroadsideCoupledModel` otherwise,
and drawn by `CoupledLinePCells`' own BCLIN/MBCLIN generator on the stack's two conductors. `BroadsideSynthesis` finds
W and O whose solved modes are the asked pair, by Newton's method in (ln W, O) on the pair's own quasi-static solve,
capped so a stack that cannot give it is refused in bounded time. The stack comes from one resolver
(`SubstrateResolver.ResolveBroadsideStack`, BCLIN's pair if the stack has one, MBCLIN's otherwise, strip A on
`SignalLayer`) used by the extraction (which appends it after the microstrip substrate, so its εr is the one read),
the PCell and the readout. With no second signal layer next to the signal layer nothing is appended and the plan
refuses with `device.coupled-line-coupler.no-second-layer`; a coupling tighter than the strips reach one over the other
is `device.coupled-line.broadside-too-tight`. On a board with 2 mil between the top two layers, 3 dB is W 0.22 mm,
O 0.12 mm.

**Tandem** (Shelton, Wolfe and Van Wagoner). A TEM backward-wave coupler takes its inputs on two diagonal corners (1,
4) to its outputs on the other two (2, 3) as [[t, c], [c, t]]; feeding the second coupler's diagonal pair from the
first's gives [[t² + c², 2tc], [2tc, t² + c²]], so two couplings c1 = sin(asin(c)/2) make c. The layout: coupler I above
coupler II, I.2 joined around the right end to II.2' and I.3 around the left to II.3', equal by the layout's 180°
symmetry (the left-hand pieces are the right-hand ones turned about the centre). II.1' is the through port 2, II.4' the
coupled port 3, I.4 the isolated port 4. The two joins and the four ports form a cycle with one port of each coupler
inside it, whatever the arrangement, so a flat layout has two crossings: each join is broken where a port's lead
crosses it, and J1/J2 and J3/J4 are the break's ends, for a jumper each, as MIDC's J pins are. Every line is the
coupled strips' width (the joins run beside the couplers' strips a gap apart at their ends), mitred at the corners, and
the space between the couplers leaves each run at least one width either side of the break: a run of zero length
would swamp the block's elimination. Pins 1 and 3 get straight leads as long at F as the bent leads of 2 and 4.

**Compensation.** All three re-synthesise the single pair so both half-circuits are the same electrical length at F
with impedances whose product is Z0² and whose ratio is the coupling; the pair is iterated until it is so.
- *Capacitive* (Dydyk): [2C][Zo, θo][2C] is the line (Zo·sin θo/sin θe, θe) when 2ωC = (cos θo − cos θe)/(Zo·sin θo),
  with the pair λg/4 in the even mode. No new section: the capacitors go on pins 1-3 and 2-4, the readout giving C.
- *Inductive* (Phromloungsri et al.): [X][Z, θ][X] is the line (Z·sin θ'/sin θ, θ') with cos θ' = cos θ −
  (X/Z)·sin θ, so θ'e = θ'o = π/2 needs X = Ze·cot θe = Zo·cot θo, a length under λg/4. Each X is a `PlanLine` of 2·Z0,
  its series term Z_L·sin(β_L·ℓ) = X; its shunt term is the realisation's error.
- *Wiggly* (Podell): `PlanCoupledLine.OddLengthFactor` k = √(εe/εo); the drawer's one new case draws the facing edges
  as a triangle wave of about one width per tooth whose path is k times the length, the gap S across the teeth, the
  strips' end faces centred on MCLIN's pins. Its model case, `WigglyLineModel`, is MCLIN's own modes with the odd
  mode's γ·L multiplied by k: the effective odd-mode length correction the paper describes, and only that. The teeth
  also raise the odd mode's capacitance, which it does not see; it says so as a validity warning, and EM is the judge.

**MIDC's fingers.** Ou's equations and `InterdigitatedLineModel` already held for any even N; `LangePlan` takes N = 4,
6 or 8, and each further inner pair adds landings J(4m+1)/J(4m+2) on conductor A's finger 2m + 2 and J(4m+3)/J(4m+4)
on conductor B's finger 2m + 1, J(4m+k) joining pin k's conductor; four fingers are the old nodes exactly. The pins are
variadic as MWPD's: `EditableSchematic.PortCount` reads a plain-number `Fingers` (2·N pins), `SymbolPortDefs.For` and
`BuiltInSymbols.Primitives` answer any count, an unknown one with the four-finger part. MCLC's tandem pins follow
`Tandem` the same way (8 or 4).

**What they needed beyond the pattern.**

- **Pivoting in the shared block.** The tandem's first layout left a 0-length run beside a jumper landing, and two
  orders of elimination differed at 1e-8. `LocalAdmittanceBlock.EliminateFrom` now takes, among the internal nodes,
  the one with the largest self-admittance next (branch rows still first, in order): the order changes only the
  rounding, and a node whose admittance all but vanishes at F is left for last. Every part still matches its
  sections by hand to 1e-9.
- **A fixture with its own board.** The broadside fixture needs a second signal layer, so `SdlChecker.Prepare` takes a
  design's own `.ctech` when its folder has one (`F11e-coupler-broadside/board.ctech`, a four-layer board).

**What the board builds** (20 mil RO4350B, 2.4 GHz). Three sections at 15 dB over 2:1: z = 1.028, 1.264, 1.028, ±0.03
dB as TEM lines, 0.23 dB of spread from 1.6 to 3.2 GHz on the board where one section has 1.3 dB. A 3 dB tandem of two
8.34 dB couplers: within 1 dB of an even split from 1.7 to 2.8 GHz, 90° to within a degree. At 10 dB coupling the
directivity at F is 11 dB plain, 47.6 dB with the 0.17 pF capacitors, 24 dB with the series sections, and 45 dB in the
wiggly model (k = 1.133). Six fingers at 50 Ω are refused (their pair is near 3·Z0, past the model's narrowest
strip); at 25 Ω they build 3 dB with 350 µm fingers 63 µm apart. On the GaAs process at 10 GHz (`CouplerOptionsOnMmicTests`)
three sections, the tandem, the wiggly coupler and the phase shifter all build; the process's broadside pair resolves
to Metal2 over the MIM plate, 2.55 µm of air under one weighted εr, which is no coupler.

Tests: `CouplerOptionsPlanTests` (the closed forms, the pins, the refusals), `CouplerOptionsSParamTests` (each option
against its sections by hand to 1e-9 — the wiggly pair against a CLIN of its modes on a lossless board — and its
coupling, quadrature, directivity and flatness), the `F11b`-`F11e` and `F13b` fixtures through Update Layout and LVS,
each with one spec mismatch (`ComparisonTests.ACouplerOptionComparesCleanAndASpecMismatchIsAFinding`).

### 3.11 MSPS, the Schiffman phase shifter

A new part: pins 1-2 a C-section, 3-4 a reference line, specs `Z0`, `F`, `Phase` (90°) and `Band` (1.4), and how the
reference is laid (`Reference`). The C-section is a `PlanCoupledLine` whose far ends are joined by a `PlanLine` strap
one strip width wide across the gap; the reference is a `PlanLine`, or folded back beneath itself on a `PlanCurve`
half-turn or two `PlanBend` corners (PlanCorner's `Miter` and `Square`), each turn counted at its own electrical
length (`PlanBend.LineLength`, MCURVE's π·(R − 0.2·W)), or meandered through `PlanRoute` (§3.8).

**The design** (Schiffman). With Ze·Zo = Z0² the C-section is an all-pass of phase tan(φ/2) = tan θ/√ρ, ρ = Ze/Zo; the
reference is kθ with k = 2(ΔΦ + π)/π, so Δφ = kθ − φ is ΔΦ at F and its deviation is odd about F. Over θ1 = π/(1 +
Band) … π/2 it ripples equally when its band-edge value is minus its peak inside: one equation in ρ, monotone, solved by
bisection from ρ = (k/2)², where Δφ is flat at F. 90°: ρ = 2.40 over 1.5:1 (±0.57°), 2.73 over 2:1 (±2.7°, the
classic octave design); never under 2.25. The part opens at 1.4:1 (ρ = 2.35, a 7.9 dB pair), the widest band a 90°
part builds on the fallback 1.6 mm FR-4, so the catalogue and the generator's default draw one. The tests hold the plan to that equal ripple and the C-section as TEM lines
to Schiffman's cos φ = (ρ − tan²θ)/(ρ + tan²θ) and a perfect match.

**On the board.** The C-section's length is where its own model, strap included, is 180° at F (bisection about λg/4
at the modes' mean εeff), so the difference is exactly ΔΦ at F on any substrate; the reference is k quarter waves at
its own εeff. On 20 mil RO4350B at 2.4 GHz the difference is 89.2° to 90.4° over 1.92 to 2.88 GHz, but the C-section's
match is −11.6 dB at F: the modes' unequal speeds, which no length fixes. The part says so (`ModelValidity`), and
§6 (item 13) has the remedies.

Registration: every row of §4, with a `Phase` that reaches the factory in radians (an authored "90 deg", as MCURVE's
`Angle`) and the generator in degrees; `Reference` a name, kept as text by the elaborator and Update Layout. Tests:
`CouplerOptionsPlanTests`, `CouplerOptionsSParamTests`, `F25-schiffman-phase-shifter` (a mitred fold) through Update
Layout and LVS with a `Phase` mismatch, the catalogue and the generator version.

**`Reference` = `Meander`.** The reference goes through `PlanRoute`'s meander from pin 3 heading +x: one curved
half-turn stacked downward, so it ends on pin 4 heading back to the left edge under pin 3, and all four pins sit in a
column on the block's left. The pitch is set by bisection so each leg is the C-section's length, and the reference lies
under the section as one block; when six widths' pitch already leaves shorter legs (a small `Phase`), six widths it is,
clear of the route's coupling warning. The route holds θ through the turn, so at F the difference is still exactly
`Phase`, and over 1.92 to 2.88 GHz on the example board it is the straight reference's to 0.001°
(`CouplerOptionsSParamTests.TheMeanderedSchiffman_HoldsTheStraightOnesPhase`). Tests: the legs, the pins' column and
every node (`RatRaceCoupledLinePlanTests`), the part against its sections by hand to 1e-9, and `F36-schiffman-meander`
through Update Layout and LVS with a `Phase` mismatch.

### 3.12 The delay line (MDLY), and MRRC's meandered ring

**MDLY** is the route helper as a part: a line θ long at F, for a delay, a phase shifter's reference arm or a length
match. `DelayLinePlan.Build` takes the specs Z0, F and θ (`Theta`), finds MLIN's width for Z0 at F and hands the run to
`PlanRoute` from pin 1 at the origin heading +x, ending on pin 2. The layout choices are stored as MRRC's `Corner` is:
`Style` (`Straight`, `Corner`, `Meander`, a name), `Corner` (`Curve`, `Miter`, `Square`), `Turns`, `Pitch` (0: 6·W, so a
half-turn's radius is 3W, where MCURVE's effective-radius fit starts, and the legs are 5W apart edge to edge, clear of
the coupling warning) and `Side` (1 left of the heading, −1 right). The readout gives W and εeff, θ as a straight
length, the copper's centre-line length and extent, and each run in order. It has no sites. Pins 1 and 2 sit on MLIN's;
the glyph is a meander between them. Refusals: `device.delayline.spec-not-positive`, `device.delayline.turns` (a
meander's turns not a whole number of at least one), `device.delayline.width-unreachable`, and the route's own.

**Coupling between legs, `Coupled`.** 1 places a meander's k + 1 legs as one `PlanCoupledStrips` (§3.6), so every leg
couples to every other in the model; 0, the default, keeps them separate lines with the route's warning. It cost one
step at the end of `PlanRoute`'s meander: every leg spans x = 0..leg in the run's frame, so the legs, sorted top first,
are the section's strips, and a leg heading back joins its far end first. The copper, the end pose, the extent and the
nodes are unchanged; the turns stay separate pieces. The legs keep MLIN's length, so the phase at F moves by what the
coupling does, which is what the option is for: on 20 mil RO4350B at 2.4 GHz, θ = 360° in three half-turns, S21 is
1.26° off −θ with the legs 10W apart centre to centre, 3.17° at 4W (3W edge to edge, where the warning starts) and
6.11° at 2W, where the separate legs hold −θ to 0.001°. The 1.26° that remains far apart is the N-line section's
quasi-static εeff against MLIN's dispersive one (§3.6), and the causal phase MLIN's loss comes with, which the legs'
length follows and the N-line section does not have.

**MRRC `Meander`**, the compact ring (Eccleston and Ong shortened a rat-race's arms with artificial lines,
[10.1109/TMTT.2003.817442](https://doi.org/10.1109/TMTT.2003.817442); He and Wang meandered them,
[10.1049/joe.2015.0102](https://doi.org/10.1049/joe.2015.0102)). `Meander` = k, odd, folds the 3λg/4 arm inside the
ring; 0, the default, is the ring of §3.2 bit for bit (the fingerprint test is unchanged). The three λg/4 arms make a C:
2 → 1 the upper run, 1 → 3 a `PlanRoute` U-turn (one turn, its legs taking what the half-turn of radius Y leaves of
λg/4), 3 → 4 the lower run. Tee 2's and tee 4's free ends then face out of the C, so the 3λg/4 arm is a half-turn back
in from tee 4, a `PlanRoute` meander of k turns between the runs, and a half-turn out to tee 2. Every turn of that arm
has radius Y/(k + 2), which puts its legs 2Y/(k + 2) apart and as far from the runs, and the meander's θ is 3π/2 less
the two half-turns' own phase at F. Y is the curved ring's radius for a λg/4 − 2·W0 half-turn, so the ring is no taller
than the curved one, the U-turn keeps legs of about W0 and the folded legs (about λg/4 + W0 at k = 1) clear the U-turn's
inside. On the example board at 2.4 GHz the drawn copper, feeds included, is 29.87 × 13.57 mm for k = 1 and 29.14 ×
13.57 mm for k = 3, against 53.11 × 14.24 mm curved: 54 % and 52 % of its area. At F the Σ and Δ outputs (−3.13 to
−3.23 dB) are the curved ring's to 0.002 dB and |S11|, |S44|, |S41| and |S23| are below −49 dB in both
(`HybridSParamTests`), since every arm holds its phase and the tees are the same. The folded arm follows MLIN's causal
phase at F and the curved ring's arms its εeff alone, so the meandered ring's Σ and Δ phases (−0.01° and −179.99°) are
the closer to 0° and 180°, the curved ring's about 0.2° off. A cornered meander is
refused (`device.ratrace.meander`, as is an even or fractional k): its two end turns would need corners of their own.

Tests: `DelayLineSParamTests` (S21 at F within 0.5° of −θ for every style and corner, measured 0.000° to 0.039°; the
part against MLIN, MCURVE, MMITER, MBEND and MCLINN wired by hand to 1e-9; the coupled phase as the legs close),
`PlanRouteTests` (a coupled meander is its legs as one section over the same copper), `HybridPlanTests` (the meandered
ring joined, its runs λg/4, its folded arm 3λg/4 at F to 0.5°; the refusals), `HybridSParamTests` (the meandered ring by
hand to 1e-9, and against the curved one at F), `DelayLinePartTests` (registration; a 360° meander on the GaAs die drawn
and −360° at 20 GHz; the meandered ring drawn smaller), and `F29-delay-line` through Update Layout and LVS, where a
changed `Theta` on MDLY or `Meander` on MRRC is one `lvs.property.mismatch`.

**Possible enhancements.**

1. **Compensate a coupled meander's length.** With `Coupled` the legs could be shortened, by a bisection on the plan's
   own S21 at F, until the run is θ again. Why: the option shows how far coupling pulls the phase (3.2° at a 4W pitch
   above), and a designer who wants θ then has to tune the length by hand.
2. **Couple the meandered ring's folded legs to its runs.** The outer legs run 2Y/(k + 2) from the ring's upper and
   lower runs and are stamped apart from them. A `PlanCoupledStrips` of the run and the leg beside it would put that
   coupling in the model. Why: on a thin substrate or at large k the gap closes towards 3W, where EM would see it and the circuit
   would not.
3. **Fold the λg/4 arms too.** The upper and lower runs are straight λg/4, so they now set the ring's width; meandering
   each between its tees (an even number of turns, ending on the same heading) would shrink it again. Why: it is the next
   factor in area, left out here to keep the ring's change small.
4. **A cornered meandered ring.** The end turns as two corners and a line, as the route makes a cornered turn. Why:
   mitred corners take less room than half-turns of the same pitch, and the plain ring already offers them.
5. **Turns that couple.** Adjacent half-turns at one end of a tight meander also face each other; the N-line section
   covers only the parallel legs. Why: at a pitch near 2W their coupling is the next term after the legs'.

### 3.13 MRRC's coupled-line form

`Form` = `CoupledLine` makes the compact rat-race of S. March
([10.1109/TMTT.1968.1126693](https://doi.org/10.1109/TMTT.1968.1126693)): the 3λ/4 arm becomes a λ/4 coupled section
with two diagonal far ends grounded. `Ring`, the default, is the ring of §3.2 and §3.12 to the last bit
(`RatRaceCoupledLinePlanTests.TheRingOfLine_IsUnchanged`; the generator's fingerprint is unchanged), and with
`Realization` = `Lumped` the lumped hybrid still wins, as before.

**The section.** Shorting ports 2 and 3 of a pair leaves Y11 = −j(Ye + Yo)/2·cot θ and Y14 = j(Ye − Yo)/2·csc θ: at θ =
π/2 a 270° line of 2·Ze·Zo/(Ze − Zo), with the 3λ/4 arm's sign (the open diagonal would be a 90° line, so only the
grounded form replaces the arm). Setting that to √2·Z0 is one condition; the section's `Coupling` c (10 dB by default)
is the other, √(Ze·Zo) = √2·Z0·c/√(1 − c²), March's own section being the 3 dB one. The pair is `CoupledLineSynthesis`'s,
and its length is where its own model, grounded ends in place, has Y11 = 0 at F (a bisection about λg/4 at the modes'
mean εeff). The tests hold the plan to both conditions to 1e-9, and the section as TEM lines to a 270° line of √2·Z0
(`RatRaceCoupledLineTests.TheSection_AsTemLines_IsA270DegreeLine`).

**What a board builds.** Whatever c is, 1/Zo − 1/Ze = 2/(√2·Z0): the coupling only trades a narrower gap for wider
strips. Edge coupling at the coupled-line model's narrowest gap (S/h = 0.1, over W/h up to 10) reaches about 0.022 S on
20 mil RO4350B, 0.028 S on 25 mil alumina and 0.033 S on 100 µm GaAs, against 0.028 S for a 50 Ω ring. So a 50 Ω ring
builds on the GaAs process (a 10 dB section of 227 µm strips 11 µm apart at 10 GHz), and on the board from about 65 Ω
(75 Ω: 1.6 mm strips 53 µm apart); elsewhere the part refuses with `device.ratrace.coupled-line-unbuildable`, naming
the admittance it needs. A broadside section would reach 50 Ω on a board (§6, item 19).

**The layout** closes now that the arms are runs and corners rather than one straight line each. The section lies along
the bottom, strip A on top. Tee 4 sits on strip A's near end, its port running on to the left and the ring rising from
its branch; tee 2 on strip B's far end, its port leaving down from its branch and the ring running on to the right. So
each grounded end faces away from the tee beside it: G2, strip A's far end, inside the ring with three port widths or
more before its right side, and G4, strip B's near end, outside below port 4, each a pin for an ordinary via as MCBL's
G2 and G3 are. Each tee's junction is the section's strip width high, so it keeps the coupler's gap from the grounded
strip beside it; a tee wider than the strip plus two gaps is `device.ratrace.coupled-line-tight`. The three λg/4 arms go
around the other three sides: 2 → 1 a run of 2·W0, a corner and a rise to tee 1 on the right side (port to the right);
1 → 3 a rise, a corner and a run to tee 3 on the top (port up); 3 → 4 a run, a corner and a drop into tee 4. Each
corner is an MCURVE quarter turn of 3W or an MMITER or MBEND corner by `Corner`, counted at its own electrical length
at F (`PlanSection.LineLength`). The square closes on x (the left side lands on tee 4's branch) and on y (one top run
for both sides); the right side is the taller by the pair's pitch and the junctions, which the top's split between
1 → 3 and 3 → 4 takes up, so the rise in 1 → 3 is (λg/4 − corner − Lc − Wr/2 + pitch − W0 + junction)/2 whatever the
run below. An arm left with less than one ring width of line is `device.ratrace.ring-too-small`. The pins follow `Form`:
six with G2 and G4 (`EditableSchematic.PortCount`, `SymbolPortDefs.For`, `BuiltInSymbols`), as MWPD's follow `N`.

**At F**, with ideal vias, on GaAs at 10 GHz: |S11| −52 dB, |S44| −40 dB, |S41| −49 dB, |S23| −41 dB; Σ splits to 2 and
3 at −3.64 dB within 1.4° of in phase, Δ within 1.1° of 180° (the 3 µm gold costs 0.6 dB). The 75 Ω ring on the board:
−44, −64, −43 and −46 dB, −3.22 dB, 0.4° and 179.7°.

Tests: `RatRaceCoupledLinePlanTests` (the section's two conditions; each arm λg/4 at F counting its corner, the last to
the grid; every node one place; the tees' gap and G2's room; the ring of line unchanged; the refusals),
`RatRaceCoupledLineTests` (the ring against its MCLIN, MTEE, MLIN and corner sections by hand to 1e-9 on GaAs and the
board, every corner kind; the rat-race at F), and `F35-rat-race-coupled-line` (75 Ω on the board, a via on each G pin)
through Update Layout and LVS, where a changed `Coupling` is one `lvs.property.mismatch`.

### 3.14 Lumped realisations, and the resistive pad (MRPAD)

**The rule.** MWPD, MBLC, MRRC and MCBL take `Realization` = `Distributed | Lumped`. Distributed is the default and the plans
are unchanged bit for bit (the fingerprints in `WilkinsonPlanTests` and `HybridPlanTests` still pass). Lumped builds the
lines' lumped equivalent at F, and every L, C and R of it is a site (§3.7): a pin pair, or a pin to ground, filled by an
ordinary part, an SMT part on a board and an ideal or a TFR, MIMCAP or SPIRAL part on a die. The passive's own copper is
only the pads' interconnect, so its model is that interconnect, and the parts on its sites make it a divider, a hybrid or
a balun. MRPAD, the resistive attenuator and splitter, is a new part with this realisation only. All of it is
`LumpedPlan`.

**The values**, the closed forms at F (ω = 2πF). A λ/4 line of Zc is, at F only, a low-pass π (a series L = Zc/ω between
two shunt C = 1/(ω·Zc)) or T (two L = Zc/ω about one C = 1/(ω·Zc)), and a 3λ/4 line (−270° ≡ +90°) is the high-pass π (a
series C = 1/(ω·Zc) between two shunt L = Zc/ω), a textbook result with no DOI (Pozar, §7). Shunt elements at one node add.

| Part | Sites |
|---|---|
| MWPD, `Arm` = `Pi` | L = √2·Z0/ω on each arm (`L1a`-`L1b`, `L2a`-`L2b`); C = √2/(ω·Z0) on `G1` at the input, 1/(√2·ω·Z0) on `G2` and `G3`; 2·Z0 on `R2`-`R3` |
| MWPD, `Arm` = `Tee` | two L = √2·Z0/ω per arm (`L1`, `L2` to 2, `L3`, `L4` to 3); C = 1/(√2·ω·Z0) on `G1` and `G2`, the arms' midpoints; 2·Z0 on `R2`-`R3` |
| MBLC | L = Z0/(√2·ω) on the series arms (`L1`, `L3`), Z0/ω on the shunt arms (`L2`, `L4`); C = (1 + √2)/(ω·Z0) on `G1`-`G4` (Vogel) |
| MRRC | L = √2·Z0/ω on 2-1, 1-3, 3-4 (`L1`-`L3`); C = 1/(√2·ω·Z0) on 4-2 (`C1`); C = √2/(ω·Z0) on `G1` and `G3` |
| MCBL | the lattice (Bakalski et al.): L = X/ω on 1-2 (`L1`) and on `G3`, C = 1/(ω·X) on 1-3 (`C1`) and on `G2`, X = √(2·Z0·ZL) |

The rat-race's ports 2 and 4 each meet a π's shunt C and the high-pass section's shunt L; they resonate at F, an open
circuit there, and are left out. The lattice gives V2 = −j·V1·ZL/X and V3 = +j·V1·ZL/X for any equal loads, so the
outputs are exactly opposite on any board, and the input is X²/(2·ZL) = Z0. The lumped MWPD is the equal split in one
section (`device.wilkinson.lumped-equal-split`) and the lumped MBLC one section (`device.branchline.lumped-one-section`).

**One layout for every network.** `LumpedPlan.Layout` places a `LumpedTopology`: junctions on a square grid, edges between
neighbours, each edge a series site (its two pins named) or a line, each junction's outward arms ending on a port or a
pin to ground (`G…`, as MCBL's G2 and G3). Every junction is the Z0 line's width W, every arm W from the junction's
centre to its pin, and neighbours 2·W + span apart, so the two pins of every series site face each other across the span
(`Gap`, or the `Footprint`'s, §3.7) as MWPD's R2-R3 do, and Update Layout lays a part across each with no line. A
junction with four arms is an MCROSS, three an MTEE, two in line an MLIN, two at a right angle an MBEND square corner with
MLIN out to the arms' ends. A topology is then a table of junctions and edges: the Wilkinson's π is a 2 × 2 grid (input at
both left corners, joined by a line, the outputs at the right), its T and the bridged-T and splitters 3 × 1 to 3 × 2,
the hybrids 2 × 2 with a port at each corner.

What it needed beyond the shared pieces, and why:

- **`PlanCross` at four-arm junctions.** A π-arm Wilkinson's or the branch-line's junction joins a port, two series
  sites and a part to ground: four arms. Two tees would double the interconnect there, so the junction is a `PlanCross`,
  MCROSS through its own model and generator, as a ladder's two-sided stub is (§3.16). Its pose is MCROSS's own origin,
  the junction's centre.
- **Pins that follow a word.** The pins follow the layout, which follows `Realization`, `Arm` and `Form`, words, where
  MWPD's N is a number, and a count does not name a layout: MWPD's lumped T and its six-section ring both have fifteen
  pins, 3 + 2·6. So the part's own words are read wherever the part is at hand. `LumpedPlan.LayoutFor` reads them from any
  source: `EditableComponent.LumpedLayout` from its rows, for `PortCount`, `SymbolPortDefs.For(EditableComponent)` (which
  extraction, the netlist view, Place Site Parts and every port position ask) and the per-instance glyph
  (`InstanceGlyph`, which the drawing, the paste and drag ghosts and the hit box read); the generated cell store from the
  cell's own parameters, to check its pins against the symbol's. A count alone (`SymbolPortDefs.For(kind, n)`,
  `BuiltInSymbols.Primitives`) is always the distributed part's, and only the pad, which has no distributed form, is named
  by its count (`LumpedPlan.PadForPins`); its bridged-T and two splitters, nine pins each, share one list. The symbol is a
  box: each series site's pin pair on top, 400 apart, a resistor's own span, so Place Site Parts lays the part straight on
  both; the `G` pins below; the ports at the sides.
- **Words kept as words.** `Realization`, `Arm` and `Form` go through the elaborator, Update Layout and LVS as `Corner`
  does: text, compared as a string.
- **A span on the hybrids.** MBLC and MRRC had no `Gap`; they take one for their lumped sites, and they and MRPAD join
  `MicrostripSubstrateInjection.HasSiteFootprint`.

**The resistive pad (MRPAD).** `Form` = `Pi`, `T` or `BridgedT` is a matched attenuator of `Attenuation` dB, K = 10^(A/20):
π, a series Z0·(K² − 1)/(2K) and Z0·(K + 1)/(K − 1) to ground at each port; T, two series Z0·(K − 1)/(K + 1) and
2·Z0·K/(K² − 1) to ground; bridged-T, two series Z0, Z0·(K − 1) across them and Z0/(K − 1) to ground. `Wye` and `Delta`
are matched three-port splitters, arms of Z0/3 and sides of Z0 (the star's Δ-Y equal), 6.02 dB between any two ports,
which matching all three fixes; `Attenuation` does not apply. These are textbook closed forms with no DOI. The pad's
shunt resistors sit on its terminals, not on `G` pins: the π's on 1 and 2, the T's and bridged-T's on 3, the middle node.
That is what lets the bridged-T and the splitters share one pin list (a splitter's 3 is its third port), and it keeps
the T's middle node a terminal a user can return elsewhere. Its interconnect is the Z0 width from MLIN at 1 MHz,
quasi-static, since a pad has no frequency of its own.

**Limits.** The values do not absorb the interconnect. On 20 mil RO4350B at 500 MHz with 1.35 mm spans, the parts ideal,
every lumped part is matched and isolated below −15 dB and splits within 0.5 dB of 3 dB; the branch-line, four arms at
each corner, is the most affected (−19.7 dB, 2.86 and 3.38 dB). Like the lines it stands for, each network is exact at F
only. On a die the sites take TFR, MIMCAP and SPIRAL parts, but Place Site Parts puts an ideal part there and nothing sizes
a die part for its value (§6, item 17).

**Tests.** `LumpedSParamTests`: each part alone is its MCROSS, MTEE, MLIN and MBEND sections wired by hand to 1e-9; its
sites filled with ideal parts and each copper island one node give the ideal device at F to 1e-9 (S21, S31, S41, and the
outputs' match and isolation); on the copper at 500 MHz the split, match, isolation and phase hold within the
interconnect's detuning; each pad form gives its loss and its match at Z0 to 1e-6. `LumpedPassiveTests`: every layout's
symbol has its plan's pins, the shared nine-pin list, Place Site Parts filling every site of F26 and F27 with the plan's
values and no wire, the readout, and the lumped Wilkinson on the GaAs die with a TFR, SPIRALs and MIMCAPs on its sites,
bound to the process and simulated. `F26-wilkinson-lumped` (π arms, with the parts Place Site Parts put there) and
`F27-resistive-pad` (a 6 dB T) go through Update Layout and LVS, and a changed F or `Attenuation` is one
`lvs.property.mismatch`.

**Possible enhancements.**

1. **Absorb the interconnect into the values.** Each copper island's own line capacitance comes off its shunt C and each
   series site's arms' inductance off its L, from the same MLIN model at F; a ladder's site pads (§3.16) likewise. Why:
   at 500 MHz on a board the branch-line's match is −19.7 dB from the interconnect alone, a lumped ladder's pads lower a
   1 GHz cutoff about 5 %, and the share grows with F, so above a few hundred megahertz the readout values detune the
   part they are for.
2. **Unequal and multi-section lumped dividers, and a two-section lumped branch-line.** The same π per line covers them;
   they need more junctions than the 2 × 2 grid has corners. Why: the unequal split and the wider band are what the
   distributed parts offer, and a die design wants them small too.
3. **High-pass arms for the Wilkinson.** A series C between two shunt L is the arm's +90° equivalent. Why: it blocks DC
   between the ports and returns each output to ground through an inductor, which is a bias path for an amplifier.
4. **The rat-race's resonant pairs as an option.** Ports 2 and 4 drop a shunt L and C that are open at F. Why: kept, every
   section is its line's own equivalent off F as well, which changes the band's shape; which is wider is worth measuring.
5. **A matching pad.** The π and T with two port impedances are the minimum-loss matching pads. Why: a resistive match
   between two impedances over a decade is a common bench need, and it is the same network with one more spec.

### 3.15 MCRC, the coupled-resonator filters

One part for every coupled-resonator microstrip filter, planned by `CoupledResonatorPlan` from the shared sections and
nothing else. It differs from the parts above in one way, on purpose: it **stores physical geometry**, not specs. A filter's
widths, lengths and gaps are a design, every number chosen with the others, and the design method depends on the shape
(J-inverters, coupling coefficients, closed forms); a filter synthesis will be written later and fill in exactly these
parameters. Until then a user, a script or an optimizer states them. `CoupledResonatorSpec.Read` is the one reader,
used by the factory and the PCell alike.

| Parameter | Stored | Meaning |
|---|---|---|
| `N` | yes | Resonators, 1 to 20. Ring: 1. Cross: 4. |
| `W`, `W1` … `WN` | yes, m | Each resonator's width (its end sections' for a SIR), and the feed strip's beside it. `Wk` overrides `W`. |
| `L`, `L1` … `LN` | yes, m | Each resonator's centre-line length, open end to open end, its corners counted along the centre line (2·arm each, `PlanBend.Arm`). A loop's is 4·side − `Gap`; a ring's its circumference. `Lk` overrides `L`. |
| `S1` … `S(N+1)` | yes, m | Bandpass: `Sk` between resonator k and the resonator or feed before it; `S(N+1)` the output feed's. Tapped: `S2` … `SN` only. Bandstop: `Sk` resonator k to the through line. Spurline: `Sk` spur k's slot. |
| `S` | yes, m | The common gap: every `Sk` the filter needs and the part does not state. So a part switched to a shape or `N` needing more gaps (four cross-coupled loops take `S5`) still builds, and a part stating none builds on the default design's inner gap. |
| `Shape` | yes, a name | `Straight`, `ZigZag`, `Hairpin`, `OpenLoop`, `Ring`. |
| `Profile` | yes, a name | `Uniform`, or `SIR`: centre `Wc` wide over `Uc`·L (Straight, ZigZag, Hairpin bandpass). |
| `Feed` | yes, a name | `Coupled`, or `Tapped` at `Tap` from the end resonators' midpoints (bandpass). |
| `Form` | yes, a name | `Bandpass`; `Bandstop` (ZigZag or Hairpin); `Spurline` (Straight). |
| `Arrangement` | yes, a name | Open loops: `Inline` or `Cross`. |
| `Sa`, `Gap`, `Sx`, `Tap`, `Wc`, `Uc` | yes | Hairpin arm gap; loop opening; cross-coupling gap (loops 1-4); tap distance; SIR centre width and share. |
| `Coupling` | yes, a name | `Pairs` (the default): MCLIN pairs of one width. `Full`: every coupled region one N-line section (below). |
| `SignalLayer`, `GroundReference` | yes | As for MWPD. |

**The plans.** *Chain* (Straight, ZigZag, Hairpin): each resonator is walked from one open end to the other — an end
section, the centre (a straight run, one corner, or a U of two corners and the run across `Sa`), the other end section —
and the next resonator's first end section is placed W + S beside this one's second, on the side away from the fold, so
every pair is aligned by construction and every fold turns away from the strip it last coupled to. ZigZag turns right,
then left; Hairpin starts ∪ and alternates. A SIR's end sections are W wide and couple; its centre is `Wc` over `Uc`·L,
and the SIR hairpins come out staggered so their wide ends face. A shorter neighbour sets a pair's length; the longer end
runs on as a plain line. *Loops*: each square is walked counter-clockwise from its opening (an MGAP of `Gap`); two loops
couple wherever a straight side of one lies W + S beside a straight side of the other, over their overlap, which handles
loops of different sizes and the cross square's offset rows alike. *Ring*: two 180° MCURVEs, each feed a W-long line and
an MGAP. *Bandstop*: the through line is the pairs' other strips, back to back, so neighbouring resonators sit a coupled
length (about λg/4) apart, alternately above and below. *Spurline*: per spur, `S` of line 2·W + S wide, then the through
strip and the spur as one MCLIN pair joined at its near end, the spur's far end open, the through strip `S` on.

**What is coupled.** With `Coupling` = `Pairs`, each strip couples to the one neighbour it is placed against, as an MCLIN
pair: the coupling Cohn, Cristal and Frankel (without the arms' self-coupling) and Hong and Lancaster design with. Left
out of the circuit, and present in an EM run of the artwork: a hairpin's own two arms; strips further over (the
resonator two along, the cross square's diagonal); the overhang of a longer neighbour; the corners' coupling; a coupled
end's even/odd end difference where the pair ends at a loop opening (the MGAP takes it); the spurline's slot end. An
MCLIN pair has one width, so neighbours of unequal width are refused (`device.mcrc.unequal-pair`). `Builder.Couple` is
the one place pairs are made.

**`Coupling` = `Full`: every coupled region one N-line section.** `Builder.Couple` places a `PlanCoupledStrips` (§3.6)
in place of the MCLIN pair, so each strip keeps its own width and unequal neighbours build: a W per resonator, a stepped
chain whose middle resonator is narrower. Straight, ZigZag, open loops, the bandstop and the spurline are still pairs,
now through the N-line model. Hairpins go further: every straight stretch along the arms (end sections, narrow arms,
overhangs, the feeds' strips, a tapped arm either side of its tee) is held, cut wherever a parallel stretch starts or
ends, and the pieces that span the same stretch of the axis become one section, side by side in order
(`Builder.Group`). Aligned hairpins are one section of every arm, feeds included (eight strips for three resonators), so
each arm couples to its own resonator's other arm and to every arm beyond; staggered stepped-impedance hairpins are one
section of every wide end and one of each row's narrow arms; a hairpin bandstop is the through line and both arms. A
region is not cut into three-strip pieces (a resonator's two arms and one neighbour's): each arm would then belong to two
sections at once, or every other resonator's own arms would go uncoupled. What it costs: the N-line model is
quasi-static and solves each cross-section once (a few seconds for eight strips, then cached). On Cohn's hairpin design
on 20 mil RO4350B, with the arms 4·W apart Full's 3 dB band sits 0.5 % above Pairs' and 4 % narrower, the arms' own
coupling being weak and the rest the two models' differences (the N-line model has no dispersion); with the arms W/2
apart, as tight as the U's corners allow, it sits 4.4 % higher and 27 % narrower: the self-coupling Pairs leaves out.
`Pairs` stays the default, and its plans are unchanged to the bit.

**Open ends.** Every free end is a `PlanOpen`, and a loop's two ends at its opening an MGAP's; all of them are numbered
first of the internal nodes, after the pins, so the unpivoted block eliminates them last.

**What it needed beyond the pattern, and why.**

- **Names in the model and the layout.** `Shape`, `Profile`, `Feed`, `Form` and `Arrangement` reach the factory and the
  generator as text, as `Corner` does: one clause in the elaborator, one in the layout planner. LVS compares them as strings.
- **No substrate rule.** `MicrostripSubstrateInjection` leaves MCRC's widths and lengths alone on every technology: they
  are one design, which only a synthesis can carry to another substrate.
- **Inline loops opened alternately.** Loops opened on the same side couple through sides whose points carry opposite
  voltages and equal currents (the facing sides span the same distances from the two loops' ends, s and L − s), so their
  electric and magnetic coupling cancel exactly for TEM lines and nearly in microstrip: two such loops in the model did
  not reach a coupling coefficient of 0.04 even 0.1·h apart. Opened alternately top and bottom the two add (Hong and
  Lancaster's mixed coupling), and 0.8 mm gives it.
- **A ring's pins on copper.** An MGAP draws no copper, so a pin on its outer end had none under it and LVS refused it
  (`lvs.pin.no-copper`); each feed is a line one W long.
- **The spurline's notch.** With the through strip and the spur joined at the near end and the spur open at the far end,
  the pair's transfer admittance is 2/(j(Ze·sin θe − Zo·tan θo·cos θe)), which vanishes where θo = π/2: the notch is where
  the spur is a quarter wave in the odd mode. The model's notch is 0.24 % from that closed form with the spur's open end.

**What synthesis must produce, for each shape.** All of it as the stored parameters above; nothing is derived inside the
part.

| Shape / form | Synthesis produces | Notes for the synthesis |
|---|---|---|
| Straight | `N`, `W`, `L` (or `Lk`), `S1` … `S(N+1)`; tapped: `S2` … `SN` and `Tap` | Each coupled section is an end section, (L − centre)/2 long. Cohn's J-inverters give each section's Ze, Zo; with one W the gap alone sets (Ze − Zo)/(Ze + Zo) = JZ0/(1 + (JZ0)²). L is two sections less the two open ends' Δl (`MicrostripOpenEnd`). A width per resonator needs `Coupling` = `Full`. |
| ZigZag | as Straight | L adds each corner's excess, 2·arm − `PlanBend.LineLength`. |
| Hairpin | as Straight, plus `Sa` | The U is W + `Sa` + 2·arm of centre line: L adds two corners' excess. Under `Pairs`, `Sa` wide enough that the arms' own coupling (not modelled) is small; under `Full` the model has it, so the synthesis accounts for it (Cristal and Frankel). |
| SIR (any of the three) | plus `Wc`, `Uc` | The impedance step and the length share set the resonance and the first spurious (Makimoto and Yamashita). `Uc`·L must hold the fold. |
| OpenLoop, Inline | `N`, `W`, `Lk` per loop, `Gap`, `S2` … `SN`, and `S1`, `S(N+1)` or `Tap` | Coupling coefficients from split frequencies, Qe from a loaded loop. Each loop is sized for its surroundings: a coupled side lowers a loop's resonance (by 3 % at 0.8 mm on 20 mil RO4350B), so the middle loops come out smaller. |
| OpenLoop, Cross | as Inline with `N` = 4, plus `Sx` | M12 = M34 (mixed), M23 (magnetic, S3), M14 (electric, `Sx`) of opposite sign: a zero either side of the band. |
| Ring | `W`, `L`, `S1`, `S2` | L one guided wavelength at f0; the gaps set the external Q. |
| Bandstop | `N`, `W`, `L`/`Lk`, `S1` … `SN`, `Sa` for Hairpin | Each resonator notches where it is λg/2 (corners' excess added); the gaps set each notch's coupling. Spacing is fixed: back to back. |
| Spurline | `N`, `W`, `L`/`Lk`, `S1` … `SN` | The spur is a quarter wave in the odd mode at the notch, less its open end. The line is 2·W + S wide. |

Refusals: `device.mcrc.*` — `n-invalid`, `spec-not-positive`, `name-unknown`, `form-shape`, `form-feed`,
`profile-shape`, `ring`, `cross-n`, `sir-ratio`, `sir-centre`, `unequal-pair` (`Pairs` only), `tap-off-line`, `too-short`,
`no-overlap`.
Tests: `CoupledResonatorPlanTests` (every node one place, every copper island clear of the others, open ends first, pin 1
at the origin, each refusal's code), `CoupledResonatorSParamTests` (a textbook design per shape within 2 % of its centre
and 15 % of its ripple bandwidth — Cohn as Straight, ZigZag and Hairpin, Hong and Lancaster for inline loops; the cross
square's two zeros; the ring, bandstop and spurline within 2 % of their closed forms; every shape and form its sections
wired by hand to 1e-9; under `Full`, a hairpin, a stepped tapped hairpin, an unequal stepped chain and a hairpin
bandstop wired by hand as MCLINN instances to 1e-9, Full against Pairs for wide and tight arms, the unequal chain
passing), `CoupledResonatorGaAsTests` (a hairpin on the shipped GaAs and Si processes), and the `F19`-`F23`
schematic-to-layout fixtures, one per shape, with `F28` a hairpin under `Full`, each LVS clean with one stored value
changed giving exactly one `lvs.property.mismatch`. The plan tests also hold every `Full` sample joined and clear, and
an aligned hairpin's arms one eight-strip section.

**In the example.** `examples/Planar Filters` holds three MCRC designs, each bench laying the model over its ideal
prototype (the Filter block at the design's response, order, ripple and band) and, for the edge-coupled and hairpin
cells, Planar MoM on its Draft mesh (2 cells across a strip, the edge mesh off). Cohn's edge-coupled design lands 0.6 %
below the prototype's centre and Planar 0.8 % below that, with the same 2.0 dB least loss and a band 19 % narrower. The
hairpin is that design with `Sa` = 2W and tapped feeds, its tap where one hairpin tapped at both ends has a 3 dB
bandwidth of 2·f0/Qe with Qe = g0·g1/FBW, the end resonators shortened by the tap's own pull and the whole centred on F;
the model holds the prototype's centre within 0.4 %, and Planar puts it 1.6 % lower and 37 % narrower, of which `Full`
(the arms' own coupling) accounts for 9 points. The cross-coupled square starts from the test's loops
(`TheCrossCoupledLoops_HaveAZeroEitherSide`), which ripple by about 4 dB because each loop of the square sees other
couplings than the inline design's; the Optimizer, on six numbers and three goals (|S11| below −15 dB over 2.36–2.44
GHz, |S21| below −25 dB either side), meets them on the model in seconds. Its prototype is those goals' order-4
elliptic, whose two zeros each side the square's one each side does not reach.

**Possible enhancements.**

1. **Coupling across loops under `Full`.** The cross-coupled square's diagonal (1 to 3, 2 to 4), a loop's sides beyond
   the facing one and the corners' fields, from an EM solve of the square or a model of coupled corners. Loops couple
   only through sides that lie straight beside each other, as pairs, and none of these are strips side by side over one
   stretch, which is all an N-line section describes. Why: they move the square's transmission zeros, which a synthesis
   placing the zeros precisely needs.
2. **The overhang of a longer neighbour under `Full`.** Straight and ZigZag chains stay pairs, and a longer
   resonator's overhang runs beside its neighbour's other half as a plain line; joining the overhang to that half's
   section, as hairpins' stretches are joined, would couple it. Why: the overhang is half the two lengths' difference,
   so it matters as much as that difference does.
3. **A through line of its own width for the bandstop.** One more parameter, the line's width; each through-line
   stretch is as wide as the resonator beside it today, and `Full` couples strips of unequal width. Why: it gives the
   usual design, a 50 Ω line with resonators of another impedance.
4. **Spacing parameters for the bandstop and the spurline.** Resonators sit back to back, about λg/4 apart, and spurs
   2·S apart. Why: optimum bandstop designs and cascaded spurlines choose the spacing, so a synthesis would want to
   state it.
5. **The spurline's slot end.** An MGAP where the spur's open end faces the full-width line across the slot's short
   leg, a gap the model leaves out. Why: in narrow slots it pulls the notch down, which the model would then follow.
6. **A readout of each resonator's frequency and each coupling.** The resonators' own frequencies, the coupling
   coefficients and Qe, computed from the plan as the tests compute them. Why: the part shows geometry only, and these
   would let a user check a hand-made design before running it.
7. **More cross-coupled arrangements.** Trisections and cascaded quadruplets of open loops are the same loops in other
   places, and the coupling search already finds facing sides wherever loops sit. Why: they are the usual way to
   place more transmission zeros than the square's two, with no new section.
8. **The square's couplings from the square.** The test's cross-coupled loops reuse an inline design's gaps, so M23
   (magnetic) and M14 (electric) are not what a four-pole prototype asks for, and the example closes the gap with the
   Optimizer. Why: the lightly fed square's four resonances are ±R ± s, with R and s set by M12, M23 and M14 through
   the mirror's even and odd modes, so its gaps could be extracted as the inline ones are, once each loop's own
   frequency shift in the square (two coupled sides of different kinds) is taken out.

### 3.16 MLAD, the microstrip ladder

MLAD stores **geometry** rather than specs, as MCRC does: one through line from pin 1 to pin 2 built from an
ordered list of sections. A filter synthesis, written later, will produce exactly that list. The list alone covers the
stepped-impedance and stub lowpass filters (the elliptic kind included), radial-stub and butterfly lowpass filters,
shorted-stub bandpass and highpass filters, quarter-wave stub bandstop filters, end-coupled bandpass filters, DC blocks,
single- and double-stub matchers, multi-section quarter-wave transformers, and semi-lumped and lumped LC ladders.
`LadderPlan` is the whole of it in Core: the list, its text and the plan.

| Parameter | Stored | Meaning |
|---|---|---|
| `Sections` | yes, text | The list (below). |
| `Z0` | yes, Ω | The ports' lines: their width, Z0's at F, is the width a gap or a stub at either end sits on. |
| `F` | yes, Hz | Where the readout states each section, and where the ports' lines' width is found. |
| `Gap` | yes, m | Every series site's span (1.35 mm, an 0402's land); a `Footprint` sets it from its land (§3.7). |
| `SignalLayer`, `GroundReference` | yes | As for MWPD. |
| each section's Z and θ at F; a gap's Cg and Cp; a radial end's reactance | readout | `LadderPlan.Build(...).AtF`. |
| each site's part, value and span | readout | `PassivePlan.Sites`, as every planned passive lists them. |

**The list, and why it is one text parameter.** circuitRF's list-valued parameters are indexed numbers: the Combiner's
`IL[k]` and `Phase[k]`, a tone source's `Freq[k]`. They suit a list of numbers of one kind. A ladder's sections are of
several kinds with different fields, a name among them (`end`, `side`), and inserting one in the middle would renumber
every row after it. So `Sections` is one text parameter with a small grammar, parsed in Core (`LadderPlan.Parse`, and
`LadderPlan.Format` writes it back):

```
Sections := item { ";" item }            empty items (a trailing ;) are skipped
item     := kind "(" field { "," field } ")"
field    := name "=" value                any order; names and words in any case; whitespace ignored
line(W, L)   gap(S)   taper(W1, W2, L)   stub(W, L, end=open|short, side=up|down|both)
stub(W, L, end=radial|butterfly, Ro, angle, side)   site(role=R|L|C, value, type=series|shunt, side=up|down)
site(role=R|L|C, value, type=parallel)
```

A length is a number in metres or a number with a length unit glued on (`mm`, `um`, `nm`, `cm`, `mil`, `in`); `m` alone
is milli in circuitRF and is refused. `end` and `side` default to `open` and `up`. A wrong item is a coded refusal naming
the section's number and text: `device.ladder.empty`, `.syntax`, `.unknown-kind`, `.unknown-field`, `.missing-field`,
`.bad-value` and `.not-positive`, and for the part `.spec-not-positive` and `.width-unreachable`. The elaborator keeps
`Sections` as text (as a ring's `Corner`), Update Layout hands it to the generator as text, the netlist extractor quotes
it, and LVS compares it as a string, so a changed list is one `lvs.property.mismatch` naming `Sections`.

**New kinds without breaking stored values.** A kind is a word and a field a name, so a kind added later reads no
stored list differently: an unknown word is refused today and is a section tomorrow, and a field added with a default
leaves every list that does not state it as it was. Radial and butterfly ends and lumped sites arrived this way: two
new `end` words with two new fields that only they take (`Ro`, `angle`, 60° unless stated), and a new kind, `site`. A
site's value is a number with its role's unit or a bare SI prefix (`3.3pF`, `12nH`, `4.7kOhm`, `2.2p`). A stub that is
not radial refuses `Ro` and `angle`, and a series site refuses `side`, so no list reads one way and is drawn another.
Every list written before them parses, builds and draws as it did: `LadderPlanTests`, `LadderSParamTests` and the F24
fixture are unchanged. A site of `type=parallel` came the same way, for the lumped filter synthesis
(docs/design/filter-synthesis.md §1): one more part on the pins of the site before it, in parallel with that site's part
(a tank in the line, or a resonator to ground), with no copper or pins of its own, and refused with no site before it
(`device.ladder.parallel-alone`).

**The plan.** Every section is an existing part, with no model or drawer code of its own:

- `line` is a `PlanLine`, `gap` a `PlanGap` at the width there, and `taper` a `PlanTaper`. The width there starts as the
  ports' lines' (W0) and is each line's W or each taper's W2 after it.
- A one-sided `stub` is a `PlanTee` whose through arms end at the stub's edges (no line in them) and whose branch is the
  whole stub, `L` past the wider through arm's edge: MTEE's own reference planes, so the junction is MTEE's and `L` is
  the line beyond it. Its through arms take the widths either side. MTEE's branch leaves along its own −y, so an `up`
  stub's tee is turned over.
- A two-sided `stub` is a `PlanCross`, MCROSS through its own model (`MicrostripCrossModel`) and generator
  (`MCrossPCell`), posed at its centre, MCROSS's own
  origin. MCROSS reads a pair of arms ending at the other pair's edges as a straight line with pins on its sides, a rule
  for a cross drawn alone, which would drop the junction. So the cross's through arms reach 1 µm past the stubs
  (`LadderPlan.CrossThroughPast`): enough for the junction, and 0.01° at 10 GHz.
- An open end is a `PlanOpen`. A shorted end is a pin, `G1`, `G2`, … in list order, up before down, for an ordinary
  VIAGND, as MCBL's grounds are, declared as a via site.
- A radial or butterfly end is a `PlanRadialStub` (MRADIAL's section, §3.5) on the stub's end node, `W` wide at its
  narrow end, so the stub is a feed of `W` and `L` and then the sector. A sector fans along its own +x, so it is turned
  to fan away from the line; a butterfly's two fan along its own ±x with the feed from −y, so it is turned to take the
  feed from the line, its sectors either side of the feed's end and parallel to the line. A feed must reach far enough
  for them to clear the line; nothing checks it (below).
- A series `site` is no section at all: the copper stops `Gap` short, and its two ends are pins for the part across them.
  A shunt `site` is a one-sided junction like a stub's whose branch is a square pad of the width there, its end a pin for
  the part to ground. Where a series site has no copper beside it (at either end, after a gap, or beside another series
  site), the plan adds a pad there, a `PlanLine` square of the width there, so the part always lands on copper and an LC
  ladder of sites alone is a row of pads. Each site is declared in `PassivePlan.Sites` with its role, kind, pins, span
  and value, which the readout lists and Place Site Parts fills (§3.7); a `Footprint` sets the span, MLAD having joined
  `MicrostripSubstrateInjection.HasSiteFootprint`.
- Nodes: the pins (1, 2, G…), then the stub ends that are not pins (open and radial), numbered first of the internal
  nodes because a quarter-wave stub's end has a near-zero self admittance at resonance and the local block does not
  pivot, then the rest in list order. The pins
  sit exactly at the first section's start and the last one's end. No line is added, so a transformer or a matcher ends
  on its own load. Every dimension is held on the 2 nm grid.

**What it needed beyond the pattern.** Its pins follow the list: `EditableSchematic.PortCount` counts the G pins
(`LadderPlan.Grounds`, 0 for a list that does not parse), and `SymbolPortDefs.For` and `BuiltInSymbols.Primitives` draw
G1… along the bottom, 200 apart. The symbol is drawn from the pin count alone, as MWPD's is, so a
site's pins cannot have names of their own (§6, item 20): every pin after 1 and 2 is a G pin, in list order, a via's or a part's, and a
list with no site keeps exactly the pins it had. G pins 200 apart are closer than a lumped part's 400, which Place Site
Parts used to leave to the user; it now stands such a part beside its pins with a wire to each, as it does for pins
farther apart than a part. Unlike MWPD's, the ladder's symbol differs at two and three pins, so the catalogue
measures it as variadic: `ComponentTypeRegistry.PortCountParameter` names `Sections`, and the netlist reader does not
infer `Sections` from a line's net count. A text parameter needed its path through the elaborator, Update Layout and
the netlist extractor, as above.

**What a synthesis must produce.** The list is physical, so a synthesis step's output is the list itself. Widths come
from `LadderPlan.Width(Z, F, substrate)`, MLIN's impedance at F on the 2 nm grid. Lengths come from each line's own
εeff at the design frequency. Series lines run between junction edges and stubs from the through line's edge, and an
open stub is written short by its end extension (`MicrostripOpenEnd.Extension`). For each kind of design:

- **Stepped impedance.** For each prototype value g: a shunt C as a low-Z line of βl = g·Zlow/R0, a series L as a high-Z
  line of βl = g·R0/Zhigh, at the cutoff. The steps between them are not in the model.
- **Richards and Kuroda.** Every element is λ/8 at the cutoff (Richards, Ω = tan βl). A shunt C becomes `stub(end=open)`
  of Z = 1/C (normalised), and a shunt L `stub(end=short)` of Z = L. A series L is a series stub, which microstrip cannot
  draw, so unit elements (`line`, also λ/8) are added at the ends and Kuroda's identities move them through: a unit
  element Z1 then a series stub Z2 equals a shunt stub Z1(Z1 + Z2)/Z2 then a unit element Z1 + Z2. A low-impedance stub
  may be split into two arms, `side=both`, each of twice the impedance.
- **Elliptic kind.** Stepped impedance, with each shunt branch's zero as an open stub λ/4 at that zero, of the
  impedance that gives the branch's admittance at the cutoff.
- **Quarter-wave stub filters** (Matthaei). Stubs λ/4 at the centre joined by λ/4 lines: shorted for a bandpass, or
  made wide for a highpass, and open for a bandstop.
- **J-inverter gaps** (Cohn). Each inverter J gives a series susceptance b = J/(1 − J²) (normalised), and a `gap` whose
  MGAP Cg is b/(ω0·Z0). MGAP's Cg falls monotonically with S, so a bisection finds S. Each resonator is
  π − ½(atan 2bk + atan 2bk+1) long, less atan(ω0·Cp·Z0) for each end gap's Cp.
- **Matchers and transformers.** Single and double stubs as `stub` and `line`, the load on pin 2 at the last section's
  end, and λ/4 transformers as `line`s.
- **Radial and butterfly stubs.** A radial stub in place of a λ/4 open stub, its `Ro` and `angle` from MRADIAL's own
  closed form (§3.5): `stub(end=radial)` with a short feed.
- **Lumped and semi-lumped.** A prototype element that stays lumped is a `site` of its value: a series L or C a series
  site, a shunt one a shunt site. Mixed with lines and stubs it is a semi-lumped ladder; alone, a lumped one.

The closed forms place each stub at a point, while the model includes each junction's reactance (MTEE, MCROSS). A
synthesis that must land within a percent compensates for it, or optimises on the model.

**What the tests hold** (each design from its closed form, on 20 mil RO4350B unless stated). `LadderPlanTests`: the
list reads back what it writes, any case and spacing and length unit read, each refusal names its section, the pins
follow the shorted stubs with the open ends first, and every section meets its neighbours with pin 2 at the ladder's
length. `LadderSParamTests`:

- every kind against its MLIN, MGAP, MTAPER, MTEE and MCROSS by hand, to 1e-9;
- the shorted-stub highpass, which stops low and passes high;
- the DC block;
- |S11| at F of −52 dB for the single-stub matcher, −39 dB for the double-stub matcher and −78 dB for the binomial
  transformer.

The textbook filters (stepped-impedance, Richards and Kuroda, the stub lowpass with zeros, the shorted-stub bandpass,
the bandstop and the end-coupled bandpass) are written by the ladder's realisers and tested through them
(`LadderRealiserTests`, docs/design/filter-synthesis.md §3).

`LadderStackTests`: the same quarter-wave stub on the GaAs, Si and RO4350B stacks simulates and draws. Also
`ALaddersPins_FollowItsShortedStubs`, `LadderReadoutTests`, `PlanSectionsPCellTests` (the cross is MCROSS's own
artwork), and `testdata/schematic-to-layout/F24-microstrip-ladder` with its via on G1, LVS clean and a changed list
one mismatch.

For the radial ends and the sites: `LadderSitesTests` covers those kinds reading back what they write, their defaults
and spellings, each refusal naming its section, the G pins and sites in list order, the radial sections turned away from
the line, and an LC ladder of sites alone as a row of pads that meet. `LadderSitesSParamTests` holds:

- a radial-stub lowpass and a butterfly lowpass, each equal to its MLIN, MTEE, MCROSS and MRADIAL by hand to 1e-9, and
  each passing low and stopping high;
- the third-order lumped Butterworth lowpass of sites alone, filled with ideal parts of the values its sites state, with
  its −3 dB point at 200 MHz −1.2 %.

`LadderSiteTests` covers drawing the radial ends and the pads, the readout with and without a `Footprint`, Place Site
Parts filling the site, and `testdata/schematic-to-layout/F30-ladder-site`: a series capacitor's site that an 0402
spans, LVS clean, and a changed list one mismatch.

**In the example.** `examples/Planar Filters` holds four ladders, each from the closed forms above and each bench laying
the model over its ideal prototype; three also run Planar MoM on its Draft mesh. The stepped-impedance lowpass (N = 6, 2
GHz) cuts off 5.5 % below the Butterworth prototype, short lines only approximating its elements, and Planar 5 % below
the model, from the steps the model leaves out; the Kuroda stub lowpass lands within 1 % of the model in Planar. The
end-coupled filter shows where the closed form leaves the board: Cohn's outer inverters for a 2 % filter at 2.4 GHz need
0.243 pF in series, and MGAP on the 50 Ω line gives 0.05 pF at a 20 µm gap, so the outer two are series C sites (0402
parts) and only the inner two, 0.075 mm, are gaps. The resonators keep the closed form's lengths, the sites' pads
unaccounted, and the model still centres on the Butterworth prototype's 2.400 GHz, at 7.3 dB of loss for a 2 % band. The
lumped LC lowpass of sites alone cuts off 10 % below its prototype, from the pads, and Planar 21 % below that: a
schematic with 1.2 nH under the shunt capacitor, its land and ground via, which the schematic grounds ideally, cuts off
where Planar does.

**Limits.**

- **The steps between widths are in the model** (`MicrostripStep`, inside the plan as between placed parts), and the
  stepped-impedance lowpass is drawn short by the capacitance and inductance they add.
- **The junctions are MTEE's and MCROSS's fits,** calibrated at εr 9.9. A stub wider than the line it stands on moves a
  zero: +2.9 % for the elliptic example, by MTEE's negative branch inductance.
- **Nothing checks the layout.** Coupling between neighbouring stubs is not in the model, two stubs on one side closer
  than their widths overlap without a refusal, and nor does a radial sector that reaches back over the line or a
  neighbour.
- **A site's pads are copper the lumped design does not count.** They are in the model: the shunt pad's own inductance,
  in series with the part, lowers a 1 GHz lumped lowpass's cutoff about 5 % on 20 mil RO4350B, and a 200 MHz one's about
  1 %.
- **One span for every series site.** `Gap`, or the `Footprint`, sets them all, so an L and a C of different cases
  cannot sit in one ladder at their own lands.
- **The geometry is stored,** so a ladder moved to another stack keeps its widths. That is the point of a ladder, and
  the readout shows what they come to there.

**Possible enhancements.**

1. **Expressions in the list.** Expressions in fields, or one tunable per field. Why: a list holds numbers, so an
   optimiser cannot tune one section's length, and a synthesis would hand its result to the optimiser for the last per
   cent the junctions take.
2. **A step section, if a step model is ever added.** One model case and one drawer case. Why: the stepped-impedance
   cutoff would then include the steps.
3. **Junction-aware lengths.** A helper that measured each junction's own phase, as `PlanBend.LineLength` does for a
   corner. Why: the closed forms place stubs at points, and the helper would let a synthesis correct its stubs exactly.
4. **Coupled neighbours.** A `PlanCoupledLine` between stubs or lines closer than about three widths, with no new model
   code. Why: they couple, and the model leaves it out.
5. **A stub overlap refusal.** The plan refusing two stubs on one side closer than their widths, as it refuses a ring
   too small for its F. Why: such stubs overlap today without a word.
6. **Meandered stubs.** The route helper (§3.8) folding a stub, at the cost of the corner corrections it already
   carries. Why: a low-frequency stub is long and straight.
7. **A span per site.** A `gap=` field on a series site, or a footprint per site. Why: every series site spans the
   part's `Gap` today, and a lumped ladder of mixed L and C sizes needs parts of different cases at their own lands.

### 3.17 The coupled array (MCLA)

Every coupled-array filter is one part: N parallel strips over one `PlanCoupledStrips` section (§3.6), every strip
coupled to every other, and each strip end one of five things. The form is only the pattern of ends, so interdigital,
combline and pseudo-interdigital filters, and any pattern a designer writes, share one plan (`CoupledArrayPlan`), one
model and one drawer. The part stores **physical geometry**, not specs: a filter synthesis, written later, fills exactly
the parameters below, and the plan builds what they say on any substrate.

**Ends.** Each strip end is one of:

| End | Letter | What the plan puts there |
|---|---|---|
| Open | O | `PlanOpen`, one strip's form, on an internal node |
| Short | S | a pin, `E`k, for an ordinary VIAGND: a via site, the MCBL G-pin rule |
| Site | C | a pin, `E`k, for an ordinary capacitor to ground: a C site of the strip's `C[k]` (combline loading); the strip still fringes there, so the pin also carries a `PlanOpen` |
| Join | J | joined to the next joined end on the same side, top down, folding the two strips into one hairpin, a half-wave resonator: neighbours by a `PlanLine` of the narrower width straight across the gap, flush with the ends; strips with others between by each strip run on `G` plus half a wall and a wall `PlanLine` down between them, `G` clear of the ends it passes |
| Port | P | port 1 (on strip 1) or 2 (on strip N): the coupled feed's terminating strips |

**Forms** (strip 1 the top one; near is x = 0; N strips in all, the coupled feed's two included):

| `Form` | Ends | Source |
|---|---|---|
| `Interdigital` | strip k shorted at its near end when k is odd, at its far end when even, the other end open; coupled feed: strips 1 and N terminating lines, the port at the end opposite their short | Matthaei, [10.1109/TMTT.1962.1125556](https://doi.org/10.1109/TMTT.1962.1125556); Wenzel, [10.1109/TMTT.1965.1126051](https://doi.org/10.1109/TMTT.1965.1126051) |
| `Combline` | every strip shorted at its near end and a C site at its far end; coupled feed: strips 1 and N have the port in place of the site | Matthaei, *Microwave J.*, vol. 6, Aug. 1963, no DOI |
| `PseudoInterdigital` | the resonating strips in fours, each four two interleaved hairpins: the first and third joined at their far ends, the second and fourth at their near ends, as the paper's board has them; coupled feed: each port on its terminating strip's end beside its neighbour's open end, as an edge-coupled filter's end section is fed, the other end open. No vias | Hong and Lancaster, [10.1109/75.401073](https://doi.org/10.1109/75.401073) |
| `Custom` | `Ends`: two letters per strip, near then far, e.g. `SO OS SO` | — |

**Feeds.** `Coupled`: the ports are strip ends (P). `Tapped`: every strip resonates, and a `PlanLine` `Wf` wide and `Wf`
long leaves strip 1 upward and strip N downward at `Tap` from that strip's grounded end (its short, else its join; the
near one when both ends are), its far end the port. The coupled length is cut at the taps into `PlanCoupledStrips`
sections of the same strips, which cascade exactly (one cross-section, solved once); the tap junction is a node.

**What synthesis must produce.** Exactly these parameters, in SI, on the substrate the technology gives the part:

| Parameter | Meaning |
|---|---|
| `N` | Strips, the coupled feed's two terminating strips included (n + 2 for n resonators); at least 2, 3 with the coupled feed. |
| `W`, `W[k]` | Each strip's width, strip 1 the top one, as MCLINN's: `W[k]` where it differs from `W`. |
| `S`, `S[k]` | The gap below strip k, between strips k and k + 1, as MCLINN's. |
| `L` | Every strip's physical length. The open ends' fringing (Kirschning, Jansen and Koster's Δl) is the model's, so a synthesis that sizes resonators electrically subtracts it; a site end fringes too. |
| `Form`, `Ends` | The end pattern: a preset, or `Custom` and `Ends`. `Ends` is refused with a preset. |
| `Feed` | `Tapped` or `Coupled`. |
| `Tap`, `Wf` | Tapped only: the tap's distance from each outer strip's grounded end, the same for both, and the feed line's width (50 Ω at placement). |
| `C`, `C[k]` | The loading capacitance of strip k's site ends: the value Place Site Parts puts there. |
| `G` | A join past other strips: its wall's clearance from the ends it passes (the paper's g). |

**Pins.** `1`, `2`, then `E1`, `E2`, … on every shorted or loaded end, strip by strip from the top, near end before far.
The names follow the pin count alone, as MWPD's and MLAD's do: `SymbolPortDefs.For` takes a kind and a count, and
some forty callers (net extraction, the generated-cell pin check, Place Site Parts, the renderer) read the names from
there. A count does not say which ends are shorts and which are sites, so the role is the plan's site on the pin, which
the readout lists (`E3: C 1.5 pF`) and Place Site Parts acts on. `EditableSchematic.PortCount` reads N, Form, Feed and
Ends as written (`CoupledArrayPlan.PinCountOf`); an expression in any of them is the default part's five pins, as MWPD's
N is. The catalogue says the count follows those four (`PortCountParameter`), and a netlist drawn back as a schematic
keeps the line's own parameters rather than inferring a count from its nets. The symbol puts 1 and 2 at the sides and the end pins alternately along the top and the bottom, each row as far
from the middle as it is wide, so a shunt part placed on each stands straight out.

**Ends in the model, and why.** Open ends are each one strip's `PlanOpen`. The coupled form exists only for a symmetric
pair (`PlanOpen` with S, MCLIN's modes); an array's neighbouring open ends come in runs of any length and width (a
combline's every far end, a pseudo-interdigital pair's open ends), so pairing them would model some ends one way and the
rest another. Open-end nodes are numbered first of the internal nodes, to be eliminated last. A join's corners, its
wall's coupling to the ends it passes, and a tap's junction are not modelled.

**Shared changes.** `HasSiteFootprint` means "takes a `Footprint` for its site parts" and `SetsSiteSpan` "and its
`Gap` is that land's span" (§3.7), and MCLA is in the first only: a coupled array's sites are shunt and have no span, so
its `Footprint` only chooses the capacitors' land. Form, Feed and Ends are words through the elaborator and Update
Layout, as `Corner` is; Ends drops its spaces on the way, as the netlist does, so LVS reads one word on both sides.

Refusals: `device.coupledarray.*` — `strips-too-few`, `ends-with-form`, `ends-unreadable`, `ports-misplaced` (a P with
the tapped feed, or not exactly one on each outer strip with the coupled one), `join-unpaired`, `groups-of-four`
(pseudo-interdigital with resonating strips not in fours), `tap-ungrounded`, `tap-outside`, `spec-not-positive`,
`name-unknown`; a cross-section MCLINN cannot solve is MCLINN's own refusal.

**Tests.** `CoupledArrayPlanTests` (each form's pattern, and the same pattern as Custom the same plan; pins and sites;
the taps' cuts, the open ends first, the fold's place; every refusal). `CoupledArrayTests`: every form, and a custom
pattern of every end kind, is MCLINN, MLIN and its ends' capacitances wired by hand to 1e-9 (about 1e-15), read from
the part's netlist line; a 0.1 dB, three-resonator interdigital filter designed from Matthaei's closed forms — g-values,
each line's admittance to ground and each pair's mutual, and the widths and gaps whose field-solved characteristic
admittance has them — is the design itself in air (centre within 0.2 %, ripple 0.1 dB), and on 20 mil RO4350B lands
within 1 % of its centre with its ripple band within 8 %, at the 0.7 dB it actually ripples to (microstrip's modes are
not TEM, and the quasi-static model keeps each at its own velocity); a tapped combline's loading C from the textbook's
C = Y·cot θ0/ω0, with Y and θ0 the strip's own with its neighbours grounded, sets its centre within 0.1 %, and 20 % more C
moves it down 7 %; Hong and Lancaster's own pseudo-interdigital board (three groups, 1.27 mm of εr 10.8, their Fig. 2's
dimensions) passes 0.98–1.14 GHz against their 15 % at 1.1 GHz, its centre 4 % low and its width on the paper's, with
the attenuation pole they report just above the band. `CoupledArrayPartTests`: registration, pins following the ends, artwork, Place Site Parts filling a
combline's vias and capacitors, and a via-less pseudo-interdigital group (two interleaved hairpins) built and passing
on the GaAs die.
`F31-coupled-array-interdigital`, `F32-…-combline`, `F33-…-pseudo` and `F34-…-custom` run each form through Update
Layout and LVS with its vias and capacitors placed by Place Site Parts, and one changed parameter on each (`Tap`, `C`,
`L`, `Ends`) is exactly one `lvs.property.mismatch`.

**In the example.** `examples/Planar Filters` holds the tests' interdigital design (coupled feed) and a combline
(tapped, its loading capacitors 0402 parts placed by Place Site Parts), each bench laying the model over its ideal
prototype. The interdigital's vias are 21.8 mm apart, 0.22 λ at 3 GHz, past the 0.1 λ Planar's fitted vertical kernel is
validated to, so its Planar setup turns on `DirectVerticalKernel`, which integrates the kernel directly at any
separation and is slow: seven minutes a point on the Draft mesh and three to six at the 10 cells a wavelength the setup
uses. A coupled feed's port end sits beside its neighbour's shorted end and via, 0.09 mm away, so a 50 Ω line straight
on would touch the via's pad: the cell turns the line away through a 90° MCURVE at the terminating strip's own width
first. The model sits 4.6 % below the 0.1 dB Chebyshev prototype's centre: 2.8 % is microstrip's unequal mode speeds, as
in the test, and 1.8 % the vias' inductance, which ideal shorts leave out. Planar's seven points, 25 minutes on a loaded
machine, put the band near 2.1 GHz, lower still; whether that is the 10-cells-a-wavelength mesh is open. The test's
combline sets its centre and not its band, so the example's starts from it and the Optimizer moves the gap, the tap and
the capacitors to |S11| below −15 dB over 2.3–2.5 GHz; it then holds that band's 0.14 dB Chebyshev prototype's centre
within 0.3 %.

**Possible enhancements.**

1. **The tap's junction.** An MTEE-like junction at each tap, with the strip uncoupled over the feed's width. Why: the
   junction's reactance pulls the end resonators' frequency and the external Q a little, most at a wide feed.
2. **A tap per port.** `Tap[1]` and `Tap[2]`. Why: unequal source and load impedances need unequal external Qs, and one
   `Tap` serves only a symmetric filter.
3. **More ports for multi-line couplers.** P on any end, numbered as pins. Why: an array whose four corner ends are
   ports is a multi-line coupler; the part allows two ports only, the filters' case.
4. **The synthesis seam.** A synthesis that fills N, W/S, L, Ends, Tap and C from a prototype. Why: the tests' helper
   already goes from Matthaei's closed forms to widths and gaps through the field solver; that belongs in a tool, not
   a test.

## 4. What a new topology costs

A new part touches these places; a new option on an existing part touches only the ones it changes.

1. **The plan.** `src/Core/Devices/Microstrip/<X>Plan.cs`, a pure function of the specs and the substrate, with its
   refusals (`device.<topology>.*`). A ring of tees on two runs is `RacetrackRing.Build` (§3.9), a folded line
   `PlanRoute` (§3.8), and a lumped network a `LumpedTopology` table and its values (§3.14).
2. **A section kind**, only if the plan needs a part no plan uses yet: one record in `PassivePlan.cs`, one case in
   `MicrostripPlanModel.Build` and one in `PassivePlanPCells.Draw`. A section that joins no copper (a gap, an open
   end) is also one line in the model's DC islands, and one with a closed form of its own adds it (`MicrostripOpenEnd`).
   The shared local block takes branch (Z) rows, for a part that stamps in that form as MBEND does
   (`LocalAdmittanceBlock`).
3. **The model.** `ComponentModelFactory`: the type name, `_parameterizedTypes` and one dispatch line to
   `MicrostripPlanModel`. `InstanceNetContract` states every planned passive's pins from its plan, with no row of its
   own.
4. **The part.** `SchematicModel.SymbolKind`; `ComponentTypeRegistry`: the entry and its search terms, `TerminalNote`,
   `EngineReference`, the parameter descriptions, `ModelValidity`, `HasNoiseSwitch`, `DefaultParameters`, the token,
   and `NamedParamOptions` for a parameter that is a name; `EditableSchematic.SymbolPortDefs`; `BuiltInSymbols` (the
   glyph); `MicrostripSubstrateInjection` (the kind set); `SymbolArtworkGenerator`; its readout
   (`ParameterEditorViewModel.*Readout.cs`).
5. **Pins that follow a parameter.** The count in `EditableSchematic.PortCount`, `SymbolPortDefs.For` and
   `BuiltInSymbols.Primitives` (§3.1); where two and three pins draw differently, also
   `ComponentTypeRegistry.PortCountParameter` (§3.16), and `NetlistSchematic`'s list of parts whose line keeps its own
   parameters rather than a count inferred from its nets. Pins that follow a word rather than a number go through
   `EditableComponent.LumpedLayout` and `SymbolPortDefs.For(EditableComponent)` (§3.14).
6. **Names and text.** A parameter that is a name or a list (`Corner`, `Form`, `Sections`) has its clause in the
   elaborator (`Elaborator`) and in Update Layout (`SchematicLayoutPlanner`), which keep it as text; LVS then compares it
   as a string.
7. **The layout cell.** `PassivePlanPCells.Generate<X>` and its `PCellRegistry` row; the generator row in
   `Lvs/DeviceType`; the generator in `GroundPourPlanner`'s line set. Its version is 1 unless `PCellRegistry`'s version
   table says otherwise, and a change to its artwork, its own or a generator's it draws through, bumps it there.
8. **Sites** (§3.7). The plan's `Sites`; the kind in `SchematicViewModel.HasSites`; a part whose site parts take a
   `Footprint` in `MicrostripSubstrateInjection.HasSiteFootprint`, and one whose `Gap` is that land's span also in
   `SetsSiteSpan`.
9. **Tests.** The plan against its closed form, the composite against its sections wired by hand, and a
   schematic-to-layout fixture listed in `testdata/schematic-to-layout/designs.txt`, LVS clean with one spec mismatch
   giving one `lvs.property.mismatch`; the records in `LibraryCatalogTests` and `PCellGeneratorVersioningTests` (each
   generator's version and its artwork's fingerprint).
10. **Docs.** An entry in `components.md` under Dividers and couplers or Planar filters, a subsection here, and the
    example's README table; the part's symbol artwork (`--generate-symbols`, its two files only).

## 5. Known limits

Each part's own limits are in its subsection; these cut across parts.

1. **The isolation resistor's component port closes a loop.** The ring joins R2 to R3, so the resistor's two pads are
   one piece of copper. Both component-port builders build a port across such a part as across two conductors, when
   air lies between the pads (`EmPlanarComponentPorts.Construct`; `C3dComponentPorts.Construct`, whose sheet's ends are
   then inferred as a loop's), and warn that the 0 Hz row reads the loop (`em.component-port.across-loop`). So an EM
   run has the resistor's port, and the co-simulation netlist closes it with the 100 Ω. A cut cell instance whose pins
   the copper joins is still refused: its pins are ground-referenced ports, with no gap between two pins to tell a loop
   from a short.
2. **MTEE's and MCROSS's closed forms are calibrated at εr 9.9** and say so on any other substrate; MCURVE's
   effective-radius rule is stated for radii of 3W to 7W, and a low-frequency ring is larger. The warnings reach
   Messages through the part.
3. **Lines side by side are uncoupled unless a plan couples them.** The multi-section divider's pairs run about `Gap`
   apart as two separate lines, MIDC's fingers couple only to their neighbours, and the meandered ring's folded legs and
   MDLY's legs without `Coupled` are separate lines. EM sees their coupling and the circuit does not; on the example
   board Planar and EMerge follow the divider's isolation to a few dB.
4. **Parameters that set the pins must be plain values**: MWPD's and MBPD's `N`, MCLINN's `N`, MIDC's `Fingers`, MCLC's
   `Tandem`, MRRC's `Form`, the lumped parts' `Realization` and `Arm`, MLAD's `Sections`, and MCLA's `N`, `Form`, `Feed`
   and `Ends`. An expression there draws the default part's pins. The catalogue (`circuitrf reference`) lists each part
   at its default terminals, and MWPD's and MBPD's terminals notes say how `N` adds pins.
5. **A multi-section branch-line's outer arms are high.** Three sections need 4.26·Z0 and four 7.40·Z0; in a 50 Ω system
   the first is a line no board draws on 20 mil RO4350B and the second is outside the line model (§3.2).
6. **The Bagley and the tee match only their input.** Their outputs see each other: the Bagley's three-way outputs are
   at −3.7 dB return loss and −9.6 dB coupling to each other on the example board, the tee's at −6 dB.
7. **Wiggly couplers are approximate in the circuit.** The model is the odd-mode length correction alone (§3.10).
8. **The Schiffman C-section's match** is microstrip's: about −12 dB at F on 20 mil RO4350B (§3.11).
9. **The broadside readout solves on the UI thread.** A few cross-section solves, a second or more on a fine stack.
10. **A planned passive's artwork follows its sections' generators.** It draws through MTEE's, MLIN's, MCURVE's and the
    other sections' generators, so a change that bumps one of their versions changes the passive's artwork too and must
    bump the passive's (§4, item 7).

## 6. Possible enhancements

Each part's own enhancements are in its subsection (§3.5, §3.6, §3.12, §3.14 to §3.17); these are the rest.

1. **Coupling between side-by-side lines in MWPD and MIDC.** The multi-section divider's line pairs, and MIDC's fingers,
   each placed as one `PlanCoupledStrips` (§3.6), as an option so that their defaults stay as they are; it needs no new
   model or drawer code. Why: the pairs are two uncoupled lines in the model, which EM sees coupled (§5, item 3), and
   the Lange's non-adjacent fingers couple too, which Ou's equations leave out.
2. **Phase compensation for MCBL.** A first section a few percent longer, solved in the plan. Why: microstrip's odd mode
   is faster than its even mode, so the outputs sit about 16° short of 180° on the example board (§3.3).
3. **An EM cell for MIDC.** A bond-wire jumper in Planar, or drawn wires in 3D. Why: the Lange is checked in the circuit,
   Update Layout and LVS only, since Planar cannot put a jumper across a finger, and the example checks the other
   couplers against EM.
4. **Loop ports on cut cell instances.** A port across a cut cell instance's pins that its copper joins, as a part on
   drawn pads already has (§5, item 1). Why: such an instance is refused today, since its pins are ground-referenced
   with no gap between two of them.
5. **A "Dividers and couplers" palette category.** Why: the planned passives under Microstrip make that list long, and a
   category of their own would make them easier to find.
6. **Coupled ends' own model.** Kirschning, Jansen and Koster's coupled parallel-gap model (§7) for a coupled pair's open
   ends. Why: those ends take the single line's Δl form once per mode (§1), which is not a fit to coupled ends, and they
   set the edge-coupled filters' resonator lengths.
7. **An unequal split for MGPD.** The nodal analysis at F gives one directly: input arms of Z0·√(1 + K²) and
   Z0·√(1 + K²)/K, isolation arms in the ratio K, and the two resistors in parallel K²·Z2²/(Z0·(1 + K²)), the half wave
   tying them. With a source checked against its paper it is one more spec, as MWPD's `K` is. Why: MWPD and MTPD split
   unequally and MGPD does not; the literature's closed forms could not be checked here, and the free choices (Z2, how R
   splits) change the band.
8. **A band for MBLC.** The one free value of four sections trades flatness for lower arms and more band: with the middle
   arm at 2.86·Z0 instead of 1.99·Z0 the outer arms fall from 7.40·Z0 to 4.4·Z0 and, on ideal lines, |S11| and |S41|
   stay under −20 dB over ±35 % of F, against ±27 % when flat; stated as a band, as MWPD's `Band` is. Why: it would bring
   four sections onto the boards that build three.
9. **A Bagley with outputs in phase.** A half-wave line on every other output, planned in. Why: alternate outputs leave
   half a period apart, and an array feed wants them in phase; the cost is length.
10. **The Gysel's N-way form.** Each output's isolation line meeting at one floating node, as Gysel's paper divides N
    ways. Why: high-power N-way combining is what the paper is for; the cost is a crossing part, since like Wilkinson's
    N-way it does not lie flat for three or more outputs (§3.1).
11. **Smooth circuit curves in the example's plots.** A `.cdd` that also reads the cell's own fine sweep. Why: each
    bench sweeps only the EM runs' frequencies, so every marker is a solved point and the circuit line is coarse.
12. **Options together.** MCLC takes one option at a time; the plan composes from the same builders, and the cost is the
    tandem layout taking per-section widths. Why: a tandem of compensated couplers, or of three-section ones, is a real
    design, and the tandem's directivity is the microstrip couplers'.
13. **A compensated Schiffman C-section.** The capacitive form's end capacitor, or a wiggly section, as for the coupler.
    Why: the section's mismatch, about −12 dB at F on a board (§3.11), is the mode-velocity difference those forms
    correct.
14. **The step between coupler sections.** A coupled-line step model. Why: each strip's step is a single line's
    (`MicrostripStep`), which leaves out the coupling across the gap at the step.
15. **EM cells for the options.** Planar MoM runs of a tandem and a wiggly coupler. Why: theirs are the least exact of
    the coupler's circuit models (the tandem's jumpers, the wiggly coupler's odd-mode correction alone), and the example
    checks only the plain coupler.
16. **Bond wires and air bridges from Place Site Parts.** A wire part placed on a jumper site (MIDC's). Why: a jumper is
    the one kind of site Place Site Parts leaves with a note, since a wire part needs its own design.
17. **Die parts sized for a site's value.** On an MMIC or RFIC stack Place Site Parts puts an ideal R, L or C with no
    land; it would put a MIMCAP of the plate area the process's capacitance per area gives, a SPIRAL of the turns its
    inductance model gives, a TFR of the squares its sheet resistance gives, and a die via on a via site. Why: on a die
    the lumped realisations (§3.14) and a combline's loading capacitors (§3.17) are these parts, and today each one's
    geometry is sized by hand against the readout.
18. **A `.cnl`'s `Footprint` cell path relative to its schematic.** A written netlist resolves a cell path against its
    own folder. Why: one written elsewhere keeps the span extraction resolved but warns, since its folder holds no such
    cell.
19. **A broadside section for the coupled-line ring.** One `PlanBroadsideLine` in place of the MCLIN. Why: MRRC's
    coupled-line form needs 1/Zo − 1/Ze = √2/Z0 whatever its coupling (§3.13), which edge coupling on a board reaches only
    from about 65 Ω; MCLC's broadside pair reaches it at 50 Ω on a stack with two signal layers.
20. **Pin names from the instance for MLAD and MCLA.** A ladder's site pins named by site, with a series site's two drawn
    400 apart, and a coupled array's `E` pins named by role (G for a via, C for a capacitor), through
    `SymbolPortDefs.For(EditableComponent)`, the instance's path the lumped realisations take (§3.14), at the cost of the
    callers that still ask by count. Why: every pin after 1 and 2 is named by its order today, so a part dropped on a
    ladder's series site needs a wire, and a pin's role is read from the readout rather than the schematic.

## 7. References

**Line models and methods.**

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012: §7.2, the lossless T-junction divider; §7.3, the
> Wilkinson power divider; §7.5 and §7.8, the quadrature and 180° hybrids; §7.6 and §7.7, coupled-line directional couplers and the Lange coupler. A book, with no
> DOI: [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

> J. Reed and G. J. Wheeler, "A Method of Analysis of Symmetrical Four-Port Networks," *IRE Transactions on Microwave
> Theory and Techniques*, vol. 4, no. 4, pp. 246–252, October 1956.
> DOI [10.1109/TMTT.1956.1125071](https://doi.org/10.1109/TMTT.1956.1125071). The even- and odd-mode method.

> E. Hammerstad and Ø. Jensen, "Accurate Models for Microstrip Computer-Aided Design," *1980 IEEE MTT-S International
> Microwave Symposium Digest*, pp. 407–409. DOI [10.1109/MWSYM.1980.1124303](https://doi.org/10.1109/MWSYM.1980.1124303).
> The static line model the widths are synthesised on.

> M. Kirschning and R. H. Jansen, "Accurate model for effective dielectric constant of microstrip with validity up to
> millimetre-wave frequencies," *Electronics Letters*, vol. 18, no. 6, pp. 272–273, 1982.
> DOI [10.1049/el:19820186](https://doi.org/10.1049/el:19820186). The dispersion λg/4 is measured in.

> M. Kirschning and R. H. Jansen, "Accurate Wide-Range Design Equations for the Frequency-Dependent Characteristic of
> Parallel Coupled Microstrip Lines," *IEEE Transactions on Microwave Theory and Techniques*, vol. 32, no. 1, pp. 83–90,
> January 1984. DOI [10.1109/TMTT.1984.1132616](https://doi.org/10.1109/TMTT.1984.1132616); corrections, vol. 33, no. 3,
> p. 288, 1985, DOI [10.1109/TMTT.1985.1133005](https://doi.org/10.1109/TMTT.1985.1133005). The modes the coupled-line
> synthesis inverts.

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Accurate model for open end effect of microstrip lines,"
> *Electronics Letters*, vol. 17, no. 3, pp. 123–125, February 1981.
> DOI [10.1049/el:19810088](https://doi.org/10.1049/el:19810088). The open end's extension (`PlanOpen`), and the
> radial stub's effective radius (§3.5).

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Measurement and Computer-Aided Modeling of Microstrip
> Discontinuities by an Improved Resonator Method," *1983 IEEE MTT-S International Microwave Symposium Digest*,
> pp. 495–497. DOI [10.1109/MWSYM.1983.1130959](https://doi.org/10.1109/MWSYM.1983.1130959). The square corner's model.

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Coupled microstrip parallel-gap model for improved filter and
> coupler design," *Electronics Letters*, vol. 19, no. 10, pp. 377–379, May 1983.
> DOI [10.1049/el:19830261](https://doi.org/10.1049/el:19830261). Coupled open ends and gaps (§6).

> R. J. P. Douville and D. S. James, "Experimental Study of Symmetric Microstrip Bends and Their Compensation," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 26, no. 3, pp. 175–182, March 1978.
> DOI [10.1109/TMTT.1978.1129340](https://doi.org/10.1109/TMTT.1978.1129340). The mitred corner's chamfer.

> V. K. Tripathi and H. Lee, "Spectral-Domain Computation of Characteristic Impedances and Multiport Parameters of
> Multiple Coupled Microstrip Lines," *IEEE Transactions on Microwave Theory and Techniques*, vol. 37, no. 1,
> pp. 215–221, January 1989. DOI [10.1109/22.20041](https://doi.org/10.1109/22.20041). The N-line section's multiport
> parameters from its modes.

> C. R. Paul, *Analysis of Multiconductor Transmission Lines*, 2nd ed., Wiley-IEEE Press, 2007.
> DOI [10.1109/9780470547212](https://doi.org/10.1109/9780470547212). The modal decomposition the N-line section and
> the MoM quasi-static kernel share.

**Dividers.**

> E. J. Wilkinson, "An N-Way Hybrid Power Divider," *IRE Transactions on Microwave Theory and Techniques*, vol. 8,
> no. 1, pp. 116–118, January 1960. DOI [10.1109/TMTT.1960.1124668](https://doi.org/10.1109/TMTT.1960.1124668).

> L. I. Parad and R. L. Moynihan, "Split-Tee Power Divider," *IEEE Transactions on Microwave Theory and Techniques*,
> vol. 13, no. 1, pp. 91–95, January 1965. DOI [10.1109/TMTT.1965.1125934](https://doi.org/10.1109/TMTT.1965.1125934).
> The unequal split.

> S. B. Cohn, "A Class of Broadband Three-Port TEM-Mode Hybrids," *IEEE Transactions on Microwave Theory and
> Techniques*, vol. 16, no. 2, pp. 110–116, February 1968.
> DOI [10.1109/TMTT.1968.1126617](https://doi.org/10.1109/TMTT.1968.1126617). The multi-section divider.

> U. H. Gysel, "A New N-Way Power Divider/Combiner Suitable for High-Power Applications," *MTT-S International Microwave
> Symposium Digest*, vol. 75, pp. 116–118, 1975. DOI [10.1109/MWSYM.1975.1123301](https://doi.org/10.1109/MWSYM.1975.1123301).

> I. Sakagami, T. Wuren, M. Fujii and M. Tahara, "Compact Multi-Way Power Dividers Similar to the Bagley Polygon,"
> *2007 IEEE/MTT-S International Microwave Symposium*, pp. 419–422, June 2007.
> DOI [10.1109/MWSYM.2007.380477](https://doi.org/10.1109/MWSYM.2007.380477). The polygon divider's analysis; G. Bagley's
> original design is unpublished.

**Hybrids.**

> R. Levy and L. F. Lind, "Synthesis of Symmetrical Branch-Guide Directional Couplers," *IEEE Transactions on Microwave
> Theory and Techniques*, vol. 16, no. 2, pp. 80–89, February 1968.
> DOI [10.1109/TMTT.1968.1126612](https://doi.org/10.1109/TMTT.1968.1126612).

> M. Muraguchi, T. Yukitake and Y. Naito, "Optimum Design of 3-dB Branch-Line Couplers Using Microstrip Lines," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 31, no. 8, pp. 674–678, August 1983.
> DOI [10.1109/TMTT.1983.1131568](https://doi.org/10.1109/TMTT.1983.1131568). With Levy and Lind, the synthesis of
> multi-section branch-line couplers that MBLC's two-section design follows; its arm impedances are derived in §3.2 from
> the even/odd conditions and checked by the circuit model, not taken from a table in either paper.

> S. March, "A Wideband Stripline Hybrid Ring," *IEEE Transactions on Microwave Theory and Techniques*, vol. 16, no. 6,
> p. 361, June 1968. DOI [10.1109/TMTT.1968.1126693](https://doi.org/10.1109/TMTT.1968.1126693). The coupled-line rat-race
> (§3.13).

> K. W. Eccleston and S. H. M. Ong, "Compact Planar Microstripline Branch-Line and Rat-Race Couplers," *IEEE Transactions
> on Microwave Theory and Techniques*, vol. 51, no. 10, pp. 2119–2125, October 2003.
> DOI [10.1109/TMTT.2003.817442](https://doi.org/10.1109/TMTT.2003.817442). Compact rings from artificial lines (§3.12).

> J. He and B.-Z. Wang, "Compact rat-race ring coupler with meander high-impedance transmission line and port impedance
> matching," *The Journal of Engineering*, vol. 2015, no. 8, pp. 252–254, August 2015.
> DOI [10.1049/joe.2015.0102](https://doi.org/10.1049/joe.2015.0102). A rat-race whose arms are meandered (§3.12).

**Coupled-line parts.**

> J. Lange, "Interdigitated Stripline Quadrature Hybrid," *IEEE Transactions on Microwave Theory and Techniques*,
> vol. 17, no. 12, pp. 1150–1151, December 1969. DOI [10.1109/TMTT.1969.1127115](https://doi.org/10.1109/TMTT.1969.1127115).

> W. P. Ou, "Design Equations for an Interdigitated Directional Coupler," *IEEE Transactions on Microwave Theory and
> Techniques*, vol. 23, no. 2, pp. 253–255, February 1975.
> DOI [10.1109/TMTT.1975.1128534](https://doi.org/10.1109/TMTT.1975.1128534).

> N. Marchand, "Transmission-Line Conversion Transformers," *Electronics*, vol. 17, no. 12, pp. 142–145, December 1944.
> A trade magazine, with no DOI: [a scan of the issue](https://www.worldradiohistory.com/Archive-Electronics/40s/Electronics-1944-12.pdf).

> K. S. Ang and I. D. Robertson, "Analysis and Design of Impedance-Transforming Planar Marchand Baluns," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 49, no. 2, pp. 402–406, February 2001.
> DOI [10.1109/22.903108](https://doi.org/10.1109/22.903108).

> E. G. Cristal and L. Young, "Theory and Tables of Optimum Symmetrical TEM-Mode Coupled-Transmission-Line Directional
> Couplers," *IEEE Transactions on Microwave Theory and Techniques*, vol. 13, no. 5, pp. 544–558, September 1965.
> DOI [10.1109/TMTT.1965.1126050](https://doi.org/10.1109/TMTT.1965.1126050). The multi-section coupler.

> J. P. Shelton, J. Wolfe and R. C. Van Wagoner, "Tandem Couplers and Phase Shifters for Multi-Octave Bandwidth,"
> *Microwaves*, April 1965. A trade magazine, with no DOI and no stable online copy we could reach.

> E. Carpenter, "The Virtues of Mixing Tandem and Cascade Coupler Connections," *1971 IEEE G-MTT International
> Microwave Symposium Digest*, pp. 8–9. DOI [10.1109/GMTT.1971.1122878](https://doi.org/10.1109/GMTT.1971.1122878).

> M. Dydyk, "Accurate Design of Microstrip Directional Couplers with Capacitive Compensation," *IEEE MTT-S
> International Microwave Symposium Digest*, 1990, pp. 581–584.
> DOI [10.1109/MWSYM.1990.99647](https://doi.org/10.1109/MWSYM.1990.99647).

> M. Dydyk, "Microstrip Directional Couplers with Ideal Performance via Single-Element Compensation," *IEEE Transactions
> on Microwave Theory and Techniques*, vol. 47, no. 6, pp. 956–964, June 1999.
> DOI [10.1109/22.769332](https://doi.org/10.1109/22.769332).

> R. Phromloungsri, M. Chongcheawchamnan and I. D. Robertson, "Inductively Compensated Parallel Coupled Microstrip Lines
> and Their Applications," *IEEE Transactions on Microwave Theory and Techniques*, vol. 54, no. 9, pp. 3571–3582,
> September 2006. DOI [10.1109/TMTT.2006.881026](https://doi.org/10.1109/TMTT.2006.881026).

> A. Podell, "A High Directivity Microstrip Coupler Technique," *1970 G-MTT International Microwave Symposium*,
> pp. 33–36. DOI [10.1109/GMTT.1970.1122761](https://doi.org/10.1109/GMTT.1970.1122761).

> B. M. Schiffman, "A New Class of Broad-Band Microwave 90-Degree Phase Shifters," *IRE Transactions on Microwave Theory
> and Techniques*, vol. 6, no. 2, pp. 232–237, April 1958.
> DOI [10.1109/TMTT.1958.1124543](https://doi.org/10.1109/TMTT.1958.1124543).

**Lumped realisations.**

> R. W. Vogel, "Analysis and Design of Lumped- and Lumped-Distributed-Element Directional Couplers for MIC and MMIC
> Applications," *IEEE Transactions on Microwave Theory and Techniques*, vol. 40, no. 2, pp. 253–262, February 1992.
> DOI [10.1109/22.120097](https://doi.org/10.1109/22.120097). The lumped branch-line coupler (§3.14).

> W. Bakalski, W. Simbürger, H. Knapp, H.-D. Wohlmuth and A. L. Scholtz, "Lumped and Distributed Lattice-Type LC-Baluns,"
> *2002 IEEE MTT-S International Microwave Symposium Digest*, pp. 209–212.
> DOI [10.1109/MWSYM.2002.1011595](https://doi.org/10.1109/MWSYM.2002.1011595). The lattice balun (§3.14).

**The radial stub.**

> S. L. March, "Analyzing Lossy Radial-Line Stubs," *IEEE Transactions on Microwave Theory and Techniques*, vol. 33,
> no. 3, pp. 269–271, March 1985. DOI [10.1109/TMTT.1985.1132997](https://doi.org/10.1109/TMTT.1985.1132997). The
> radial stub's closed form.

> F. Giannini, R. Sorrentino and J. Vrba, "Planar Circuit Analysis of Microstrip Radial Stub," *IEEE Transactions on
> Microwave Theory and Techniques*, vol. 32, no. 12, pp. 1652–1655, December 1984.
> DOI [10.1109/TMTT.1984.1132907](https://doi.org/10.1109/TMTT.1984.1132907).

**Filters.**

> S. B. Cohn, "Parallel-Coupled Transmission-Line-Resonator Filters," *IRE Transactions on Microwave Theory and
> Techniques*, vol. 6, no. 2, pp. 223–231, April 1958. DOI [10.1109/TMTT.1958.1124542](https://doi.org/10.1109/TMTT.1958.1124542).
> MCRC's Straight, ZigZag and Hairpin test designs.

> E. G. Cristal and S. Frankel, "Hairpin-Line and Hybrid Hairpin-Line/Half-Wave Parallel-Coupled-Line Filters," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 20, no. 11, pp. 719–728, November 1972.
> DOI [10.1109/TMTT.1972.1127860](https://doi.org/10.1109/TMTT.1972.1127860).

> M. Makimoto and S. Yamashita, "Bandpass Filters Using Parallel Coupled Stripline Stepped Impedance Resonators," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 28, no. 12, pp. 1413–1417, December 1980.
> DOI [10.1109/TMTT.1980.1130258](https://doi.org/10.1109/TMTT.1980.1130258). The SIR profile.

> J.-S. Hong and M. J. Lancaster, "Couplings of Microstrip Square Open-Loop Resonators for Cross-Coupled Planar
> Microwave Filters," *IEEE Transactions on Microwave Theory and Techniques*, vol. 44, no. 11, pp. 2099–2109, 1996.
> DOI [10.1109/22.543968](https://doi.org/10.1109/22.543968). The open loops, their couplings and the cross-coupled square.

> R. N. Bates, "Design of Microstrip Spur-Line Band-Stop Filters," *IEE Journal on Microwaves, Optics and Acoustics*,
> vol. 1, no. 6, p. 209, 1977. DOI [10.1049/ij-moa.1977.0029](https://doi.org/10.1049/ij-moa.1977.0029).

> J.-S. Hong and M. J. Lancaster, *Microstrip Filters for RF/Microwave Applications*, Wiley, 2001.
> DOI [10.1002/0471221619](https://doi.org/10.1002/0471221619). Ring resonators, bandstop filters and the
> coupling-coefficient design method.

> P. I. Richards, "Resistor-Transmission-Line Circuits," *Proceedings of the IRE*, vol. 36, no. 2, pp. 217–220, February
> 1948. DOI [10.1109/JRPROC.1948.233274](https://doi.org/10.1109/JRPROC.1948.233274). Lumped elements as commensurate
> stubs, MLAD's Richards and Kuroda designs; Kuroda's identities are textbook material with no DOI.

> G. L. Matthaei, "Design of Wide-Band (and Narrow-Band) Band-Pass Microwave Filters on the Insertion Loss Basis," *IRE
> Transactions on Microwave Theory and Techniques*, vol. 8, no. 6, pp. 580–593, November 1960.
> DOI [10.1109/TMTT.1960.1124801](https://doi.org/10.1109/TMTT.1960.1124801). MLAD's quarter-wave stub filters.

> S. B. Cohn, "Direct-Coupled-Resonator Filters," *Proceedings of the IRE*, vol. 45, no. 2, pp. 187–196, February 1957.
> DOI [10.1109/JRPROC.1957.278389](https://doi.org/10.1109/JRPROC.1957.278389). MLAD's end-coupled resonators and their
> J-inverter gaps.

> G. L. Matthaei, "Interdigital Band-Pass Filters," *IRE Transactions on Microwave Theory and Techniques*, vol. 10, no. 6,
> pp. 479–491, November 1962. DOI [10.1109/TMTT.1962.1125556](https://doi.org/10.1109/TMTT.1962.1125556). The interdigital
> form and the closed forms the coupled array's interdigital test is designed from.

> R. J. Wenzel, "Exact Theory of Interdigital Band-Pass Filters and Related Coupled Band-Pass Structures," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 13, no. 5, pp. 559–575, September 1965.
> DOI [10.1109/TMTT.1965.1126051](https://doi.org/10.1109/TMTT.1965.1126051).

> G. L. Matthaei, "Comb-Line Band-Pass Filters of Narrow or Moderate Bandwidth," *Microwave Journal*, vol. 6,
> pp. 82–91, August 1963. A trade journal, with no DOI; the same design is in G. L. Matthaei, L. Young and E. M. T.
> Jones, *Microwave Filters, Impedance-Matching Networks, and Coupling Structures*, ch. 10, also with no DOI:
> [the book at the Internet Archive](https://archive.org/details/microwavefilters0000matt). The combline form.

> J.-S. Hong and M. J. Lancaster, "Development of New Microstrip Pseudo-Interdigital Bandpass Filters," *IEEE Microwave
> and Guided Wave Letters*, vol. 5, no. 8, pp. 261–263, August 1995.
> DOI [10.1109/75.401073](https://doi.org/10.1109/75.401073). The pseudo-interdigital form.

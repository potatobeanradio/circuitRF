---
title: Thermal: temperature on the 3D model
slug: reference/thermal.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Thermal
lede: The same 3D model that is solved for S-parameters is solved for heat — heat sources, probes, boundaries and contacts in the view, their values in a thermal setup. What a thermal run is, what it models and what it does not, taught through the three thermal examples with their measured numbers.
keywords: thermal, heat, bond wire, overmold, mould compound, runaway, temperature, junction temperature, channel temperature, Rth, thermal resistance, Rth_jc, Rth_ja, junction to case, case temperature, heatsink, heat source, probe, IR, infrared, IR spot, field plate, GaN, SiC, die attach, sinter, solder, thermal interface material, TIM, via field, effective block, contact resistance, interface resistance, symmetry, k(T), conductivity versus temperature, conductive balance, electrothermal, bond wire temperature, Rth matrix, Z_th, thermal impedance, Foster, pulse, duty, radar, Gmsh, mesh, element order
---

A **thermal setup** solves the steady temperature of a 3D view: every solid conducts heat, air does not, and heat enters
where you put a **heat source** and leaves through the faces you hold at a temperature or cool by convection. It is the same
model an EM setup solves — the geometry, the materials and the ports are shared — so one `.c3d` carries its thermal setups
beside its EM ones. What each place is and how to draw it is in {{anchor: drawing-in-3d.html#thermal|The 3D Editor ▸
Temperature}}; this page is what the run does with them, and what three worked examples measured.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/output-wires-dc-along-wire.svg" alt="A gold bond wire in a mould compound, cut along its length: the wire hottest at mid-span, the heat spreading into the mould around it">
  </span><figcaption>What a thermal run shows: a bond wire carrying current inside a package's overmold, cut along its length
  (<em>Thermal Output Wires</em>, 14 A DC for six wires). The wire is coloured from its own solved temperature — hottest at
  mid-span, 85 °C flange below — and the mould compound around it from the 3D field.</figcaption></figure>

**Thermal needs Gmsh**, the mesher Palace uses; circuitRF's own solver does the rest. The first run without Gmsh offers to
install it.

## What a thermal run solves {#solves}

- **Conduction** through every meshed solid, with each material's conductivity k from its record — a table k(T) when the
  material states one, and then a Newton loop over temperature (the run's notes give its steps). Silicon carbide, gallium
  nitride, gold and copper carry tables in circuitRF's generic library; that is why an Rth changes with power.
- **Contacts.** Two touching solids conduct perfectly unless a resistance is stated: a technology's *ThermalInterfaces* for a
  pair of materials (the generic library's GaN/SiC nucleation layer, 3.3E-08 m²·°C/W), or a document's override for one contact.
  A thin bond line — a die attach, a solder layer — is usually best stated this way, as its thickness over its conductivity,
  rather than drawn (see [the mesh](#mesh)).
- **Boundaries**: fixed temperature, convection, or insulated (every face nothing names). Set by right-clicking a face;
  click a boundary's tint (or its row) to edit its kind and values in Properties.
- **Symmetry planes**: model half or a quarter; measures read `SymmetryFactor` for the whole device. A plane is drawn
  hatched where it cuts the model, and its position is edited in Properties — it must stay on the model's extent.

Every run reports its **energy balance** — the heat that went in against the heat that left — in its notes.

**Leaving something out.** Untick an object's, a placed cell's or a **heat source's** **Model** (in Properties, or on its
right-click menu — see [Model](drawing-in-3d.html#model)) to run without it while it stays drawn: the object is not meshed,
and the source puts no power in. The run's notes name what was left out. Anything that still refers to it is refused,
naming both — a heat source spread through or lying in it, a probe reading it, a contact resistance naming it, a boundary on
one of its faces — so a temperature is never read off a model you did not mean to solve. An effective block's own
**Enabled** is its switch, shown in Properties as **Model**.

## Worked example: Die to Heatsink {#die-to-heatsink}

*File ▸ New ▸ Examples ▸ Thermal ▸ Die to Heatsink.* A GaN-on-SiC die (its transistor one 0.8 × 0.25 mm heat-source sheet) on a
copper–molybdenum flange, the flange on a two-layer board with a 5 × 3 field of plated vias, the board on a 100 µm thermal
interface material on a heatsink held at 85 °C. The die attach and the flange solder are contact resistances. `Pdiss` sweeps
from 3 W to 11 W; the run takes about 1 min 17 s and 1.1 GB on an Apple M4 (the Debug build), on 543,980 tetrahedra.
A sweep's variable is picked from the 3D view's VARs and its cell's parameters: to sweep a new name, add it in the
**Variables** panel first (its unit can be **mW** or **W**), and it is offered at once. Its values are set as a frequency
sweep's are, one card per segment: **Single** for one value, **Points** or **Step** for a range, **Lin** or **Log**, and
**+ Segment** for more. The run takes every segment's values together, rising, each once — `250 mW` and 0.5–1.5 W in 5
points is six values. The unit pickers offer the variable's own units; a value without one is in watts for a power.
A sweep changes only what reads its variable. A heat source follows it when its power names it — the power in the setup's
**Sources** row if one is typed there, otherwise the source's own power — so with two sources, give one `Pdis` and the
other a number to sweep one alone. `check` warns when nothing the setup solves reads the swept variable.

| Pdiss | Die top | Rth_jc | Rth_ja |
|---|---|---|---|
| 3 W | 116.2 °C | 5.08 °C/W | — |
| 11 W | 207.9 °C | 5.83 °C/W | 11.18 °C/W |

**What "case" means is a choice.** `Rth_jc` reads the case as the flange bottom's average (143.8 °C at 11 W); against the
flange bottom's hottest point, where a thermocouple under the die would sit, it is 5.42 °C/W. A datasheet's number means one
of these, and they differ by about 8 %.

**An external check.** The heat crosses the interface material in one dimension, so its top must average
85 + 11 × 100 µm / (3 W/(m·K) × 80 mm²) = 89.58 °C at 11 W — and the probe on it reads exactly that.

**The via field as a block.** Enabling the view's effective block over the vias reads the die at 194.0 °C (Rth_ja 9.91 °C/W):
13.9 K cooler than the vias drawn, and in 3 min 10 s rather than 1 min 17 s on this board. The block is an approximation that
runs cool; it pays where there are hundreds of vias.

## Worked example: Channel vs Surface {#channel-vs-surface}

*File ▸ New ▸ Examples ▸ Thermal ▸ Channel vs Surface.* One GaN finger's unit cell — SiC substrate, GaN epitaxy with the library's
GaN/SiC interface resistance, passivation, gate, **field plate**, source and drain — with the finger's heat (0.25 W, 5 W/mm)
in a 0.5 × 0.25 µm channel at the drain-side edge of the gate, the substrate's bottom at 85 °C, and a symmetry plane at the
finger's mid-width. About 3 min 28 s and 2.0 GB, on 216,837 tetrahedra.

The channel reaches 202.7 °C (`Rth_ch` 470.9 °C/W for the whole finger). An **IR spot** probe — a disk on the passivation's
top, straight over the channel, the average an infrared microscope reports — reads 182.5 °C through a 3 µm spot: an offset
of 20.2 K. The field plate hides the channel, and the passivation above it is reached only by heat that spreads. The spot's
size moves the answer more than anything else:

| IR spot | Channel − spot |
|---|---|
| 1 µm | 18.1 K |
| 3 µm | 20.2 K |
| 10 µm | 30.1 K |

So an IR temperature needs its spot size, and the correction to the channel belongs to that spot.

**Order 2 matters here.** The same mesh at element order 1 runs in 12 s but reads the channel at 199.5 °C, the offset at
18.4 K and `Rth_ch` at 458.2 °C/W: 9 % low on the offset. A sub-micrometre heat source needs the curvature order 2 carries.

The workspace's second cell, **Eight Fingers**, is the plan of an eight-finger array (0.25 W a finger): the fourth finger
reaches 105.1 °C and the edge one 101.6 °C, 3.5 K cooler (58,032 tetrahedra; it solves in less time than *One Finger*), because the middle of an array has neighbours on both sides.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/eight-fingers-temperature-top.svg" alt="Eight Fingers seen from above, 1 µm below the surface: eight hot stripes at full length, the middle ones hottest">
  </span><figcaption>Eight Fingers from above, 1 µm under the surface (85 °C base, 88.9 to 104.7 °C over the die). Each finger is
  hottest at its mid-length, and the middle fingers run hottest. Half is solved; the 3D view mirrors the other half.</figcaption></figure>

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/eight-fingers-temperature-section.svg" alt="Eight Fingers in cross-section: heat spreading from the fingers through the SiC into the copper-tungsten carrier">
  </span><figcaption>The same run cut across the fingers at their mid-length (85 to 105.1 °C), close in on the fingers: 100 µm
  of SiC over copper-tungsten, whose bottom, below the picture, is held at 85 °C. The heat spreads sideways in the SiC before it reaches the carrier.</figcaption></figure>

## Rth matrix, Z_th and pulses {#rth}

A setup may ask for the **Rth matrix** across its heat sources — R_ij, the rise of source i's place per watt in source j, with
every boundary made homogeneous so it is a property of the structure — and for the **thermal impedance** Z_th(jω), which is
fitted as a passive **Foster network** per source and written as a `.cnl` you can simulate. A **pulse train** (period, duty)
gives each place's periodic peak, single-pulse rise and average with no transient solve, from Z_th solved at the harmonics
of 1/period. It does not use a fit of the heat that travels from one source to another. Details and the
gestures: {{anchor: drawing-in-3d.html#thermal-rth|The 3D Editor ▸ Rth, Z_th and pulses}}.

In *Eight Fingers* (a half model, so each figure is per watt in the modelled half of a finger), an edge finger's own
resistance is 52.91 °C/W, the fourth finger's 53.17 °C/W, and a neighbour adds 20.52 °C/W. With all eight on, the edge finger
rises 15.84 K and the fourth 19.13 K. A 1 ms, 10 % duty pulse train takes the fourth finger to a peak of 90.71 °C; a single
pulse reaches 90.62 °C, and the average is 85.75 °C. The heat that crosses from the edge finger arrives late, and it is
counted exactly because the pulse is solved at the harmonics of 1 kHz rather than read from a fitted network.

## Back into the circuit {#electrothermal-loop}

A single-tone harmonic-balance run closes the loop between the devices' dissipation and their temperatures when its
directive names the devices and an Rth matrix:

```
analysis HB1 type=hb Tone=2 ToneUnit=GHz MaxHarm=7 ThermalDevices="X1 X2" Rth="52.9 20.5; 20.5 53.2"
```

| Key | Meaning | Default |
|---|---|---|
| `ThermalDevices` | Instance paths in the matrix's order; a nested `X1.Q1` is allowed. With an Rth file, `device=source` pairs (`"X1=F1 X2=F2"`). Absent, there is no loop. | off |
| `Rth` | Rows of numbers in °C/W separated by `;` (one number per device is a diagonal), or a thermal result's `.npy`. | required |
| `ThermalTol` | Converged when no device's temperature moves by more than this, in K. | 0.1 |
| `ThermalMaxIter` | Most outer iterations; each is one harmonic-balance solve. | 20 |
| `ThermalDamping` | α in (0, 1]: each iteration moves the temperatures this fraction of the way to the new estimate. | 1 |

**The loop.** Each device starts at its own temperature (its `Temp`, else the ambient plus `Dtemp`, else the ambient): the
boundary the matrix was solved against. Each iteration solves harmonic balance, reads each device's time-averaged
dissipation P_i at the converged point (V₀I₀ plus half the real part of V_k·I_k* at every harmonic, over its nonlinear
core's electrical ports), and sets T_i ← T_i + α·(T_base,i + Σ_j R_ij·P_j − T_i). The design is elaborated again at the new
temperatures, so every model reads its own, and the solve starts from the last one's waveforms. This is the relaxation
coupling of Wünsche et al. [[1]](https://doi.org/10.1109/92.609870); the fully coupled alternative is Digele et al.
[[2]](https://doi.org/10.1109/92.609867).

**Convergence.** With one device the loop gain is k = R·dP/dT. With α = 1 the loop converges when |k| < 1 and the error
shrinks by k per iteration (Kelley [[3]](https://doi.org/10.1137/1.9781611970944), ch. 4). When P falls with temperature
(k < 0) the plain iteration oscillates, and α = 1/(1 − k) is the best damping. k ≥ 1 is **thermal runaway**: no steady
state exists, the run says so, and that point's `DeviceTemp` is NaN. A run that stops at `ThermalMaxIter` is reported. An
iteration whose harmonic balance did not converge stops the loop.

**No double counting.** A device that heats itself in its own model — a `ComposedFET` with self-heating, or a compiled model
whose thermal node rises — already carries its own R_ii·P_i. The first, isothermal, solve shows which devices do: their
own thermal node rises. For those, R_ii is not added (a note says so, with its value), and the loop adds only the other
devices' heat. Their `DeviceTemp` is the base plus that mutual rise plus their own node's rise. With `SelfHeating=0`, or no
thermal node, the device takes its whole row. A compiled model's thermal pin that reads an absolute junction temperature
and is wired to the design's own network is refused: the design already closes that device's loop.

**A thermal result as the matrix.** `Rth` names a thermal run's `.npy` (its setup with an Rth request), and `ThermalDevices`
pairs each device with its heat source. The matrix is per watt in the modelled part of a symmetric model, so the loop
divides it by the result's `Rth:Symmetry`; a result written before that key existed is refused (re-run the thermal setup).
The matrix is held constant: with k(T) on it is the tangent at the thermal setup's first point, and the run's note says so.

**Results**, added to the harmonic-balance data: `DeviceTemp` (°C) and `DevicePdiss` (W) on the axis `device`, labelled with
the instance paths; `ThermalIter`; and `ThermalResidual` (K). A sweep stacks them per point. The run's note reads, for
example, *Electrothermal: 4 iteration(s), residual 0.03 K; X1 132.4 °C (1.92 W), X2 128.1 °C (1.88 W).* After the loop
converges, one more solve at the final temperatures carries the small-signal sweep and noise, when the directive asks for
them. Multi-tone harmonic balance, load pull, envelope and transient runs have no loop.

1. S. Wünsche, C. Clauss, P. Schwarz, F. Winkler, "Electro-thermal circuit simulation using simulator coupling," *IEEE
   Trans. VLSI Syst.*, vol. 5, no. 3, pp. 277–282, 1997. [doi:10.1109/92.609870](https://doi.org/10.1109/92.609870)
2. G. Digele, S. Lindenkreuz, E. Kasper, "Fully coupled dynamic electro-thermal simulation," *IEEE Trans. VLSI Syst.*,
   vol. 5, no. 3, pp. 250–257, 1997. [doi:10.1109/92.609867](https://doi.org/10.1109/92.609867)
3. C. T. Kelley, *Iterative Methods for Linear and Nonlinear Equations*, SIAM, 1995, ch. 4.
   [doi:10.1137/1.9781611970944](https://doi.org/10.1137/1.9781611970944)

## Conductive balance: current, and bond wires {#electrothermal}

A thermal setup may also state **currents at ports**. The current flows through the model's metal and its bond wires and
heats them — **electrothermal**, in circuitRF's word, and solved by **conductive balance**: one Newton loop over temperature
and potential, with each metal's electrical conductivity σ(T) and each material's k(T) following the temperature. Each
follows it unless its switch on the setup's *Balance* section is off, so the two contributions can be compared one at a time.
For a quick estimate with no mesh, a schematic wBond solves its own wires' temperature from every DC and large-signal run,
with no mould around them — see [wBond ▸ Wire temperature](wbond.html#wire-temperature).

- **Bond wires are solved as one-dimensional elements** along their true 3D centrelines, their area always πd²/4 whatever
  the section their EM model uses, coupled to the pads they bond to and to the mould compound they run through. The
  temperature along each wire is drawn on the wire.
- **Runaway is an answer.** Above a current, no steady state exists between fixed-temperature ends: the run brackets that
  current and reports it rather than failing. A metal hotter than the top of its conductivity table (gold's ends at 1,027 °C,
  just below melting) is past what its material states, and is not taken as a steady state.
- **A pad or a lead is one potential** when its resistance at 20 °C is below 1 % of the least-resistive wire's
  (*Balance ▸ EquipotentialBelow*; 0 solves every conductor's potential in 3D). The run's notes name each conductor, its
  resistance, and which way it went.
- **Ports referenced to ground.** Two ports that each run from a conductor to the flange across an insulating die have no path
  alone — one's current returns through the other. They are solved as a balanced pair: the currents into each conductor group
  must sum to zero (to 0.1 % of the largest), or the run refuses, naming the ports.
- **Harmonic currents** heat the wires only, each harmonic at its own skin-effect resistance, each stated **Peak** or **RMS**
  (never inferred); a port's harmonics are shared among the wires of its array by their inductance. A `.wBond`'s wires are
  shared over the ground plane their `.wBond` states. Wires drawn in the 3D view are shared in free space unless the document states
  a `WireGroundPlane`, either a height (`{ "Z": … }`) or a horizontal conductor face (`"carrier/zmax"`). It is never guessed
  from what lies below the pads, and `check` refuses one that is above a drawn wire.
- **From a circuit**: a setup can take its currents from a harmonic-balance sweep of a schematic whose S-parameter block is
  this view's EM result — pin p is port p — and solve the wires at every drive level, with the circuit's measures beside the
  temperatures. Nothing goes back into the circuit.

## Worked example: Output Wires {#output-wires}

*File ▸ New ▸ Examples ▸ Thermal ▸ Output Wires.* Six 1 mil gold wires, wedge-bonded from a drain pad on a SiC die to a copper package
lead, **all of it embedded in a mould compound — the overmold** — over a copper–molybdenum flange held at 85 °C. The die, its
pad and the lead finger are a layout; the wires are its `.wBond`; the rest is drawn in the 3D view. The mould's glass transition
(150 °C) is every wire probe's *Limit*. Each setup runs in seconds on an Apple M4 (the Release build): `DcSweep` in 24 s, on
123,416 tetrahedra.

**DC, up to runaway.** The six wires share a DC current almost equally, and the centre ones run hottest — the mould between their
neighbours is warmer:

| Idc (six wires) | Hottest wire | An edge wire |
|---|---|---|
| 6 A | 119.3 °C | 116.5 °C |
| 10 A | 195.4 °C | 186.9 °C |
| 14 A | 385.6 °C | 364.4 °C |

Above 16.79 A there is no steady state, and the run says so rather than failing: the last converged point is 16.73 A, with the
hottest wire at 944 °C. At 10 A the switches show what drives it: the hottest wire reads 195.4 °C with both on, 192.9 °C with
k(T) off and 157.7 °C with σ(T) off — nearly all of it is gold's resistance rising with temperature.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/output-wires-dc-across.svg" alt="The six wires seen end-on at 14 A DC, over a cut across the mould: six wires of nearly equal temperature, hot at the top of the loop and cool at the feet">
  </span><figcaption>DC, 14 A: the six wires end-on, over the mould cut across them at mid-span. Each wire is coloured from
  its own solved temperature, hot at the top of its loop and cool at its feet. At DC they share the current almost equally, and the centre ones run a little hotter.</figcaption></figure>

**RF, at 2 GHz.** At RF the current divides by the wires' inductance, and **the edge wires carry the most**: at 8 A peak the edge
wires reach 265.8 °C and the centre ones 198.4 °C; at 12 A, 576.6 °C against 363.2 °C.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/output-wires-rf-across.svg" alt="The six wires seen end-on at 8 A peak RF: the two edge wires much hotter than the four in the middle">
  </span><figcaption>RF, 8 A peak at 2 GHz on 4 A DC, the same view. The two edge wires run hottest: the inductive share gives them
  the most current.</figcaption></figure>

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/output-wires-rf-plan.svg" alt="The same RF run seen from above: six wires at full length, the two outer ones hottest">
  </span><figcaption>The same RF run from above: the six wires at full length, over the mould cut 160 µm above the flange, just
  over the pads. The outer two are the hottest.</figcaption></figure>

**From a power amplifier.** `FromHB` takes its currents from a harmonic-balance drive sweep of the `Amplifier` test bench's schematic — a generic
FET on this view's EM result, into a 5 Ω load — at every drive level. Both ports are referenced to the flange, so they are solved
as a balanced pair. At 28 dBm drive the circuit gives 49.94 dBm from 4.63 A, and the edge wires reach 216.9 °C (the centre ones
173.5 °C); the run takes 12 s, and states when each wire passes its limit:
*"Probe 'w1' reaches its limit of 150 °C at Pin ≈ 13.02 (Pout_dBm ≈ 47.22, Id_A ≈ 3.274, Eff ≈ 40.6)."* Run the `EM` setup first (1 min 28 s and 5.8 GB in Palace at the Draft preset;
its series inductance for the six wires is 226.6 pH at 2 GHz).

**The quick check, with no 3D run.** The `Amplifier Wires` bench drives the same sweep through a wBond component carrying the six
wires of `Pads.wBond`, its temperature solved between 125 °C at the die and 85 °C at the lead
([wBond ▸ Wire temperature](wbond.html#wire-temperature)): the whole sweep takes 0.4 s, and `WireTemp` reads 163.9 °C at 10 dBm,
446.1 °C at 20 dBm and 486.5 °C at 28 dBm. That is hotter than the 216.9 °C above because no heat leaves through a wire's sides —
there is no mould — and from a circuit whose output network is the wires alone, which at 28 dBm gives 51.37 dBm from 5.41 A.

**Checks.** The same row drawn as 3D-view wires (the second cell, *Drawn Wires*) reads 385.6 °C at 14 A and runs away at the same
current. Brief 72's closed form for one isolated wire in air, its ends at the heels' temperature, reads 602.3 °C at the same
current and runs away at 3.21 A per wire: the overmold takes most of the rise. Recomputing the RF share with each wire's hot
resistance moves any wire's current by at most 0.80 %.

**What was traded for speed.** The die pad (0.202 mΩ) and the lead (0.047 mΩ) are solved as one potential each, below 1 % of a
wire's 46.8 mΩ (*Balance ▸ EquipotentialBelow*; 0 solves them in 3D: 47 s, and 386.0 °C for the hottest wire at 14 A). The EM
setup's *Standard* preset takes 7 min 59 s and 8.8 GB, reads 231.2 pH, and moves the edge wire at 28 dBm to 213.3 °C and its
limit to `Pin` ≈ 13.06.

## The mesh, and what a run costs {#mesh}

Each solid is meshed at an element size set by its **thinnest dimension** (at least *MinThroughThickness* elements through it,
2 unless stated), across its whole extent; a heat source's surroundings are refined to its own size, and a mesh region is
refined to the size you give it. So a layer that is thin AND wide is the expensive thing in a thermal model: a 2 µm epitaxial
layer over a millimetre die, or a 20 µm attach over a flange, forces micrometre elements everywhere it reaches.

A **layer** — a box or an extrusion at least 20 times wider than thick: a board's copper and laminate, an attach line — may
take flat elements, *Thin layers* (`ThinLayerAspect`) times wider than deep, 4 unless stated, never fewer than two across it.
Heat crosses a thin layer almost linearly, and what the temperatures need in plane comes from the heat sources' own refinement.
A die or a flange is not a layer and keeps its sizing: flattening those is where the error was. Measured against a mesh with
three elements through every solid: on a copper-laminate-copper stack under a 1 mm source, 4 reads the peak within 0.05 % of the
rise at a seventeenth of the elements; on *Die to Heatsink*'s solids it reads Rth_jc 0.3 % and Rth_ja 0.6 % below the mesh
sized through thickness alone, at a third of the elements. 1 sizes every solid through its thickness, as the shipped examples do.

A whole board meshed one via at a time is still out of reach: its vias are cut out of every layer before a single element is
made. Use an **effective block** over the board ([Drawing in 3D ▸ Temperature](drawing-in-3d.md#thermal)); `check` warns past 100 via barrels.

At order 2, elements bend to follow a curved surface only when the model has one: a cylinder, sphere or curved part drawn in
the 3D view. A placed layout's only curves are its drilled via barrels, and those are meshed with straight sides, as an EM
run meshes them. Bending them made Gmsh spend most of a board's meshing time and moved the temperature by under 0.1 % of its rise.

The remedies, in order:

- state a thin bond line as a **contact resistance** (its thickness over its conductivity) instead of drawing it;
- draw fine detail only where it is — *Channel vs Surface* draws the epitaxy on a 20 µm cell, *Die to Heatsink* does not draw it;
- set *MinThroughThickness* to 1 (both examples do);
- choose **element order** by what you read: order 1 is several times faster, and on *Die to Heatsink* it reads the junction
  2.5 % cool (207.9 °C against 210.9 °C at order 2, Rth_jc 5.83 against 5.99 °C/W and Rth_ja 11.18 against 11.45 °C/W; the order-2 run took 17 min 55 s and 8.3 GB); on *Channel vs Surface* order 2 is
  kept.

`circuitrf explain <view> --analysis <setup>` estimates the tetrahedra, unknowns and memory before anything is meshed, and the
setup's *Mesh ▸ Check* meshes again with every size × 0.7 and reports how far the hottest point and each probe moved — on *Die to Heatsink*,
+0.13 °C (+0.41 % of its rise), in 2 min 57 s. That check refines the same elements; it does not measure the difference between orders.

## What is not modelled {#not-modelled}

- **Radiation.** Heat leaves by conduction to a fixed face and by convection only.
- **RF loss anywhere but the bond wires.** Harmonic currents heat wires; a transmission line's or a package's RF loss is not a
  heat source unless you state it as one.
- **The loop back into the circuit, except through an Rth matrix.** A thermal run's temperatures do not change the
  harmonic-balance solution they came from — not the wires' resistance, not the transistor. Closing the loop takes an Rth
  matrix into a harmonic-balance run ([Back into the circuit](#electrothermal-loop)); a wire's own heating does not go back.
- **Time.** There is no transient solver: a pulse's temperatures come from the fitted Z_th in closed form.

## Is this solved? {#solved}

A thermal result is marked like an EM one: a **circle** on the 3D view's tab and workspace tree row while it matches the
model, and a status line on the setup's card. A thermal run that did not converge carries a star. Each setup is judged on
what it reads: an EM port or another setup never makes a thermal result out of date, unless one of its currents is driven
through that port. The full list is in [3D EM ▸ Is this solved?](em-3d.html#solved).

## From the command line {#headless}

`circuitrf em <view.c3d> --setup <name>` runs a thermal setup exactly as *Run* does, writes `<cell> <setup>.thermal.npy` and the
temperature field beside it, and prints the probes, the measures and (when asked for) the Rth matrix. `check` validates the
places and the setup, and `explain --analysis` reports what the run will do — materials and their k, contacts in force,
boundaries, the sweep, and the estimated size. See {{anchor: cli.html|The command line}}.

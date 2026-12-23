---
title: AN-06 — EM of planar spirals and MIM capacitors
slug: app-notes/an06-em-of-spirals-and-mim-capacitors.html
doc-kind: Application Note
breadcrumb: Docs > App Notes > AN-06 Spirals and MIM capacitors
lede: How to set up a spiral inductor or a MIM capacitor for the planar solver and for a 3D solver, so that the two agree and the answer is the part's. The leads, the port to use in each solver, how far away to keep the air box, the mesh, and what to check before believing the result.
keywords: spiral inductor, MIM capacitor, planar, method of moments, MoM, 3D EM, Palace, EMerge, openEMS, edge port, uncalibrated port, lumped port, wall port, internal port, air box, padding, lead, reference plane, mesh, crossover, air bridge, MMIC, RFIC, best practice, application note
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#short">The short version</a></li>
<li><a href="#solver">Planar or 3D</a></li>
<li><a href="#layout">Draw the part with its leads</a></li>
<li><a href="#ports">Choose the port</a></li>
<li><a href="#planar">Setting up the planar run</a></li>
<li><a href="#three-d">Setting up the 3D run</a></li>
<li><a href="#mim">What changes for a MIM capacitor</a></li>
<li><a href="#meshing">Meshing</a></li>
<li><a href="#compare">Comparing two answers</a></li>
<li><a href="#checklist">Checklist</a></li>
</ol>
</nav>

The spiral in this note is an octagonal coil of three and a half turns on 100 µm GaAs, with a crossover on the second metal.
The capacitor is a 60 µm plate on the same wafer. Distances are given in **substrate
heights**, H, the distance from the line down to its ground plane: here H is 100 µm.

## The short version {#short}

- Start with the **planar** solver. Use 3D to check it, or when the part is not flat.
- Give each port a **straight lead of 3 H**, one width, with nothing beside it.
- Compare **like with like**: a calibrated port against a calibrated port, or an uncalibrated one against an uncalibrated one.
- In 3D, keep the air box **5 H** away on the sides and the top.
- Refine the mesh until the answer stops moving, one setting at a time.
- Leave **Thick metal** on *Automatic*, and the mesh on **Auto**. A spiral or a capacitor is then solved with its real [metal thickness](#thick-metal).

## Planar or 3D {#solver}

| | Planar method of moments | 3D (Palace, EMerge, openEMS) |
|---|---|---|
| Meshes | The metal only | The metal, the dielectrics and the air round them |
| Dielectrics | Flat layers that never end | Any shape, and they can end |
| Metal | Sheets on their levels, joined by vias; or both faces and the side walls, with *Thick metal* | Real thickness when you ask for it |
| Open space | Exact: there is no box | A box whose faces you place |
| Use it for | Spirals, capacitors, lines and matching networks on a wafer or board; every design iteration | A check of the planar answer; thick metal at close spacing, a tall air bridge, a bond wire, a package, a die's edge |

A spiral is mostly flat, so the planar solver suits it. For its Q, the side walls have to be solved too. A new EM setup does that by
itself, with [*Thick metal*](#thick-metal) on *Automatic*. A crossover that stands on tall
posts is worth a 3D check.

## Draw the part with its leads {#layout}

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-spiral-layout.svg" alt="The spiral from above: a straight lead from port 1 at the bottom to the outer turn, the coil, a crossover on the second metal with a via at each end, and a straight lead up to port 2">
  </span><figcaption>The spiral as drawn. Both ports sit on square ends, on opposite sides.</figcaption></figure>

- **Put a straight lead on each side.** Make it 3 H long and one width, with no other metal beside it. The planar solver grows a
  feed of its own, so it does not need this lead. A 3D wall port does, and drawing it once lets both solvers run the same layout.
- **Do not make it longer than that.** A longer lead adds loss and inductance that are not the part's, and it does not make a
  port more accurate.
- **Put the ports on opposite sides**, facing away from each other. Ports side by side couple directly, and no calibration
  removes that.
- **Keep neighbours away from the leads.** A calibrated planar port needs 5 H to metal that carries a port of its own and 2 H to
  metal that does not.
- **End each lead square.** On a round or octagonal coil, bring the last turn into a straight lead before the port.
- **Remember that the leads are in the answer.** In the schematic, compare the EM result with the part's model *plus the same two
  lines*. Never compare it with the part alone.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-spiral-bridge.svg" alt="The crossover close up: the second metal passes over three turns on two vias">
  </span><figcaption>The crossover. Look at this in the 3D view before any solve.</figcaption></figure>

**Check the crossover's height.** The gap between the crossover and the turns under it comes from the technology's stackup, not
from the layout. Open the 3D view and look at three things: the crossover clears the turns, the vias reach both metals, and the
second metal sits at the right height where it is *not* a bridge. Look at the dielectric too: whether it fills the space under the
crossover changes the capacitance. A technology that lifts the whole second metal instead of only
the bridge moves every turn drawn on it.

## Choose the port {#ports}

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-port-types.svg" alt="Side views of four ports: planar edge port, planar uncalibrated port, 3D wall port and 3D lumped port, with what each one leaves in the answer">
  </span><figcaption>Each port from the side: metal in gold, substrate in grey, the source in green.</figcaption></figure>

| Port | Solver | What it leaves in the answer | Use it when |
|---|---|---|---|
| **Edge** | planar | Nothing: calibrated to the end of the drawn metal | You want the part, and the feeds are clear of other metal. The normal choice |
| **Uncalibrated Port** | planar | A small launch | Other metal is too near a feed to calibrate, or you are comparing with a 3D lumped port |
| **Internal** | planar | The path down to ground | A terminal inside the metal that returns to ground. Not for the end of a lead |
| **Lumped** | 3D | The port sheet's own inductance | A first 3D run, or a thin substrate, where the sheet is short |
| **Wall** | 3D | Nothing: calibrated to the wall | The lead can run straight into a side of the box for 3 H |
| **Wave** | 3D | Nothing: fed in the line's own mode | A single line that reaches the box's face, on a low-loss substrate |

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-lumped-port.svg" alt="A lumped port in the 3D view: an upright sheet as wide as the line, from the ground plane up to the end of the lead">
  </span><figcaption>A 3D lumped port: a sheet as wide as the lead, from the ground plane to its underside.</figcaption></figure>

**A lumped port is a piece of metal too.** Its sheet is as tall as the substrate, and its inductance is in series with the part.
On a thin wafer that is small beside a spiral. It is not small beside a capacitor's own inductance, or on a thick substrate. Draw
the sheet exactly as wide as the lead, and end it on the lead's underside and on the ground plane.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-spiral-wall.svg" alt="The spiral with wall ports: each lead runs into a side of the box">
  </span><figcaption>The same spiral with wall ports. The two sides that the leads meet become metal walls.</figcaption></figure>

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-wall-port.svg" alt="A wall port close up: a thin gap between the wall and the end of the lead">
  </span><figcaption>A wall port close up. The source is the short gap between the wall and the lead.</figcaption></figure>

**A wall port is only as good as the line it calibrates against.** The run solves short lengths of your lead to measure the port,
and takes the lead's impedance from its cross-section. If the 3D mesh is coarse, the line it solved is not quite that line, and
every impedance in the answer is scaled by the difference. The run says so in its notes when the two differ by more than 5 %.
When you see that note, refine the mesh at the metal, or use lumped ports.

## Setting up the planar run {#planar}

1. **Mark the ports** as Edge ports with the Port tool.
2. **Leave Boundary cells on Band.** It meshes the slanted and curved sides of an octagonal or round coil as drawn. A staircase
   changes the coil's shape, and refining does not cure it.
3. **Press Mesh before Simulate.** Look at the unknown count, and at how many cells cross a turn.
4. **Leave the mesh on Auto.** With thick metal it puts 2 cells across the narrowest turn and one narrow cell at each edge.
   [Meshing](#meshing) shows a poor mesh and a good one.
5. **Run three frequencies first**: the bottom, the middle and the top of the band. Sweep once those look right.
6. **Check that the notes say *Thick metal* for the spiral's levels.** [One method or the other](#thick-metal) says how a level gets it.
7. **Refine once and run again.** Set *Cells across conductor* to 3. With thick metal, more *Edge cells* do not help. *Cells per
   wavelength* does little here, because the geometry sets the cell size.

More in [The MoM engine](../reference/mom-engine.html): [ports](../reference/mom-engine.html#ports),
[boundary cells](../reference/mom-engine.html#boundary-cells) and
[mesh convergence](../reference/mom-engine.html#mesh-convergence).

### The metal's thickness: one method or the other {#thick-metal}

The planar solver has two ways to account for the metal's thickness. In a new setup **both are switched on, but each metal level gets only
one of them**. They never add up.

| | Wider sheet | Thick metal |
|---|---|---|
| **Setting**, under *Solver options* | *Model metal thickness as wider sheet* | *Automatic*, or the level's own box, under *Thick metal* |
| **What is solved** | A flat sheet, drawn slightly wider until its Z₀ is right | The current on the top, the bottom and the side walls |
| **What comes out right** | Z₀ | Z₀, loss, Q, and the coupling between close turns |
| **Cost** | Almost none | 2 to 3 times the unknowns on the same mesh, but a [coarser mesh](#edge-cells-spiral) is enough |
| **Meant for** | Ordinary board lines | Spirals, capacitors, close coupled lines, stacked metal |

**Which one does a level get?** The run takes the first line that fits:

1. The level's own box is ticked under *Thick metal*: **thick metal**.
2. *Automatic* is on, and the part is small with narrow lines or gaps: **thick metal**, on every metal level of the part. Narrow means that
   most lines or gaps on one of its levels are under 10 times the metal's thickness.
3. *Model metal thickness as wider sheet* is on: **wider sheet**.
4. None of these: a flat sheet as drawn. Z₀ then reads high.

**So a spiral in a new setup is solved as thick metal.** The wider sheet box is ticked too, but it does nothing to that spiral, and you can
leave it as it is.

**To see which one was used, press Mesh and read the notes.** Look for the level's name:

| The note starts with | The level is solved as |
|---|---|
| *Thick metal on 'Metal1' (3 µm)* | Thick metal |
| *Conductor thickness on 'Metal1' (3 µm)* | A wider sheet |
| Neither | A flat sheet as drawn |

- **An older setup has *Automatic* off.** Tick it before you read Q.
- ***Automatic* stays with sheets when *Accelerated solve* is on, or when *Boundary cells* is Conformal.** Thick metal runs with neither. A
  level you ticked yourself is then refused instead, so the run never changes method without telling you.
- **Both take the thickness from the technology's [stackup](../reference/stackup.html#a-conductor-entry)**, in each conductor's **Thickness**. Any value
  above zero counts, so 3 µm gold on a chip is included.

**Why it matters for a spiral.** One coil at 10 GHz: 2.5 turns, 14 µm wide, 10 µm apart, 3 µm gold on 100 µm GaAs. This compares only the
metal models, in a quasi-static solve; the last row is the third on a much finer mesh.

| Metal | L | Q |
|---|---|---|
| Flat sheet as drawn | 1.91 nH | 31.1 |
| Wider sheet | 1.83 nH | 33.0 |
| ***Thick metal*** | **1.70 nH** | **26.9** |
| Faces and side walls, fine mesh | 1.71 nH | 26.7 |

**Stacked metal** is two or more levels joined by vias along the turns. *Thick metal* solves it as one solid conductor, with the via
metal inside it. On a straight stacked track at 10 GHz its loss reads about 10 % low, where flat sheets read about 35 % low.

- **If you tick levels yourself, tick every level of the stack**, and the crossover's level too. *Automatic* does this for you.
- **Keep one edge cell** under *Edge mesh*. [Meshing](#edge-cells-spiral) shows what it does.
- **It takes 2 to 3 times the unknowns on the same mesh,** and it does not run with *Accelerated solve*. Find the shape without it, then tick it for the
  final runs.

More in [Metal thickness](../reference/em-setup.html#metal-thickness).

## Setting up the 3D run {#three-d}

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-spiral-box.svg" alt="The spiral in its air box: the box's sides and top stand five substrate heights from the metal, and the substrate runs to the sides">
  </span><figcaption>The air box at 5 H from the metal on the sides and the top. The substrate runs out to the sides.</figcaption></figure>

1. **Make the 3D view from the layout**, so that an edit to the layout reaches both runs.
2. **Keep the air box 5 H away** on the four sides and the top. This is the setting that is easiest to get wrong on a chip, because
   the part is tiny and any box looks roomy. An absorbing face is not open space to a field this close to it: one height away, it
   lowers the inductance and disturbs the loss. circuitRF uses 5 H by itself when a port reaches the undrawn ground plane. Check
   the padding in the setup anyway, and move the box out once to see that nothing changes.
3. **Put the floor on the ground plane.** The ports return to it.
4. **Let the substrate run to the box**, or draw the die's outline if its edge matters. A substrate cut to the size of the artwork
   is a pillar standing in air.
5. **Set Conductor bands to Solids** when the metal's thickness is close to its spacing. On *Auto*, thin wide metal becomes a
   sheet with no thickness, and the sidewalls that face each other across a gap are gone.
6. **Leave out thin films that cover the whole die**, such as a passivation layer a tenth of a micron thick. They hardly change the
   answer, and they force a layer of tiny elements over everything. Keep the film between a capacitor's plates. A thick film stays,
   and so does one that fills the gap between turns.
7. **Refine at the metal**, not in the air. [Meshing](#meshing) shows what to aim for.
8. **Run one solve at a time**, and check the estimated memory first. Halving the element size at the metal can cost several times
   the memory.

More in [3D EM](../reference/em-3d.html), [Choosing a port](../reference/em-setup.html#choosing-a-port) and
[Wall ports](../reference/em-setup.html#wall-ports).

## What changes for a MIM capacitor {#mim}

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-capacitor-layout.svg" alt="The capacitor from above: a bottom plate wider than the top plate, a large via up to the second metal, and a strap down to the lead">
  </span><figcaption>The capacitor as drawn. The leads and ports are the spiral's.</figcaption></figure>

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-capacitor-plates.svg" alt="The capacitor in 3D: bottom plate, top plate, the via over most of it, and the second metal strapped down to the lead">
  </span><figcaption>The plates. The film between them is far too thin to see at this scale.</figcaption></figure>

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-capacitor-3d.svg" alt="The whole capacitor in 3D with its leads and lumped ports">
  </span><figcaption>The whole part, with lumped ports.</figcaption></figure>

- **Work the capacitance out by hand first**: the film's permittivity times the overlap area, over the film's thickness. The EM
  answer should land close to it, a little high because of the edges. If it does not, look at the stackup before the mesh.
- **The film sets the planar cell size.** The planar solver does not take cells wider than 200 times the gap between two metal
  levels. For a 0.2 µm film that is 40 µm. The run shortens its cells to fit by itself, and a note under **Mesh** says so.
- **In 3D, one layer of elements through the film is enough.** The field in it is uniform. Spend the elements on the leads, the strap
  and the plate's edges instead.
- **The leads matter more here.** The capacitor's own inductance is small, so the leads and the port are a large share of what you
  read. Prefer a calibrated port, or put the same leads in the schematic.
- **Fit C and L together** from two low frequencies. C read at one frequency already has the leads' inductance in it, and it climbs
  toward the resonance.
- **Need only the capacitance?** An electrostatic solve gives it with no ports at all:
  [AN-03](an03-extracting-capacitance.html).

## Meshing {#meshing}

Look at the mesh before you solve. It costs seconds, and most bad answers can be seen in it.

### Two limits: frequency and geometry {#mesh-limits}

A mesh has to be fine enough for two different reasons. **The smaller size wins.**

| | Frequency | Geometry |
|---|---|---|
| The mesh must follow | The wave, and the current crowding to the metal's edges as frequency rises | The shape: the turn's width, the gap between turns, the vias, the film |
| Set by | *Cells per wavelength* (planar), *Largest element (λ)* (3D), at the top of the sweep | *Cells across conductor*, *Edge cells* and *Boundary cells* (planar), *At metal* (3D) |
| It decides on | A long line, a stub, a patch antenna | **A spiral, a MIM capacitor**, and most parts on a chip |

- **The frequency limit alone skips the geometry here.** At 8 GHz the wavelength in GaAs is about 10 mm, so a twentieth of it is 0.5 mm.
  One such cell is wider than this whole coil, whose turns are 14 µm wide with 10 µm between them.
- **Size the mesh from the smallest feature that carries current or holds charge.** List them first: the narrowest turn, the narrowest
  gap, the vias, the plate's overlap. Then check in the mesh that each one is there, with its own cells.
- **A feature smaller than a cell can disappear.** A slanted gap can close, a narrow trace can break, and a small notch can be
  rounded away. The solver then gives a clean answer to a different part.
- **Raising the top frequency still matters.** Current crowds closer to the edges, so the resistance needs narrower edge cells. Refine
  again at the top of the band even when the inductance has settled at the bottom.
- **Remove what does not matter.** A tiny notch or a sliver left by the drawing makes tiny cells and costs memory. Clean it up in the
  layout. Do not count on the mesh to step over it.

### Planar {#mesh-planar}

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-mesh2d-spiral.svg" alt="Two planar meshes of the spiral. Left, poor: square steps along every slanted side, uneven gaps between the turns. Right, good: long cells that follow the slanted sides, small ones only at the corners, with even gaps">
  </span><figcaption>Left: sheet metal, Staircase, 3 cells across, no edge cells. The turns have steps, and the gaps pinch. Right: a new
  setup's own mesh, with thick metal, Band, 2 cells across and 1 edge cell.</figcaption></figure>

| Setting | Spiral | Capacitor |
|---|---|---|
| *Auto* | On | On |
| *Boundary cells* | Band | Band. It changes nothing when every side is square |
| *Cells across conductor* | 2 with thick metal, 3 to check | The same |
| *Edge cells* | [1 with thick metal](#edge-cells-spiral) | The same |

These are what **Auto** chooses when every metal level is [thick metal](#thick-metal). A flat or wider sheet needs more: 4 across to start, 6 to check.

- **Look at the gaps between turns.** They should be even, and as wide as drawn. If cells of two turns touch, even at a corner,
  raise *Cells across conductor*. Look first beside the vias at the ends of the crossover: the mesh uses square steps there, even
  with Band.
- **Look at the edges.** Current crowds to the sides of a turn that face its neighbours, so the narrow cells belong there.
- **Read what Mesh reports.** It warns when the mesh joins metal that is drawn apart, breaks a trace, or leaves a via unconnected. Fix these before
  you solve.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-mesh2d-capacitor.svg" alt="Two planar meshes of the capacitor. Left, poor: a few large cells over the plates and one across each lead. Right, good: narrow cells round the plates' edges and several across each lead">
  </span><figcaption>Left: sheet metal, 1 cell across, no edge cells. Right: thick metal, 2 cells across, 1 edge cell. The middle of the plates can stay
  coarse, because the field there is uniform.</figcaption></figure>

#### What edge cells do for a spiral {#edge-cells-spiral}

**Get the metal right first, then the edge cells.** An edge cell is a narrow cell along each side of a turn, where the current crowds.
How much it matters depends on [how the metal's thickness is modelled](#thick-metal):

- **Thick metal** has side walls, and they carry most of that current. One edge cell brings the resistance within 1 % of a fine mesh, and
  leaving it out costs a few percent on this coil.
- **A sheet** has no side walls. Edge cells help it, but its Q still reads high however many you add.

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-edge-cells-mesh.svg" alt="Four planar meshes of a square spiral. Top: a sheet with three cells across each turn, without and with narrow cells along every edge. Bottom: thick metal with two cells across, without and with one edge cell, with far fewer and larger cells">
  </span><figcaption>A square spiral, 14 µm wide, 10 µm apart, 3 µm gold. Top: a wider sheet, 3 cells across. Bottom: thick metal, 2 cells across.</figcaption></figure>

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-edge-cells-q.svg" alt="Two charts against frequency, four lines each. Q peaks at 34 for a sheet without edge cells, 27 for a sheet with one, and 21 and 22 for thick metal without and with one. Series resistance is lowest for the sheets and highest for thick metal">
  </span><figcaption>The same spiral solved all four ways, 1 to 13 GHz. Dots are solved frequencies.</figcaption></figure>

| Metal | Cells across | Edge cells | Unknowns | Peak Q | Q against a fine mesh |
|---|---|---|---|---|---|
| Wider sheet | 3 | none | 1,457 | 33.7 | 38 to 56 % high |
| Wider sheet | 3 | 1 | 3,031 | 27.3 | 17 to 24 % high |
| Thick metal | 2 | none | 2,875 | 20.9 | 1 to 5 % low |
| ***Thick metal*** | **2** | **1** | **3,597** | **22.0** | **within 1 %** |

The fine mesh is thick metal with 5 cells across and 1 edge cell, 5,560 unknowns, compared at 3, 7 and 11 GHz. It is the
same solver, so the last column tests the mesh, not the solver.

- **Use the last row for a final answer.** It is what a new setup does by itself, with *Thick metal* on *Automatic* and the mesh on **Auto**.
- **Short of memory or time? Drop the edge cell, not the thick metal.** Thick metal without edge cells takes fewer unknowns than a sheet with one,
  and its Q is much closer.
- **Do that only on narrow turns.** This coil's turns are about 5 times as wide as they are thick. On wider metal, leaving out the edge cell can
  read the resistance up to a third high, and the run's notes warn you.
- **More than one edge cell does not help thick metal.** The metal's thickness sets the edge cell's size.
- **A good L does not mean a good Q.** The sheets read L only 3 to 5 % high.

### 3D {#mesh-3d}

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-mesh3d-spiral.svg" alt="Two 3D meshes of the spiral. Left, poor: triangles as long as a whole side of the coil. Right, good: triangles about as long as the turn is wide, on the metal and in the gaps">
  </span><figcaption>Left: the Draft preset. One element runs the length of a side. Right: Standard, with <em>At metal</em> lowered.
  Only the mesh on the metal and on the top of the substrate is drawn.</figcaption></figure>

<figure class="figure fixed"><span class="frame">
    <img src="../assets/fixed/an06-mesh3d-capacitor.svg" alt="Two 3D meshes of the capacitor. Left, poor: four triangles over the top plate. Right, good: small triangles over the plates, the strap and the leads">
  </span><figcaption>The capacitor. Left: Draft. Right: Standard, with <em>At metal</em> lowered.</figcaption></figure>

| What to look at | Aim for |
|---|---|
| Elements along a turn or a lead | No longer than the metal is wide |
| The gap between turns | Elements no longer than the gap is wide, for a final answer |
| The film between the plates | One layer |
| The air far from the metal | As large as the mesher makes them |
| *Element order* | 2. First order needs far more elements for the same answer |

- **Lower *At metal*, not *Largest element*.** The geometry sets the size here, and *Largest element* follows the frequency. That is why
  the Draft preset alone gives the mesh on the left. *At metal* (*At metal and ports* for Palace) puts the elements where the error is.
- **Start coarse, then halve *At metal*** until the inductance stops moving. The capacitance settles first and the inductance and
  resistance later, so watch all three. Halving it can cost several times the memory.
- **A coarse mesh hides its error.** It reads capacitance high and inductance low, so a spiral seems to resonate in nearly the right
  place with both wrong.
- ***Refinement passes*** let the solver refine the mesh by itself where the error is largest. Each pass costs one more solve.

## Comparing two answers {#compare}

- **Start with the simplest pair**: lumped ports in 3D against uncalibrated ports in the planar solver. Neither is calibrated, so
  there is less to go wrong. Move to wall ports once these agree.
- **Compare with the schematic model too**, with the same leads. It takes seconds, and it catches an answer that is wrong by a lot.

- **Match the ports.** A 3D lumped port goes with a planar Uncalibrated Port. A wall port goes with a planar Edge port. Mixing them
  shows you the port, not the part.
- **Match the metal.** Compare *Solids* with the technology's real thickness, or *Sheets* with the planar solver's sheets. A planar
  run with *Thick metal* on compares with *Solids*.
- **Start at the bottom of the band.** There the series branch is the part's R and L, or its C. If those disagree, nothing above will
  agree.
- **Then compare the shunt capacitance** at each end. A box that is too close and a mesh that is too coarse both show up here.
- **Compare reflections as a VSWR** between the two impedances rather than as a difference in S11. A part that is far from 50 Ω can
  hide a large impedance error in a small S11 difference.
- **An inductance far too low is often a short**: two turns that the mesh has joined. **An open circuit at low frequency** is often a
  crossover that does not reach its turn. Look at the mesh for both.
- **Look for negative resistance.** A series resistance that falls to zero or below as frequency rises is not physical. Look at the
  air box first, then at the port.

## Checklist {#checklist}

1. The stackup is right: H, the film's thickness, both metals' heights, and the crossover's gap in the 3D view.
2. Leads: straight, one width, 3 H long, square ends, on opposite sides, nothing beside them.
3. Planar: Edge ports, Band, Auto mesh, even gaps between turns, no warning from Mesh, and a *Thick metal* note for each of the spiral's levels.
4. 3D: elements no longer than the metal is wide, and no thin film over the whole die.
5. 3D: air box at 5 H on the sides and top, the floor on the ground plane, the substrate out to the box.
6. The mesh follows the smallest gap, turn and via, not only the wavelength.
7. The same kind of port on both sides of any comparison.
8. Three frequencies, then one refinement, then the sweep.
9. The schematic it is compared with has the same leads.

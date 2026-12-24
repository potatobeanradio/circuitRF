---
title: Line Calculator
slug: reference/line-calculator.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Line Calculator
lede: A transmission line's dimensions from its impedance and phase, or the impedance and phase from its dimensions.
keywords: line calculator, field solver, microstrip, stripline, coplanar, CPW, CPWG, coaxial, coupled lines, differential, impedance, Z0, electrical length, synthesize, analyze, solder mask, roughness, etch, tolerance, RLGC, Touchstone, taper, radial stub
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#use">Using it</a></li>
<li><a href="#answers">Field solver or formula</a></li>
<li><a href="#board">The substrate and the units</a></li>
<li><a href="#details">Cross-section details</a></li>
<li><a href="#studies">Over frequency, and tolerance</a></li>
<li><a href="#out">Into a schematic or a file</a></li>
<li><a href="#edit">Editing a line already placed</a></li>
<li><a href="#files">Files and pictures</a></li>
<li><a href="#parts">What it calculates</a></li>
<li><a href="#limits">Limits</a></li>
</ol>
</nav>

## Using it {#use}

**Tools ▸ Line Calculator** opens the window, with or without a workspace. Pick the line under **Element**.

- **Synthesize** takes the Electrical values and fills in the dimensions.
- **Analyze** takes the dimensions and fills in the Electrical values.

**Results** always describes the dimensions in the boxes, and follows them as you type. When a line can be sized two ways, as a
coplanar line can by its width or its gap, **Synthesize changes** picks which.

{{ui: line-calculator}}

For a pair of coupled lines, type Ze and Zo, or Z0 and the coupling, or the differential impedance. Each restates the others.
To size a pair for a differential impedance at a gap you have already chosen, set **Synthesize changes** to *W, width*.

## Field solver or formula {#answers}

Results shows two answers side by side, and **Solve with** picks the one Synthesize and Analyze use.

| | Field solver | Formula |
|---|---|---|
| What it is | A solve of the cross-section you see drawn | The component's own model |
| In a schematic | The component with **Field solver** ticked | The component as it opens |
| Solder mask, second layer, etch | Included | Left out |
| Dispersion of a microstrip | Left out | Included |
| Speed | A moment; the old numbers are dimmed until it is done | At once, for most lines |

Use the field solver to size metal for a real board or chip. On a bare substrate the
two normally agree within a few percent; a larger difference means the line is outside what the formula was made for, or the
frequency is high enough on that substrate for dispersion to matter.

## The substrate and the units {#board}

The window opens on the technology of the layout you open it from, or else the workspace's: its substrate height, metal
thickness, εr, tan δ and conductivity, and its length unit. The starting widths are in proportion to that height. With no
technology it opens on 1.6 mm FR-4, in the [length unit chosen in Settings](settings.html). The frequency
opens in the unit chosen there. Changing a box here changes nothing in the technology.

**Length units** puts every length in one unit. Each box also keeps a unit of its own; when they differ, Length units
reads *Mixed*. A unit changes how a number reads, never the line.

A coaxial line has no substrate. **Dielectric** and **Conductor** beside its boxes offer the technology's materials by name, and a placed
COAX keeps the name.

## Cross-section details {#details}

**Cross-section details** holds what a real line has and the formulas leave out. Only the field solver reads it. It opens filled in when
the technology has a dielectric over the metal or a roughness.

| Box | Meaning |
|---|---|
| Above the line | Air, a thin coat that follows the metal, or a flat dielectric. Thickness is measured over the metal. |
| H2, lower layer | A second dielectric between the first and the ground plane. 0 for none. |
| Opening in the plane | The width of a [cut-out](components.html#cutout) in the plane under a microstrip or a grounded coplanar line. 0 for none. With it, H2 is what lies between the opened plane and the next one down; with H2 at 0 there is nothing under the opening. |
| Top narrower by | The etch: how much narrower the metal is at its top than at its foot, both sides together. **W** is the width at the foot. |
| Roughness | RMS height, or peak to valley (Rz) for the snowball model |

A stripline has another dielectric above it instead of a coat. While any of these is set, the formula's column is headed
*Formula, bare line*.

## Over frequency, and tolerance {#studies}

**Over frequency** plots impedance, loss, effective εr or S-parameters between two frequencies. Each curve has its own colour. The formula is dashed where the
component has one. εr and tan δ are taken as given at the Frequency box, and change slowly with frequency from there.
From can be 0. Impedance and effective εr then start at the next step, because a line with loss has no impedance at 0 Hz.

**Tolerance** shows what manufacturing tolerances do to the impedance: one at a time, then together. *RSS* is the likely spread;
*Worst case* has every tolerance at its limit at once. A wider strip takes its extra width from the gaps beside it.

**Electric field** over the drawing shows where the field is strongest. **dB** colours it from 0 to −40 dB, which shows how far it
spreads towards its neighbours. A pair is shown in its odd mode.

## Into a schematic or a file {#out}

**Place Component** and **Place as SnP…** put the line in the schematic last used:

| | Place Component | Place as SnP… |
|---|---|---|
| What it places | The component, with these dimensions | An SnP that reads a Touchstone file, saved where you choose |
| Simulates by | What **Solve with** says, on the schematic's own substrate | The field solver, cross-section details included |
| Changing a dimension | Tune or edit it in the schematic | Change it here and place it again |
| Frequencies | Any | From and To on the **Over frequency** tab. Include the harmonics a harmonic balance run needs. |

A component placed from the field solver has **Field solver** ticked, with the etch and the opening from this window; its solder mask and roughness
come from the schematic's technology. A curve, a taper and the other parts without that box place with their formula.
A component's εr and tan δ hold at 1 GHz, and this window's at its Frequency box: on FR-4 at 2.4 GHz that is about 0.5 % of Z0. See
[Solving a line with its solder mask, etch and cut-outs](components.html#field-solve).

<a id="place-3d"></a>**Place in 3D** draws the line in the 3D view in front: metal, planes, dielectrics and solder mask as solids in one group, as
long as **L**, with a lumped port at each end. It follows the pointer until you click where it goes. Esc leaves it at the origin. Every element with a field solver has it, and COAX, which gets coaxial ports. Materials the technology already has
are used; the Paste dialog offers to create the others.

- The grounds are joined by a wall along each side, where a real one has a row of vias. The two answers then describe one line.
- A line with copper beside it gets that copper round its ends too, and each port lies across the end gap.
- A strip much narrower than it is long needs a finer mesh than a setup starts with: allow a few adaptive passes, or place a shorter
  length. A coarse mesh reads the impedance low.
- A pair stacked on an open substrate (MBCLIN) gets a wall past each end, joined to the plane. Each strip's port lies flat between the strip's end and that wall.

In a pair, one line runs from port 1 to port 2 and the other from port 3 to port 4.

## Editing a line already placed {#edit}

Right-click a line in a schematic and choose **Open in Line Calculator…**. The window opens on that line's dimensions and substrate, with
its name in the title. Change what you like, then press **Update TL1**. Only what you changed is written, as one undo step.

- **The substrate stays the schematic's.** You can try another εr or height here, but **Update** refuses while the substrate differs, and says which boxes.
  **Reset** puts them back. A COAX states its own dielectric and metal, so those are written.
- **A dimension set by a variable** keeps its variable. If you change it here, Update refuses and names the variable to change.
- **Another element** works within its kind, as [Swap Line Type](components.html#swap-line-type) does: MLIN to CPWG, or MCLIN to SCLIN.

## Files and pictures {#files}

- **Export S-parameters…** writes a Touchstone file of the line at its length, field solver and cross-section details included. It
  starts at 0 Hz, so a DC or harmonic balance run can use it. So does the file of **Place as SnP…**.
- **Copy** and **Export…**, on a right-click of the drawing or the plot, make a picture of it, with or without the electric field.
  Copy uses the **Format** and **Text** chosen in [Settings ▸ Copy / Image Export](settings.html#window-capture); Export… writes SVG,
  PDF or PNG. A vector picture draws the electric field in as many colours as **Field bands** says there.
- **Export RLGC…** writes impedance, effective εr, R, L, G, C and loss over frequency as CSV.

## What it calculates {#parts}

| Element | Synthesize finds | Field solver |
|---|---|---|
| Microstrip (MLIN), stripline (SLIN), stripline off centre | Width and length | Yes |
| Coplanar (CPW), grounded coplanar (CPWG), stripline with coplanar grounds (GSLIN) | Width or gap, and length | Yes |
| Coupled lines (MCLIN, SCLIN, GSCLIN, CPWGCLIN, CPWCLIN, MBCLIN, BCLIN) | Width, gap or offset, and length | Yes |
| Coupled array (MCLA, MCLINN) | One width and one gap for all the strips, and length | |
| Coaxial (COAX), with its pin centred or not | Inner or outer diameter, and length | Yes |
| Curved line (MCURVE) | Width, and the radius for the angle turned | |
| Taper (MTAPER) | Both widths, and length | |
| Radial stub (MRADIAL) | Outer radius for a reactance at the feed | |
| Series gap (MGAP) | Gap for a series capacitance | |

The formula is the named component's own model.

## Limits {#limits}

- An answer outside a model's range is refused, and the message says what the line can reach.
- The field solver is quasi-static. The status line says when the substrate is thick enough against the wavelength for that to matter.
- A pair stacked on an open substrate has two unlike strips. Its Ze and Zo are the average pair's; its S-parameters keep the two apart.
- The calculation is for a uniform line. For copper you have drawn, use the [Impedance panel](layout-editor.html#impedance-analysis) or an
  [EM setup](em-setup.html).

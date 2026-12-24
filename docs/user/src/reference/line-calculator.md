---
title: Line Calculator
slug: reference/line-calculator.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Line Calculator
lede: A transmission line's dimensions from its impedance and phase, or the impedance and phase from its dimensions.
keywords: line calculator, field solver, microstrip, stripline, coplanar, CPW, CPWG, coaxial, coupled lines, differential, impedance, Z0, electrical length, synthesize, analyze, solder mask, surface finish, ENIG, HASL, shield, lid, crosstalk, roughness, etch, tolerance, RLGC, Touchstone, taper, radial stub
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

**Tools ▸ Line Calculator** opens the window, with or without a workspace. Pick the line under **Element**, which lists the lines
of one cross-section first and then the shapes: curve, taper, radial stub and gap.

- **Synthesize** takes the Electrical values and fills in the dimensions.
- **Analyze** takes the dimensions and fills in the Electrical values.

A number you type counts when you press Enter or leave the box. **Results** and the drawing then follow it. When a line can be sized two ways, as a
coplanar line can by its width or its gap, **Synthesize changes** picks which.

{{ui: line-calculator}}

The fields of the same pair, solved from the dimensions above and shown in dB with **Arrows** on:

{{ui: line-calculator-fields}}

For a pair of coupled lines, type Ze and Zo, or Z0 and the coupling, or the differential impedance. Each restates the others.
To size a pair for a differential impedance at a gap you have already chosen, set **Synthesize changes** to *W, width*.

## Field solver or formula {#answers}

Results shows two answers side by side, and **Solve with** picks the one Synthesize and Analyze use.

| | Field solver | Formula |
|---|---|---|
| What it is | A solve of the cross-section you see drawn | The component's own model |
| In a schematic | The component with **Field solver** ticked | The component as it opens |
| Solder mask, second layer, etch, finish, shield | Included | Left out |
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

**Import .ctech** fills these boxes, and what lies over the metal, from another technology: one of the open workspace's, one that is built in, or a
file. **Layer** picks the conductor the line is on, among those that have the planes it needs. The dimensions stay as they are, so press
**Synthesize** to size the line for the new substrate. A box you type over keeps your number when you change Element, until you import again or
pick another layer. For a coaxial line the import offers the technology's materials.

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
| Finish, µm | A [surface finish](#finish) on the open metal, and its thickness |
| Shield, over substrate | A flat grounded [shield](#shield) over the line. The tick switches it on and off, and it keeps its height. |
| H2, lower layer | A second dielectric between the first and the ground plane. 0 for none. |
| Opening in the plane | The width of a [cut-out](components.html#cutout) in the plane under a microstrip or a grounded coplanar line. 0 for none. With it, H2 is what lies between the opened plane and the next one down; with H2 at 0 there is nothing under the opening. |
| Top narrower by | The etch: how much narrower the metal is at its top than at its foot, both sides together. **W** is the width at the foot. |
| Roughness | RMS height, or peak to valley (Rz) for the snowball model |

A stripline has another dielectric above it instead of a coat, and no finish or shield. While any of these is set, the formula's column is headed
*Formula, bare line*.

### Surface finish {#finish}

A finish covers the top and the sides of the metal that is open to the air, coplanar grounds included. **W** stays the copper's width. At high frequency the
current runs in the finish first, so a poor conductor there adds loss. Nickel adds the most. With a solder mask or a dielectric above the line the metal is not open, and
there is no finish.

| Finish | Metals over the copper | The thickness is |
|---|---|---|
| ENIG | Nickel, then 0.05 µm of gold | The nickel's |
| ENEPIG | Nickel, 0.1 µm of palladium, then 0.05 µm of gold | The nickel's |
| Immersion silver, immersion tin, immersion gold (DIG) | That metal | That metal's |
| HASL, lead-free | Solder | The solder's |

An organic finish (OSP) is no metal: choose None. The nickel is the non-magnetic kind these finishes use, at 1.4·10⁶ S/m. Real finishes vary, so compare the loss with a measurement
before you rely on it.

### Shield {#shield}

The shield is a flat grounded lid, wide against the line, with air under it. Its height is from the surface of the substrate to the lid. The drawing, the fields, the
impedance and the loss all include it. **Results** then has two more rows:

- **Shield changes Z0 by**: against the same line with no shield. A pair shows its differential impedance, 2·Zo.
- **Shield height for a 1 % change**: how low the shield can go before it moves the impedance by 1 %. To go lower, set the height you want and press **Synthesize** to
  find the width that gives the impedance back.

**Every field solver result includes the shield**: Z0 or Ze and Zo, effective εr, phase and loss. A lid takes some of the field into the air, so it lowers Z0 and effective εr
together, and the same length is then fewer degrees. For a 0.525 mm line on 0.254 mm of εr 3.66 at 10 GHz:

| Shield, over substrate | Z0 | Effective εr | Synthesized W for 50 Ω | Synthesized L for 90° |
|---|---|---|---|---|
| Off | 50.0 Ω | 2.78 | 0.525 mm | 4.50 mm |
| 2 mm | 49.5 Ω | 2.74 | 0.516 mm | 4.53 mm |
| 1 mm | 48.3 Ω | 2.67 | 0.495 mm | 4.60 mm |
| 0.5 mm | 45.1 Ω | 2.50 | 0.443 mm | 4.77 mm |
| 0.3 mm | 40.5 Ω | 2.28 | 0.375 mm | 4.99 mm |

**Synthesize includes it too.** With **Solve with** on *Field solver* and Shield ticked, Synthesize solves the shielded cross-section again and again, in the background, until
the dimensions give your impedance and phase under that lid. Untick Shield to size the line without one. There is nothing else to switch on. The same goes for a
mask, a finish and the other cross-section details.

The **Formula** leaves the shield out of both Analyze and Synthesize, and the window says so while a shield is on. Its column stays the line with no lid.

Coaxial and stripline have planes or a tube around them already, so Shield is greyed for them.

The shield is taken to be the line's own metal, joined to ground all along. The walls of a shield can and its resonances are not in the solve.

## Over frequency, and tolerance {#studies}

**Over frequency** plots impedance, loss, effective εr, S-parameters, or the resistance, inductance, conductance or capacitance per metre, between two frequencies. Each curve has its own colour. The formula is dashed where the
component has one. εr and tan δ are taken as given at the Frequency box, and change slowly with frequency from there.
From can be 0. Impedance and effective εr then start at the next step, because a line with loss has no impedance at 0 Hz.

<a id="crosstalk"></a>**Crosstalk**, for a pair, plots what one line puts on the other over the length **L**, every end in 50 Ω: at the near end (NEXT, S31) and at the
far end (FEXT, S41). For crosstalk between two single lines, choose **Crosstalk, next line**, or the coupled version of the line with the space between them as **S**.

**Crosstalk, next line** and **Crosstalk, next pair** put a second line like this one beside it, its mirror image, **Centre to centre** away. The drawing shows the two. For
a pair the crosstalk is from one pair to the other, differential to differential (Sdd31 and Sdd41). Grounds between them are at zero volts all along, as with closely spaced vias. The impedance
and the other curves stay those of the line alone.

**Tolerance** shows what manufacturing tolerances do to the impedance: one at a time, then together. *RSS* is the likely spread;
*Worst case* has every tolerance at its limit at once. A wider strip takes its extra width from the gaps beside it.

The list over the drawing changes it from the dimensions to the **Electric field** or the **Magnetic field**. The colours show where that field is
strongest, each field in colours of its own, and the legend reads |E| or |H|. **Arrows** adds the direction of the same field: they bend along its lines and are longer where it is stronger. **dB** colours it from 0 to −40 dB, which shows how far it
spreads towards its neighbours. **Air** sets how much air is drawn over an open line; the solve itself has air without end. A pair is
shown in its odd mode. The magnetic field is the one at radio frequencies, with the current on the surface of the metal. Arrows follow the usual convention: E points away from the positive
strip, and H circles it by the right-hand rule for a current coming out of the page. In a pair, strip 1 is the positive one.

Drag the grip under the drawing to make it taller; Results below gives up the room.

### Edit by dragging {#drag}

The pencil over the drawing lets you change the line with the mouse. Everything that can be dragged has a small square on it, and the
boxes follow as you drag:

| Drag | Changes |
|---|---|
| The side of a strip, or of a ground beside it | W, S or G |
| A strip, any way | S for a pair, O for stacked strips, and the height of the substrate under it, or for a stripline the **Offset** from the middle of its planes, up or down. The other strip stays where it is |
| The upper face of a strip | T |
| The substrate's surface, or a plane over a stripline | The height. Stacked strips have a height handle each, which takes its strip past the other. Clear of each other sideways, they can be at one height: see [Strips beside each other](#hs) |
| The shield, the solder mask or other cover, the lower layer, the opening in the plane | Its box under **Cross-section details** |
| The pin of a coaxial line, any way | Offset, which is the same line whichever way the pin is off centre; its edge changes the diameter |
| A second line beside the first | Centre to centre |

A shield, or a stripline's upper plane, stays where it is unless it is what you drag: its own height box changes to keep it there.

<a id="hs"></a>**Strips beside each other.** **Hs** of a stacked pair (MBCLIN, BCLIN) runs from the lower strip's top up to the upper strip's bottom, and it can be zero or
negative once the strips are clear of each other sideways, which takes **O** greater than **W**:

| Hs | The strips |
|---|---|
| More than 0 | One is higher than the other, by Hs of dielectric |
| 0 | One starts where the other ends |
| −T | At the same height: the coupled line with its strips side by side, S = O − W |

For example, with T = 0.035 mm, W = 0.4 mm and O = 0.6 mm, Hs = −0.035 mm is a pair on one layer with a 0.2 mm gap. The part stays the stacked one, and the formula, the
field solver, Synthesize and the part on a schematic all take the same number. While you drag with the magnet on, a strip that is nearly at the other's height settles
there. On an open board the dielectric ends at the bottom of the higher strip, so between 0 and −T the lower strip is partly out of it; a finish goes only on
a strip that stands on the surface. If the strips would overlap, the calculator says so.

The field, both columns of results and the open tab's plot or table follow the mouse. A few lines, such as a coupled coplanar pair, have a formula that takes a second or more; its numbers are grey while they catch up. The picture is as fine as your computer can keep up with, and letting go solves
the line in full. Metal stops before it touches other metal, but keep going and a strip steps past the other one, to its other side, or over or under it when they are stacked. Which side a strip is on, and where a line is along the board, change only the drawing. Esc while dragging puts the line back; at any other time it leaves Edit. The magnet beside the pencil rounds what you drag to two or three digits, in whatever unit the box has.
The scale of the drawing stays as it is while you edit, and **Fit**, beside the magnet, scales it to the line again.
Click **Analyze** to write the result into the electrical boxes.

## Into a schematic or a file {#out}

**Place Component** and **Place as SnP…** put the line in the schematic last used:

| | Place Component | Place as SnP… |
|---|---|---|
| What it places | The component, with these dimensions | An SnP that reads a Touchstone file, saved where you choose |
| Simulates by | What **Solve with** says, on the schematic's own substrate | The field solver, cross-section details included |
| Changing a dimension | Tune or edit it in the schematic | Change it here and place it again |
| Frequencies | Any | From and To on the **Over frequency** tab. Include the harmonics a harmonic balance run needs. |

A component names its **Layer** when the schematic's technology has the same substrate there and it is not the layer a new part takes.

A component placed from the field solver has **Field solver** ticked, with the etch and the opening from this window; its solder mask and roughness
come from the schematic's technology. A curve, a taper and the other parts without that box place with their formula.
A component's εr and tan δ hold at 1 GHz, and this window's at its Frequency box: on FR-4 at 2.4 GHz that is about 0.5 % of Z0. See
[Solving a line with its solder mask, etch and cut-outs](components.html#field-solve).

<a id="place-3d"></a>**Place in 3D** draws the line in the 3D view in front: metal, planes, dielectrics and solder mask as solids in one group, as
long as **L**, with a lumped port at each end. It follows the pointer until you click where it goes. Esc leaves it at the origin. Every element with a field solver has it, and COAX, which gets coaxial ports. Materials the technology already has
are used; the Paste dialog offers to create the others.

- The grounds are joined by a wall along each side, where a real one has a row of vias. The two answers then describe one line.
- A line with copper beside it gets that copper round its ends too, and each port lies across the end gap.
- A [shield](#shield) comes along as the plane over the line, joined to the ground by those walls. An etched strip keeps its shape. A finish and roughness do not come: the metal
  is plain there, so the 3D loss is lower.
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
- **Copy** and **Export…**, on a right-click of the drawing or the plot, make a picture of it, with or without a field.
  Copy uses the **Format** and **Text** chosen in [Settings ▸ Copy / Image Export](settings.html#window-capture); Export… writes SVG,
  PDF or PNG. A vector picture draws the field in as many colours as **Field bands** says there.
- **Export RLGC…** writes impedance, effective εr, R, L, G, C and loss over frequency as CSV.

From a command line, or for an AI agent over [MCP](mcp-server.html), [`circuitrf line`](cli.html#line) gives the same numbers, pictures and files.

## What it calculates {#parts}

| Element | Synthesize finds | Field solver |
|---|---|---|
| Microstrip (MLIN), stripline (SLIN), stripline off centre | Width and length | Yes |
| Coplanar (CPW), grounded coplanar (CPWG), stripline with coplanar grounds (GSLIN) | Width or gap, and length | Yes |
| Coupled lines (MCLIN, SCLIN, GSCLIN, CPWGCLIN, CPWCLIN, MBCLIN, BCLIN) | Width, gap or offset, and length | Yes |
| Coupled array (MCLA, MCLINN) | One width and one gap for all the strips, and length | Always, see below |
| Coaxial (COAX), with its pin centred or not | Inner or outer diameter, and length | Yes |
| Curved line (MCURVE) | Width, and the radius for the angle turned | |
| Taper (MTAPER) | Both widths, and length | |
| Radial stub (MRADIAL) | Outer radius for a reactance at the feed | |
| Series gap (MGAP) | Gap for a series capacitance | |

The formula is the named component's own model. The coupled array's model is itself a numerical solve of the strips' cross-section, so there
is one answer and no **Solve with** choice. It takes a bare substrate: no solder mask, second layer or shield, and no field drawing.

## Limits {#limits}

- An answer outside a model's range is refused, and the message says what the line can reach.
- The field solver is quasi-static. The status line says when the substrate is thick enough against the wavelength for that to matter.
- A pair stacked on an open substrate has two unlike strips. Its Ze and Zo are the average pair's; its S-parameters keep the two apart.
- The calculation is for a uniform line. For copper you have drawn, use the [Impedance panel](layout-editor.html#impedance-analysis) or an
  [EM setup](em-setup.html).

---
title: Line Calculator
slug: reference/line-calculator.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Line Calculator
lede: A transmission line's dimensions from its impedance and phase, or the impedance and phase from its dimensions.
keywords: line calculator, microstrip, stripline, coplanar, CPW, CPWG, coaxial, coupled lines, impedance, Z0, electrical length, synthesize, analyze, taper, radial stub
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#use">Using it</a></li>
<li><a href="#board">The board and the units</a></li>
<li><a href="#parts">What it calculates</a></li>
<li><a href="#limits">Limits</a></li>
</ol>
</nav>

## Using it {#use}

**Tools ▸ Line Calculator** opens the window, with or without a workspace. Pick the line under **Element**.

- **Synthesize** takes the Electrical values and fills in the dimensions.
- **Analyze** takes the dimensions and fills in the Electrical values.

**These dimensions give** always describes the dimensions in the boxes, and follows them as you type. When a line can be
sized two ways, as a coplanar line can by its width or its gap, **Synthesize changes** picks which.

{{ui: line-calculator}}

For a pair of coupled lines, type either Ze and Zo, or Z0 and the coupling. Each restates the other.

## The board and the units {#board}

The window opens on the technology of the layout you open it from, or else the workspace's: its substrate height, metal
thickness, εr, tan δ and conductivity, and its length unit. The starting widths are in proportion to that height. With no
technology it opens on 1.6 mm FR-4, in the [length unit chosen in Settings](settings.html). The frequency
opens in the unit chosen there. Changing a box here changes nothing in the technology.

**Length units** puts every length in one unit. Each box also keeps a unit of its own; when they differ, Length units
reads *Mixed*. A unit changes how a number reads, never the line.

## What it calculates {#parts}

| Element | Synthesize finds |
|---|---|
| Microstrip (MLIN), stripline (SLIN) | Width and length |
| Coplanar (CPW), grounded coplanar (CPWG) | Width or gap, and length |
| Coaxial | Inner or outer diameter, and length |
| Coupled lines (MCLIN, MBCLIN, BCLIN) | Width, gap or offset, and length |
| Coupled array (MCLA, MCLINN) | One width and one gap for all the strips, and length |
| Curved line (MCURVE) | Width, and the radius for the angle turned |
| Taper (MTAPER) | Both widths, and length |
| Radial stub (MRADIAL) | Outer radius for a reactance at the feed |
| Series gap (MGAP) | Gap for a series capacitance |

Where a component is named, the numbers are that component's own model, so a line sized here simulates as it was sized.
The coplanar line with no ground below and the coaxial line have no component of their own.

## Limits {#limits}

- An answer outside a model's range is refused, and the message says what the line can reach.
- MBCLIN, BCLIN and the coupled array are solved from their cross-section. The results are dimmed while that runs; an array of
  many strips takes a second or two.
- The calculation is for a uniform line. For copper you have drawn, use the [Impedance panel](layout-editor.html#impedance-analysis) or an
  [EM setup](em-setup.html).

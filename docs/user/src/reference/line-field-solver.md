---
title: Line Field Solver
slug: reference/line-field-solver.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Line Field Solver
lede: A PCB line's cross-section, solved as a field problem: impedance, effective permittivity, loss and S-parameters, with the drawing of the line beside the numbers.
keywords: Line Field Solver, transmission line, microstrip, stripline, coplanar, CPWG, Z0, impedance, RLGC, cross-section, solder mask, goal seek, Touchstone
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#what">What it is</a></li>
<li><a href="#open">Opening it</a></li>
<li><a href="#specify">The specification</a></li>
<li><a href="#results">What a solve returns</a></li>
<li><a href="#seek">Goal seek, tolerance and sweep</a></li>
<li><a href="#export">Saving and export</a></li>
</ol>
</nav>

## What it is {#what}

**Line Field Solver** (Tools ▸ Line Field Solver…) solves one PCB transmission line from its
cross-section. You pick the structure, type the board and the copper, and the window solves the
2D field. It reports the impedance, the effective permittivity, the delay and the loss, and it
draws the cross-section with the dimensions you entered.

It is a field solve of that cross-section. **Line Calculator** (Tools ▸ Line Calculator) answers a
different question: it evaluates the closed-form formula the schematic part uses. Use this window
when the stack, the coating, the etch or the coupling is the thing you need the impedance of.

{{ui: line-field-solver}}

## Opening it {#open}

**Tools ▸ Line Field Solver…** opens the window. It solves as soon as it opens, and it solves again
when you leave a box. **Solve** on the toolbar runs the same solve immediately.

The line list is grouped. **Find** filters it by name, and **Group** keeps one family. Picking a
line redraws its cross-section at once, with that line's own dimensions. **Units** is the unit the
dimension boxes are typed in. Changing it rescales the boxes.

A structure that can carry a solder mask has a **Coating** switch. On, the mask covers the trace
and the dielectric, and **Mask tan δ** is the mask's loss tangent.

## The specification {#specify}

Each card is one part of the line.

- **Geometry** shows only the dimensions that structure uses, in the order they are drawn. A length
  box carries the unit beside it. A permittivity box has no unit.
- **Dielectric** is the loss tangent, the dispersion model, and the frequency the datasheet values
  are quoted at. Wideband Debye keeps εr and tan δ causal across the sweep. Constant holds them flat.
- **Conductor** is the conductivity, the roughness model, and the RMS roughness of the faces the
  model uses. **Internal impedance** turns on the filament model below the skin-effect crossover.
- **Sweep** is the frequency range, the number of points, and the line length used for the
  S-parameters. Changing the length reuses the field solution.

Units sit beside the box, in the regular face. They are not part of the number you edit.

## What a solve returns {#results}

The strip above the drawing shows Z0, εeff, delay and loss. The cross-section draws the copper, the
dielectric and the ground, with the entered dimensions outside the board.

The lower pane has the results table, the impedance, the loss, the S-parameters, the RLGC values
and the yield corners. A coupled pair reports the modal impedances as well as the single-ended ones.

## Goal seek, tolerance and sweep {#seek}

**Goal seek** varies one dimension until the impedance meets the target, at the frequency you set.
**Tolerance** solves the manufacturing corners and reports the RSS and the worst case. **Sweep**
plots the impedance from half to twice the chosen dimension.

## Saving and export {#export}

**Save setup** writes the line as a file, and **Open setup** reads one back. **Copy** puts the RLGC
table on the clipboard. **Export Touchstone** writes the line's S-parameters. **Export RLGC** writes
R, L, G, C and the loss split, per frequency, as CSV. **Place component** puts an S-parameter block
for this line on the active schematic.

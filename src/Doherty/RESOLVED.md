# `src/Doherty` — findings

## DOH-2 — the evaluator library (2026-12-17)

**Which peaking law each of the note's numbers used.** §5.3, §6.3 and §6.6 were computed with the peaking current linear
from turn-on and a DC current of 2/π of it (`ConductionLaw.Linear`). §9.2 and §11.3 used the conduction-angle law
(`ConductionLaw.ClassC`). At the break point the two agree; between it and full drive the class-C device draws less DC, so
an average efficiency differs by a point or so. A gate that reproduces a note value must use that value's law.

**A quarter-wave line at its own frequency has D = 0**, so the textbook node solve (dividing by each path's D) only works
because cos(π/2) is not exactly zero in floating point. `StarNetwork` solves the node voltage, each path's current into the
node and the termination voltage as one linear system instead, which has no such division.

**The swing limit (D-6)** reduces each current to the largest value, at or below what the drive asks for, that keeps its
own drain within its limit given the other currents, damped by half and repeated until nothing moves. It is only entered
when a drain would pass its limit, so a point inside the limits is exactly the linear solve. In §9.2's amplifier it acts at
about half of a 21 × 50 grid, mostly above the break point off centre.

**§6.6's "equal currents, 0.50 Ropt, constant" row is the best of four realisations**: the two phase branches, each with
the peaking line alone or followed by two quarter-wave lines. Taken alone, the first branch with the line alone gives
56 / 41 / 47 % for B3 + B1, B3 + B1 + B7 and low band; the table's 56 / 47 / 48 % takes the best of the four in each
column. The other rows are one realisation each.

**Headroom is flagged against D-5's peak tolerance (1 dB by default)**, not against 0 dB: a lossless design reads a few
hundredths of a dB short of the specified peak at band centre, and a 0 dB flag would mark every point. In §9.2's
amplifier it marks 1805 MHz (−1.5 dB) and 2690 MHz (−2.8 dB).

**The HB cross-check's devices** are SDD current sources gm·softplus(vg/s)·tanh(vd/k). With k = 0.5 V, HB is 2.4 points
below the evaluator at band centre (76.1 % against 78.5 %); with k = 0.05 V it is 0.3 points below. The knee is the
difference. Each HB solve prints the lossless quarter-wave line's DC warning to stderr; it is harmless.

## DOH-4 — target and architecture (2026-12-18)

**The note's §9.2 table was centred at 2.2 GHz.** The midpoint of B3 + B1 + B7 (2247.5 MHz) gives 406 / 560 / 631 / 560 /
406 W; 2.2 GHz gives the table's 443 / 582 / 627 / 529 / 333 W exactly. Reproducing it needs the centre typed.

**The 0.78 dB class-C step (main at P3dB, peaking not compressed) is not reproduced** by current clipping alone: 0.72 dB
holding the peaking device's drive, 0.98 dB holding its current ratio. The other four cases match, so the tool offers only
"neither" and "both at 3 dB".

**The die plan's one-die-per-device table needs dies above 50 mm**, which the note's own text says are not proposed. The
cap is a parameter, default 50 mm; lifting it reproduces 7 / 6 / 6 sizes.

**A `JsonNode` has one parent.** `a["x"] = a["y"] = node` throws when the second assignment re-parents the node; the
plugin's first reply was an error and the panel stayed empty. Give each key its own value.


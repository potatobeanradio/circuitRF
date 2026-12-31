---
title: AN-07 — Tuning a power amplifier on 3D EM results
slug: app-notes/an07-tuning-an-amplifier-on-3d-em.html
doc-kind: Application Note
breadcrumb: Docs > App Notes > AN-07 Tuning on 3D EM
lede: An amplifier designed on line and wire models loses power, gain and efficiency the first time its board, package and bond wires are solved in 3D. How to set up a solve that is quick and still right, what to check before changing the design, and the order of tuning that gets the performance back.
keywords: 3D EM, tuning, optimize, optimization, retune, rematch, Doherty, power amplifier, GaN, LGA, laminate, DFN, leadless, flange, bond wire, wBond, landing, EMerge, mesh, extrapolation, MeshExtrapolation, lumped port, de-embedding, InterpDomain, harmonic balance, DPD, stability, shield, AI, agent, best practice, application note
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#short">The short version</a></li>
<li><a href="#start">Before the first solve</a></li>
<li><a href="#solve">A solve that is quick and still right</a></li>
<li><a href="#twice">Check first: is anything counted twice?</a></li>
<li><a href="#moves">What really changes in 3D</a></li>
<li><a href="#order">The order to tune in</a></li>
<li><a href="#search">If you write your own search</a></li>
<li><a href="#after">Stability, DPD and the shield</a></li>
<li><a href="#machine">Memory and time</a></li>
<li><a href="#checklist">Checklist</a></li>
</ol>
</nav>

The numbers here come from four 48 V GaN Doherty amplifiers taken from equations to 3D: a laminate module with a driver, two leadless packages (combiner on the board, combiner in the
package), all three at 3.4 to 3.6 GHz, and a flanged package of about 500 W at 2.1 GHz. The [Doherty Designer](../reference/doherty-designer.html#em3d) does most of these steps with its buttons. The note is for
understanding what they do, and for any other amplifier.

## The short version {#short}

- Solve everything between the transistors' pads and the connectors. Keep the transistors and chip parts out, each on a port of its own.
- Solve on **two meshes** and extrapolate. One mesh of a size that fits is often not enough.
- Before tuning, look for what is **counted twice**. That was the largest part of the first loss, more than anything wrong with the design.
- Compare the **loads at the dies**, not S-parameters.
- Tune **what changes no metal first**: chips, capacitors, gate voltages. Then bond wires. Board lines last.
- Judge the result on wires **as drawn**, on the placed schematic, run by itself.
- Keep the equation version. A design tuned on one model reads poorly on the other.

## Before the first solve {#start}

- **Use real capacitors in the circuit.** A design made with ideal board capacitors lost 7 dB of gain in 3D, because nothing in it had allowed for 0.4 to 0.6 nH in each chip.
- **Tell each wire array what it stands on.** Set its *Landing*: *Die or chip* where the foot is on a die or a chip capacitor, *Line or lead* otherwise. Without it the wire's own inductance reads 6 to 16 % low, more in a laminate
  module, and the gate to drain coupling is mostly missing.
- **Compare the circuit with itself.** If you join the 3D block up yourself, first write the circuit's own line, via and wire models into a file with the same ports, and run the bench on that. It must give the circuit's numbers. This tests the
  port order and the corrections, with nothing solved.

## A solve that is quick and still right {#solve}

| | Leadless package and board | Laminate module | Flanged package and board |
|---|---|---|---|
| Divided | package, input board, output board | never | package, input board, output board |
| Element size at metal | 0.8 mm | 0.40 and 0.25 mm | 1.6 and 2.56 mm; boards 0.8 and 1.28 mm |
| Time | 1.5 to 2.5 min | 1.5 to 2 min | about 3 min |
| Memory | 7 to 8.5 GB | 8 to 9 GB | 6 to 9 GB |

- **Two meshes, extrapolated.** Set `MeshExtrapolation` to 1.6 in the [EM setup](../reference/em-setup.html). The error falls in proportion to the element size at metal edges, so two meshes tell what a mesh of zero size would give. On a 3 Ω board, meshes whose
  S-parameters agreed within 0.01 gave back-off efficiencies from 50 to 58 %; extrapolated, they agreed within half a point.
- **Three harmonics are enough** at 3.5 GHz. Against six it was 0.06 dB and 0.2 points, for half the solving.
- **Ports are sheets under the ends of lines**, one at each chip's gap, and one from each die pad down to what the die stands on. Wave ports side by side couple to each other, and the result was not passive.
- **Bond wires**: *Ribbon per array* for the rounds of tuning, *As drawn* for the numbers you report. A module's few wires can be as drawn from the start.
- **Air**: 8 to 14 mm from metal to the absorbing walls. Closer, the walls take power that is not lost. The air costs little memory.
- **Ground**: a field of vias under the exposed pad, not one via for the pin.
- **Draw one piece of metal as one piece.** A die land, its bar vias and the ground below, as one block, took half the elements away and moved nothing. Leave out films of a micrometre.
- **One solve or a divided one.** One solve is the default and the better answer where the memory allows it. Dividing a packaged design at its leads, two to four board heights out, moved the loads by a VSWR under 1.05 for the leadless package and
  up to 1.11 for the wide flanged lead. Do not divide a dense module: the halves looked right and still read 0.8 dB too much gain.
- **Set `InterpDomain` to `RI`** on the S-parameter block. Between 0 Hz and the first solved frequency, magnitude and phase do not interpolate well, and the bias network and the signal's envelope live there.

## Check first: is anything counted twice? {#twice}

The 3D result contains things the models of the parts also contain. Left in twice, they cost up to 6 dB. The Designer takes them off; in a bench of your own you must.

| What | Why it is there twice | Size |
|---|---|---|
| A chip on the board | Its catalogue inductance is that of the mounted part. The solve has the strip of lands and gap | 0.4 to 0.5 nH |
| A pad on a die | The solve has the pad over the back of the die; so do the transistor model and the capacitor's value | 0.16 to 1.5 pF |
| Open line ends where two blocks join | Each has its own end fringe | under half a board height of line at each end |
| Package leads | They are in the solve, and in the package's `L` and `C` | set both to 0 |

Take a line's extra length off as a small negative L and C, not as a line of negative length: an envelope run cannot step such a line.

## What really changes in 3D {#moves}

- **Mismatch, not loss.** Network losses agreed within a fraction of a point. The main transistor's load was up to a third off at full power.
- **Leads are longer than their library figure**, by 0.4 to 0.45 nH in a leadless package on a 0.5 mm board. The return current has to run down the lead frame and the board and up the vias.
- **Every land has capacitance to ground**: about 0.1 pF for an 0603 on a 0.5 mm board, 0.08 to 0.15 pF on 0.1 mm laminate. Every via adds 0.15 to 0.3 nH there. Shunt capacitors therefore come out 5 to 30 % smaller than the circuit asked for.
- **Rows of wires couple more**, drain to shunt by a quarter to a third in the flanged package. Most of the lost power came from that, through the peaking transistor's second harmonic.
- **A dense module's output couples back to its gates.** No load shows it; only the gain does.

## The order to tune in {#order}

1. **Solve, simulate, and look at the loads** at each die, as a VSWR against the circuit's, at the fundamental and the second harmonic, at back-off and at full power.
2. **Tune chips, capacitors in the package and gate voltages** with every solve in place. Nothing is solved again. In the module this was enough.
3. **Free the bond wires with them**, in the same search. Wires tuned alone end in a corner the chips do not get out of. Wire loops have limits: give the search the lowest and highest loop that can be bonded, or it will count on one that cannot be made.
4. **A row already at its lowest loop needs more wires**, one at its highest fewer. Change the count, then search again.
5. **Move board lines last**, and solve again after it. Until then a new line is only a forecast, and forecasts were 1 to 2 points hopeful.
6. **Solve again, only what changed**, and repeat. Two or three rounds were usual.
7. **Final solve with the wires as drawn.** Expect a few tenths of a dB and up to a point of efficiency against ribbons.
8. **Choose the peaking gate voltage at the end, with a DPD run.** The power sweep alone prefers a deeper class C; the corrected ACLR was 10 dB worse there.

**What it gave**, worst in the band. Peak power is at full drive, efficiency over a modulated signal; the module's is its final stage alone.

| | First 3D result | After tuning on 3D |
|---|---|---|
| Laminate module | 48.6 dBm, 47 % | 49.1 dBm, 54 % |
| Leadless, combiner on the board | 48.3 dBm, 37 % | 49.0 dBm, 54 % |
| Leadless, combiner in the package | 45.5 dBm, 34 % | 49.2 dBm, 55 % |

**What it did not give.** The flanged amplifier stayed 0.4 to 1.1 dB below the peak power its equations gave, and up to 0.7 dB short of its goal. When the drain wires cannot be shortened further, the answer is another number of wires, a larger die or another layout, not
another search.

**Keep two versions.** The same placed design read 54 % on 3D and 33 % on equations. A search on both models at once found a compromise that was worse on each. Tune one version for each, and judge each on its own model.

## If you write your own search {#search}

- **Space the drive levels closely where the output is low.** Seven even steps read efficiency over a signal 1 to 5 points low, and the search then works against an error of its own. Fourteen levels, closer together at the low end, are within 0.02 points.
- **Sweep past full drive**, or the peak reads 0.2 dB low.
- **Make the gain at the lowest level a goal.** Without it the search takes the main gate towards pinch-off: 0.2 points better in the sweep, 5 dB worse in ACLR after DPD. Leave about 0.5 dB of peak power over what the signal needs, too: DPD does not get the last few tenths.
- **Put stability in the cost**, with the peaking transistor in class AB and class C.
- **Search widely, then finely.** A gradient search stopped 3 points short on the module; a covariance search from the same start found them.
- **A failed simulation is a bad result.** A comparison with `<` keeps a trial that returned no number.
- **Quote the placed schematic, run by itself**, never the search's own table. Look at the loops in the solved view as well, not only at the ones you asked for.

## Stability, DPD and the shield {#after}

- **Judge stability with the wires as drawn**, or one ribbon a wire. One ribbon an array has more loss at high frequency, and hid a peaking path that was not stable.
- **Gate resistance is the knob to use after the last solve.** It moves no metal. More of it buys stability for a few tenths of a dB of gain or peak power; where a path is stable anyway, less gives it back.
- **DPD on solved blocks**: use *DLA* learning. *ILA*, which worked on the circuit, ran away on two of these designs. If what is left is flat over the whole band, raise the sample rate before anything else: twice the rate gave 3 dB on a line-up.
- **A signal's peak has to fit the solved amplifier**, not the one on equations. Check peak power against average power plus the crest before a long run.
- **Under a shield, solve again.** Power and efficiency hardly change, but a leadless amplifier that was stable in the open was not with a cover 3 mm above the board, near 5.7 GHz. At 6 and 10 mm it was. See [A shield over the board](../reference/doherty-designer.html#shield).
- **Die temperature**: with an 85 °C heat sink the main dies ran at 140 to 170 °C. Against 100 °C that cost up to 0.4 dB of peak power and about a point of efficiency.

## Memory and time {#machine}

- **One solve at a time**, and nothing large beside it. Every one of these fits in 16 GB of memory, but only just.
- **Memory follows the mesh**, not the number of frequencies. The element size at metal decides it.
- **Look at a dry run first** (`run analysis=em dryRun=true` for an AI, `circuitrf em … --dry-run` in a terminal). It says the memory and every refusal, with nothing solved.
- **DPD needs memory as well**: 1.5 to 2 GB for a 20 MHz signal on solved blocks, 4 to 6.5 GB for 100 MHz.

## Checklist {#checklist}

1. Board capacitors real, landings set, package drawn as it will be built.
2. Two meshes, sheets as ports, walls 8 mm away, `InterpDomain` at `RI`.
3. Nothing counted twice.
4. Loads at the dies compared.
5. Chips and bias, then wires, then lines. Solve again.
6. Last solve with the wires as drawn.
7. Stability in class AB and class C, with the shield if there is one.
8. DPD with the real signal.
9. Layout against schematic with no errors, and design rules after every change of a wire count.
10. Numbers taken from the placed schematic.

# circuitRF — Doherty Designer

**Status:** Draft rev 2, after the first review; **built as the DOH series** (DOH-1 to DOH-16, 2026-12-17 to 12-18: §13 marks what is built and §13.1 holds what the build measured) · **Date:** 2026-12-17 ·
**Reads with:** [`plugins.md`](plugins.md) (the tool starts as a plugin, §12), [`harmonicarf.md`](harmonicarf.md) (the
intrinsic plane and load lines), [`match.md`](match.md) (networks that absorb Cds), [`wbond.md`](wbond.md),
[`package-library.md`](package-library.md) (the Package component, §8.10),
[`tuning-optimization.md`](tuning-optimization.md), [`harmonic-balance.md`](harmonic-balance.md),
[`loadpull_pursuit.md`](loadpull_pursuit.md), the Envelope section of `docs/user/src/reference/simulations.md`

Numbers marked **[study]** come from an architecture study made for this note, in stand-alone code.
Formulas and numbers marked **[checked]** were computed for this note, and §14 says how. Numbers marked **[HB]** also
came out of circuitRF's own harmonic balance. Anything unmarked is a design choice or an estimate.

**Rev 2 adds:** the in-package output match with shunt wires, and where absorbing Cds stops working (§8.7); two views of efficiency, at a
fixed output power and at back-off from the actual peak (§9.2); feedback capacitance before the nonlinear model (§8.8); the combining impedance,
real and complex, as a design variable (§6.6); current and temperature limits for wires and board traces (§8.9); and
the Package component as the package the design is built in (§8.10).

---

## 1. What it is

> The Doherty Designer is one of the two kinds of amplifier the **PA Designer** plugin designs. What the kinds share, what a single path does
> differently and the load-pull step are in [`pa-designer.md`](pa-designer.md). This note stays the reference for the Doherty.

The Doherty Designer takes a power-amplifier designer from a specification to a Doherty amplifier that simulates in
circuitRF with real device models, and says at every step what was given up and why. It answers, in this order:

1. Which architecture can meet this power, back-off and bandwidth?
2. What do the real devices do to it: Cds, off-state impedance, class-C current, knee, phase distortion?
3. What output network, input split, bias and phase make it?
4. Does the complete circuit, with full nonlinear models, do what the theory said?
5. **How efficient is it once linearized?** This is the number an amplifier is bought on, and the one every earlier
   step is judged by.

It also answers two questions on their own. For a designer who has only a device: **is this part Doherty friendly?** (§7.4)
For one who has only a specification and a process: **how much periphery, and which die sizes should be fabricated?** (§5.1, §5.2)

### 1.1 Who it is for

| Designer | Has access to | The combiner is |
|---|---|---|
| Discrete or packaged-transistor designer | Die, bond wires, in-package capacitors, package, reference board | On the board; the in-package match is theirs to change |
| Board designer using a bought part | The board only. The part's internal match is fixed | On the board |
| MMIC designer | Everything on the chip | On the chip |
| Module designer (two parts in one leadless package, for MIMO radios) | Dies, wires, laminate or lead frame | In the package, on the board, or split between them |

All four are the same problem with different parts of the network locked (§7.1). There is one tool, not a "discrete
mode" and an "MMIC mode".

### 1.2 What it is not

- Not a simulator. Every nonlinear, modulated or EM number comes from a circuitRF analysis the designer can open.
- Not a black box. Every number shown can be opened to show its formula, its inputs and its assumptions (§11.4).
- Not a DPD engine. It uses whatever linearizer circuitRF has (§9).

---

## 2. The decisions everything else follows from

**D-1. One design, refined; never one tool per phase.** Moving from theory to nonlinear models replaces parts of the same
design with better ones. The same plots are drawn at every level, so two levels can be laid over each other.

**D-2. The current-generator plane is the primary view.** Architecture is decided there, so load lines, voltages,
currents and impedances are shown there first, and at the access plane on request.

**D-3. Each output path is a chain of segments, and each segment is locked or free.** This is how one tool serves all
four designers.

**D-4. Back-off means output power, measured from the SPECIFIED peak, unless the plot says otherwise.** Not drive, and not the peak the
amplifier happens to reach at that frequency. So "8 dB back-off" is the same number of watts at every frequency, which is what an amplifier
must deliver. Back-off from the actual peak at each frequency is a second view, one switch away and always labelled (§9.2). The difference is large: for the textbook quarter-wave Doherty at 8 dB, the 1 dB
efficiency bandwidth is 28.5 % at fixed drive and 22.8 % at fixed output power **[checked]**. Comparisons that mix the two
are meaningless.

**D-5. A bandwidth is never quoted without its conditions.** For a design with a stated set of bands, the result is the worst
value inside those bands, and the gaps between them do not count. Otherwise it is the contiguous band, around the stated
centre, where efficiency at the stated back-off is above a stated floor AND peak power is within a stated tolerance, with a stated
number of inputs. The defaults are a 60 % ideal-device floor, 1 dB, and one input.

**D-6. No swing beyond the device.** When a calculated drain voltage would pass its limit, the current is reduced until it
does not, and the lost power is shown. Reporting power at an impossible voltage is the usual way a bandwidth is
overstated.

**D-7. RF bandwidth and signal bandwidth are two numbers.** The first is the combiner's. The second, set mostly by the
baseband impedance of the bias networks, is what limits linearization. They are specified and reported separately.

**D-8. The tool and the schematic stay in step, and neither overwrites the other in silence.** The tool places ordinary cells and can update
them later (§9.1). A value changed by hand in the schematic is never replaced without asking, and can be taken back into the tool.

**D-9. Parallel dies are modelled one by one.** Two 25 mm dies are never replaced by one 50 mm device in a circuit the tool
places, because that removes the odd mode from the simulation and with it the instability (§7.5).

**D-10. The output network is one network, from the dies to 50 Ω.** Inverter, Cds, wires and transformation are optimized together.
Designed one after the other they give a narrow amplifier from parts that are each wide (§6.5). **The impedance where the two paths
combine is one of its variables**, shown and adjustable, and never a by-product (§6.6).

**D-11. The designer chooses the output match; the tool advises.** Absorbing Cds, shunt wires, or both is a setting, because the package often decides it. The tool
shows what each would give and never switches by itself (§8.7). The same holds for the package (§8.10).

**D-12. Feedback capacitance is in the calculation from phase 3 on.** It changes the input match with drive, so the input and output
networks are solved together, never one after the other (§8.8).

**D-13. Temperature is a limit, not a report.** Each wire and trace has a maximum temperature. A network that exceeds it is not a candidate, whatever its
efficiency (§8.9).

---

## 3. The flow

The phases are a list down the left side. A designer can enter at any of them and go back at any time. Nothing is locked
behind a wizard.

| # | Phase | The question | Leaves with |
|---|---|---|---|
| 1 | **Target** | What must it do? | Peak and average power, OBO, band, signal, limits, what is locked |
| 2 | **Architecture** | Which Doherty, and what is the best it could do? | Topology, size ratio, phase branch, periphery |
| 3 | **Device Effects** | What do real devices change? | Ropt, Cds, off-state, class-C law, phase distortion, friendliness |
| 4 | **Networks** | What circuit does it? Output and input | Segment values, splitter, bias, delays |
| 5 | **Circuit** | Does it work with the full models? | A placed schematic, HB over band and power, optimized |
| 6 | **Linearized** | What is the efficiency at the linearity limit? | ACLR, EVM, linearized efficiency |

**EM and bond wires are not a phase.** They are a better model of one segment, available from phase 4 on: ideal element →
physical line or wire array → EM. The design does not move when a segment is upgraded.

### 3.1 The scoreboard and the ledger

**The scoreboard**, the last step: each specification's worst value in the band, its target and where it came from, graded green, yellow,
orange or red. The step in the list wears the worst grade, so it is seen from every step.

**The efficiency ledger**, always visible: where the efficiency went. Each row is the average efficiency after one more real effect is
added, in the fixed order below, so the rows add up and the largest loss is obvious.

```
Average drain efficiency, 8 dB PAPR, worst in band          (illustrative layout, not a computed design)
  ideal architecture at band centre            66 %
  over the band                                −5     ← combiner dispersion
  knee voltage                                 −7
  peaking off-state loading                    −1
  network loss                                 −4
  harmonics                                    −1
  nonlinear models vs reduced devices          −1
  back-off needed to meet ACLR after DPD       −2
  linearized                                   45 %
```

A second ledger, for peak power, does the same for W/mm (§5.1).

This is the part of the tool meant to change decisions. It says whether to spend the next week on the combiner, the
package, the bias or the linearizer.

---

## 4. The window

The plots are glyph buttons on the toolbar's second row, with the Drive and Frequency sliders beside them; Frequency is notched at each
band's edges. The steps carry no numbers. **Output Matching** is each path's chain of segments. The **Die Planner** (§5.2) is a toolbar
button with its own window, since it plans a product line rather than this design. The sketch is the arrangement, not the look.

```
┌ Doherty Designer — example.cpa ─────────────────────────────────────────────────────────────────┐
│ [new open save] [run] ▬▬▬ ■   │ (plot glyphs)   drive ├────────●──┤ 1.00   f ├──●───┤ 3.5 GHz        │ toolbar
├───────────────┬──────────────────────────────┬──────────────────────────────────────────────────────┤
│ ✓ Target      │ ARCHITECTURE                 │                                                      │
│ ● Architecture│  Topology   [2-way      ▾]   │                                                      │
│ ○ Devices     │  OBO        [8 dB       ]    │  ┌────────────────────┬────────────────────┐         │
│ ○ Networks    │  Current ratio α [1.51  ]    │  │ main      Id       │ peaking   Id       │         │
│   Output      │  Peak/main supply [1.00 ]    │  │   ╲╲╲              │     ╲╲             │         │
│   Input       │  Phase branch [θ < 90°  ▾]   │  │    ╲╲╲     Vd      │      ╲╲    Vd      │         │
│ ○ Circuit     │  Phase distortion [0°   ]    │  └────────────────────┴────────────────────┘         │
│ ○ Linearized  │  Candidates ▸ compare        │                                                      │
├───────────────┴──────────────────────────────┴──────────────────────────────────────────────────────┤
│ Efficiency ledger      │ Notes: At 3.4 GHz the main sees 5.1 Ω instead of 8.0 Ω at 8 dB back-off.   │
└──────────────────────────────────────────────────────────────────────────────────────────────────────┘
```

- **Two cursors, drive level and frequency, are shared by every plot and every phase.** Drag the drive cursor and the load
  lines of all devices move together while the point walks along the efficiency curve and the impedances walk on the Smith
  chart. This is the main way the tool explains a Doherty.
- **Candidates.** A design holds several named candidates (for example "2-way 1:1.5" and "3-way"). Compare overlays them
  on the same plots and lists them in one table. Architecture is a choice between alternatives, so this is in from the
  start.
- **Notes say what is wrong in circuit terms**, with the number and the frequency, never "goal not met".

### 4.1 The plots

| Plot | Shows |
|---|---|
| **Load lines** | Id against Vd at the current generator, one panel per device, on its IV curves, for drive levels up to the cursor |
| **V and I vs drive** | Fundamental and DC current, drain swing against its limit, per device. The axis switches between drive and output power |
| **Load modulation** | The load each device sees over drive, on a Smith chart normalized to its own Ropt; one locus per frequency |
| **Efficiency vs output power** | One curve per frequency, with the signal's power distribution behind it, so it is obvious which part of the curve matters |
| **Efficiency vs frequency** | At a fixed output power, or at back-off from the actual peak; CW, average or linearized (§9.2). Peak power on the same plot |
| **Combining node** | The load at the node over the band on a Smith chart, real and imaginary, against the load that would be ideal (§6.6) |
| **Baseband impedance** | Impedance at each current generator from DC to the widest carrier spacing, with its resonances marked (§8.7) |
| **Current and temperature** | Each wire array and trace: current, temperature and its limit, at average power and at CW peak (§8.9) |
| **Band map** | Frequency across, back-off down, efficiency as contours, with the peak-power limit drawn on it |
| **AM-AM, AM-PM** | Gain and phase against output power, per frequency |
| **Trade-offs** | Bandwidth against back-off efficiency, one point per candidate, with the Pareto front (§6.4) |
| **Device** | Cds and off-state admittance against frequency and bias |

---

**A step's button is at the top of its page**, since pressing it is what turns the step green: Optimize on Output Assembly, Design input on Input, Place and Run on
Circuit. Before Optimize the later steps use a quick estimate. The step is called **Output Assembly** and speaks of die placement, wires, the blocking capacitor (Cshunt here) and
the T-match capacitor (Cmatch here). The wire networks are *series wires*, *shunt L* and *shunt L plus T match*.

## 5. Phase 1 — Target

| Input | Default | Note |
|---|---|---|
| Average or peak output power | — | Either; the other follows from the OBO |
| OBO | signal PAPR after crest-factor reduction | Where the first efficiency peak is wanted |
| Bands | — | One or several, from a list of cellular bands or typed. The amplifier is judged only inside them (§5.3) |
| Bands on the air together | one | One at a time, or any set at once. Sets the signal bandwidth (D-7) |
| Signal | NR 100 MHz, 8 dB PAPR; 9 dB when two bands are on at once | After crest-factor reduction. From the Signal Designer, or CW only |
| Linearity limit | ACLR −45 dBc, EVM 3.5 % | After linearization |
| Process | 48 V GaN, 10 W/mm | Supply, W/mm and its conditions (§5.1), Ropt·mm, knee, maximum current, Cds per mm, substrate. A 28 V entry is provided (§5.4) |
| Supplies | both the process's | **The main and peaking rails are typed separately** and start equal (§6.3) |
| Input | one RF input, passive splitter | The normal product. Two independent drives is a **research** setting (§8.1) |
| Stages | final only | Or with a driver: before the split, one in each path (§8.5), or another `.cpa` document (§8.6) |
| Form factor | High-power discrete / DFN / laminate module / MMIC | Fills in what usually goes with it and never what the designer set (`FormFactor`); decides what Place writes |
| Load mismatch | 1.0 | VSWR the output must tolerate. An antenna array's element load moves as the beam steers |
| Package | none | A type of the Package component, the designer's own cell or 3D view, or typed lead values. Sets the leads, which device goes on which, and what is locked (§8.10) |
| Baseband network at the die | **on** with shunt wires, off without | A switch, for each device. Off when there is nowhere to connect it. Its capacitor, inductance and series resistance are set in phase 4 (§8.7) |
| Temperature limits | Wires 225 °C; traces 40 °C above the baseplate | The wire limit can be raised to 300 °C. In an overmolded package the mold's glass transition, often near 150 °C, is the limit instead (§8.9) |
| Power for the temperature check | **Average power**, with the signal | CW at peak is shown beside it, as information and not as a failure, unless the designer makes it a limit |

The tool immediately shows first numbers. For the reference target of this design, 48 V GaN with Ropt = 80 Ω·mm at
10 W/mm, two-way, OBO 8 dB, equal supplies, **before any loss or derating** **[checked]**:

| | 100 W average | 120 W average |
|---|---|---|
| Peak power | 631 W (58.0 dBm) | 757 W (58.8 dBm) |
| Total periphery at 10 W/mm | 63 mm | 76 mm |
| Main device | 25 mm, Ropt 3.2 Ω, sees 8.0 Ω at 8 dB back-off | 30 mm, 2.7 Ω, 6.7 Ω |
| Peaking device, by power | 38 mm | 46 mm |
| **Total periphery to plan for, derated (§5.1)** | **about 88 mm** | **about 106 mm** |
| Load at the combining node | 1.27 Ω, so 39:1 to 50 Ω | 1.06 Ω, so 47:1 |

Two facts from that table drive the rest. 48²/(2·80) is 14.4 W/mm, so 10 W/mm means an effective swing of 40 V, i.e. 8 V
of knee and other loss. And the node load is set by the peaking device's swing and the total power, RL = V²/2P, so
**changing the ratio of a parallel two-way Doherty does not raise it**. At this power the transformation from about
1 Ω to 50 Ω is as much a bandwidth problem as the inverter is. It has to be in the analysis from phase 2, not added later.

### 5.1 How much periphery: the power ledger

A process is rated in W/mm at the device. An amplifier is specified in watts at its connector. The tool sizes the dies from
the second and shows every step between, in the same form as the efficiency ledger (§3.1). It needs only a specification and
a process, so it can be used on its own, long before there is a circuit.

For 100 W average, 8 dB OBO, classic ratio, on a 10 W/mm process **[checked]**; the loss and roll-off are the assumptions:

| Step | Adds | Total periphery | W/mm at the connector |
|---|---|---|---|
| Peak power at the rated density | — | 63.1 mm | 10.0 |
| Output loss beyond the point where the density was measured | 0.5 dB | 70.8 mm | 8.9 |
| Peak power roll-off at the worst frequency | 0.5 dB | 79.4 mm | 7.9 |
| Class-C peaking device | 0.46 dB | **88.4 mm** | **7.1** |

The result is a 31.6 mm main and a 56.8 mm peaking device. With 0.3 dB loss and 0.2 dB roll-off the amplifier delivers
8.0 W/mm; with 0.8 and 1.0 dB, 5.9 W/mm.

- **The class-C step applies to the peaking device only.** Its current pulse is narrow, so it needs more peak current for the
  same fundamental: 1.80 times the main's at 8 dB, for 1.51 times the output current. It is worked from peak current per
  mm, not from W/mm. If the process has current to spare above what its rated W/mm uses, the step shrinks, so maximum
  current per mm is an input. Turning on 10 % early reduces it to 0.40 dB; equal currents with a complex load, to 0.28 dB.
- **Roll-off is the worst frequency in the band**, so it depends on the architecture and the bandwidth.
- **Nothing is counted twice.** A W/mm figure belongs to the conditions it was measured in, so the tool stores them with it:
  die size, bandwidth, plane, compression, supply, pulsed or CW. The default is the usual one: **10 W/mm, pulsed, at 3 dB
  compression, at 2 or 2.7 GHz, narrowband, on a 25 mm die, with many low-loss output wires**. Those wires are then already in the figure. The output-loss row holds only
  what comes after them: output capacitors, any extra wire loss, combiner and board. Roll-off is not in it, because the
  figure is narrowband.
- **Die size is a row of its own.** Working values: a 50 mm die gives 0.5 W/mm less than a 25 mm one, which is 0.2 dB and a
  small effect. Above 50 mm there is no default (§5.2).
- **Peak power means P3dB**, because that is what the density was measured at. **Whether the signal's peak may reach it, or
  pass it, is calculated from the ACLR and EVM limits**, not typed (below). At P3dB the gain is 3 dB down, so the linearizer
  asks for 3 dB more drive at the peak, and the driver must be sized for it.
- **Compression changes the class-C step.** It is 0.46 dB when neither device is compressed. Counting current clipping only,
  with the main at P3dB, it is 0.23 dB if the peaking device is also 3 dB compressed, which takes about 3 dB more peaking
  drive than not compressing it, and 0.78 dB if it is not compressed **[checked]**. The step is therefore 0.2 to 0.8 dB until
  phase 5, and the input split decides where in that range a design lands. The tool offers "neither" and "both at 3 dB"
  only: the 0.78 dB case was not reproduced from current clipping alone (0.72 or 0.98 dB, depending on what is held equal),
  so it waits for the owner.
- **A pulsed rating leaves out self-heating.** At average power the example dissipates about 65 W in the main (2 W/mm) and 26 W
  in the peaking device (0.5 W/mm), before quiescent current **[checked]**. Peaks are short, but they start from a channel
  already heated by the average. The temperature row is 0 dB with a note until a hot measurement or a thermal resistance is
  given.
- **The rating covers B3, B1 and B7**, being measured at 2 or 2.7 GHz. For low band it is an assumption until measured there.
- **Optional rows**: temperature, load mismatch (§5), process spread.

**Each row starts as an estimate and is replaced by a calculated value** when a later phase has one: roll-off from phase 2,
loss from phase 4, everything from HB in phase 5. The row says which it is.

**The answer is a range.** Each row takes a low, likely and high value. With plausible spreads on three of them (density
±5 %, loss ±0.12 dB, roll-off ±0.2 dB, one sigma), the same amplifier needs 81 to 97 mm for 10 to 90 % confidence
**[checked]**. The tool also ranks the rows by how much of that range each causes. Here density and roll-off matter about
equally and loss about half as much, which says what to measure before committing to a mask.

**How far the signal's peak may go.** With a perfect memoryless linearizer the amplifier is linear up to P3dB and clips
there. A 100 MHz, 256-QAM signal, reduced to a set PAPR and then clipped **[checked]**:

| Signal peak against P3dB | 8 dB PAPR: EVM, ACLR | 9 dB PAPR: EVM, ACLR |
|---|---|---|
| equal | 2.0 %, −82 dBc | 0.8 %, −78 dBc |
| 0.5 dB above | 2.2 %, −55 dBc | 1.0 %, −57 dBc |
| 1.0 dB above | 2.6 %, **−45 dBc** | 1.2 %, −49 dBc |
| 1.5 dB above | 3.1 %, −40 dBc | 1.5 %, −44 dBc |

(PAPR at 0.01 % probability. The EVM in the first row is from the peak reduction itself.)

So ACLR decides, not EVM, and for a −45 dBc limit the peak could in principle pass P3dB by about 1 dB, saving a fifth of the GaN. A
real amplifier spends that allowance on what the linearizer leaves behind: memory, trapping and drift. The default is
therefore **signal peak equal to P3dB**, with the calculated allowance shown beside it as margin. Phase 6 replaces it with the
real answer.

**What a 9 dB signal costs.** 8 dB PAPR is typical for one band. Two bands transmitted together may need 9 dB, which is the working
assumption for B3 + B1. One more decibel costs a quarter more GaN at the same average power, and about 2 points of ideal average
efficiency **[checked]**:

| | 8 dB PAPR and OBO | 9 dB PAPR and OBO |
|---|---|---|
| 100 W average | 631 W peak, 88 mm (32 + 57) | 794 W peak, 110 mm (36 + 75) |
| 120 W average | 757 W peak, 106 mm (38 + 68) | 953 W peak, 132 mm (43 + 89) |
| Average efficiency, ideal class B and C | 66.2 % | 64.2 % |

The optimum is flat: for the 9 dB signal an OBO of 8 dB gives 63.7 % and 10 dB gives 63.4 %. So OBO can be moved by a
decibel either way to suit the dies available.

### 5.2 Die plan: which sizes to fabricate

A wafer cycle can take six months, so dies are chosen before the amplifiers that use them exist. The die plan works on
**several amplifiers at once**: a list of target products, each with power, OBO, band and architecture.

| Input | |
|---|---|
| Products | One row each, with a priority |
| Confidence | How sure the periphery must be, default 90 % |
| Most dies in parallel, per device | Default 2 |
| Largest oversize allowed | Default 20 % |
| Process rules | Unit gate width, finger count steps, die size limits |
| Dies that already exist | Used first, at no cost |

It returns the **smallest set of die sizes that covers every product**, as a grid of products against dies, and what one
more or one fewer size would change. Example: 40, 60, 80 and 100 W average at 8 dB need eight devices, from 12.6 to
56.8 mm **[checked]**:

| Largest oversize | One die per device | Up to two in parallel |
|---|---|---|
| 10 % | 7 sizes | 5 sizes |
| 15 % | 6 sizes | 4 sizes |
| 20 % | 6 sizes | **3 sizes: 12.7, 22.8 and 34.1 mm** |

The saving comes from paralleling and from **one die being the main in one product and the peaking device in another**,
which is hard to see product by product.

- **Too small fails the specification. Too large costs bandwidth, gain and wafer area.** With the load still set by the
  power needed, oversize adds Cds without lowering the load, so ω·Cds·R rises with it (§8.2). The errors are not equal, and
  the plan leans large.
- **Supply voltage is the trim.** Power goes as the square of the swing, so a few volts recover a small sizing error. The
  grid shows the supply each pairing needs.
- **Paralleling has its own price**: odd-mode stability (§7.5), unequal wires and heat between the dies, and assembly. The plan
  shows the number of dies beside the number of sizes, so the trade is visible.
- **Dies above 50 mm are not proposed by default.** A 100 mm die often measures at a much lower W/mm, and it is hard to say if
  the die or the measurement is at fault, because its Ropt is only 0.8 Ω. The tool separates the two as far as it can
  **[checked]**:
  - *Extra matching loss* from the lower impedance explains little: about 0.16 dB more than a 25 mm die, with two sections of
    Q 50.
  - *The wrong load* can explain a lot: 10 pH of error is 21 % of Ropt at 2.7 GHz, against 5 % for a 25 mm die, and a load
    25 % too high costs 20 % of the power, turning 10 W/mm into 8. 0.8 Ω is also a 62:1 VSWR in 50 Ω, beyond many
    load-pull tuners without a pre-match.
  - *True scaling* would be heat, and phase and current spread along the die.

  The test that settles it compares one 100 mm die with two 50 or four 25 mm dies in the same fixture, together with pulsed IV
  and Cds, which scale with periphery whatever the match. If those scale and the power does not, the match is the likely
  cause. When such data is entered the plan uses it. Until then it parallels smaller dies.
- **Thermal limits** at average power are checked for the main, since it dissipates nearly all the heat.
- **The reverse question**: given the dies on the shelf, which powers and back-offs can they make, in which pairs? The
  same grid answers it, and it is the everyday use once the wafers are back. Example: a main of 2 × 25 mm with a peaking device
  of 2 × 50 mm **[checked]** has twice the current capability in the peaking device, or 1.9 times with the 50 mm dies at 9.5 W/mm. That is a classic Doherty with its
  first peak at **8.4 dB**. With the nominal loss and roll-off of §5.1 it gives 1,040 W peak at the connector, 6.9 W/mm, so 165 W
  average for an 8 dB signal and **131 W for a 9 dB signal**. With the pessimistic loss and roll-off it still gives 109 W at
  9 dB. It fits the B3 + B1 case: 100–120 W at nominal, 100 W even when pessimistic, and its first peak is close to
  where a 9 dB signal wants it.

The plan exports as a table, with every assumption in it, because it will be read again six months later.

### 5.3 Reference bands

The reference target, 100–120 W average, is a cellular base-station power level. Three cases are carried through the design
and its tests. All are downlink, since that is what the amplifier transmits:

| Case | Bands | Range | Span | Spectrum used | Today |
|---|---|---|---|---|---|
| **Mid, two bands** | B3 + B1 | 1805–2170 MHz | 18.4 % | 135 MHz | One amplifier, in products. **The primary case** |
| **Mid, three bands** | B3 + B1 + B7 | 1805–2690 MHz | 39.4 % | 205 MHz in three pieces | Two or three band-specific amplifiers in one box. **The stretch case** |
| **Low** | B12, B13, B28, B20, B5, B8 | 729–960 MHz | 27.4 % | nearly all of it | |

Worst efficiency at 8 dB below the specified peak, over the bands, with ideal lossless devices, one input and the centre
frequency chosen for the best result. Peak power stays within 0.7 dB throughout. The peaking current here, and in §6.6, follows a linear law
above its turn-on; §9.2 and §11.3 use the class-C law **[checked]**:

| Output network | B3 + B1 | B3 + B1 + B7 | Low |
|---|---|---|---|
| 90° inverter | 67 % | 49 % | 58 % |
| 90° inverter, peaking path 180° | 76 % | 63 % | 72 % |
| 90° inverter, supplies 1.5 : 1 | 74 % | 63 % | 69 % |
| Both | 76 % | 66 % | 73 % |

At 9 dB back-off with a 9 dB design, for B3 + B1, the four rows become 62, 74, 71 and 75 %. At band centre the figure is
78.5 %. These leave out the transformation to 50 Ω, Cds, knee and loss, so they are ceilings to
compare with each other, not predictions.

- **B3 + B1 is within reach of a two-way Doherty.** Adding B7 is a different class of problem. Operators want it in one
  amplifier, so the tool must be able to say how close a design comes.
- **The gaps between bands give nothing.** For these simple networks the worst point is the outer edge of B3 or B7, so the result is the
  same as for the whole range. Fully optimized networks, free to be poor in the gaps, gained no more than about half a point
  **[study]**.
- **Low band is wide but kind.** ω·Cds·R at back-off is about 0.4 at 844 MHz against 1.0 at the middle of the three-band case
  (0.35 pF/mm), so Cds is easy to absorb. Wavelength is the difficulty: a quarter wave is over twice as long, so
  lumped and semi-lumped networks matter more and board area becomes a limit.
- **Bands on the air together set the signal bandwidth.** B3 and B1 at once put carriers up to 365 MHz apart, and all three
  up to 885 MHz. The bias networks must be low impedance that far out, and the linearizer must handle it. For these
  targets this can matter as much as the combiner, so the tool shows baseband impedance to the full separation.

**The table above is for simple networks, and a fully optimized one does far better.** With Cds, wires, loss and the match to 50 Ω all
included and designed together, a two-way holds 71 to 75 % at 8 dB in all three cases (§6.5). So the simple numbers show which
textbook network to start from. They do not show what is possible.

**One amplifier or several.** A three-band amplifier competes with the box it would replace, so a candidate (§4) may be a **set
of amplifiers**, each with its own bands, and Compare treats the set as one entry. Optimized networks, before knee **[study]**:

| | Efficiency at 8 dB | Average efficiency | Total periphery | DC power for 111 W, with an 8 V knee |
|---|---|---|---|---|
| One two-way for B3 + B1 + B7 | 71 % | 61 % | 92 mm | 217 W |
| Two two-ways: B3 + B1, and B7 | 74 %, 74 % | 63 %, 63 % | 184 mm | 212 W each, at 111 W out |

**The combiner is not what stands in the way of one amplifier for three bands.** It costs about 1.5 points of average efficiency and
saves half the periphery, if each separate amplifier would be sized for the full power. What remains is the part this comparison
cannot see: linearizing carriers up to 885 MHz apart, bias networks that wide, and production spread. Compare therefore lists,
for each entry: efficiency in each band and weighted by the power sent in each, total periphery and number of dies, number of
amplifiers and linearizers, and the widest signal each linearizer must handle. Power sharing is part of it: one amplifier can
move its power between bands as traffic moves, and separate amplifiers cannot.

### 5.4 28 V processes

Some GaN on silicon runs at 28 V instead of 48 V. Nothing in the tool assumes 48 V: the supply comes from the process, and the
same equations apply. The working values are approximate, **4 W/mm and Ropt 70 Ω·mm**, and they change a lot **[checked]**:

| | 48 V, 10 W/mm, 80 Ω·mm | 28 V, 4 W/mm, 70 Ω·mm |
|---|---|---|
| Effective swing and knee | 40 V, 8 V | 23.7 V, 4.3 V |
| Peak current implied, class B | 1.0 A/mm | 0.68 A/mm |
| Combining-node load, 100 W average, 8 dB | 1.27 Ω, 39:1 | 0.44 Ω, 113:1 |
| Combining-node load, 10 W average, 8 dB | 12.7 Ω | 4.4 Ω |
| Average power at which the node is 1.27 Ω | 100 W | 35 W |
| Periphery, 100 W average, §5.1 losses | 88 mm | 221 mm |
| Periphery, 10 W average, §5.1 losses | 9 mm | 22 mm (8 + 14) |
| ω·Cds·Ropt at 2 GHz, per 0.35 pF/mm | 0.35 | 0.31 |

- **The values agree with each other.** The swing is 85 % of the supply against 83 % at 48 V, and the lower knee goes with the lower
  current. The low density comes from both: less voltage, and about a third less current per mm.
- **The knee is worked out, not entered**: effective knee = supply − √(2 · W/mm · Ropt·mm). It is an *effective* knee, with the
  compression and loss of that measurement in it. The process entry takes any two of W/mm, Ropt and knee and gives the
  third; a pulsed IV or a device model replaces it in phase 3. Ropt here means the load for maximum power, as both
  the 48 V and 28 V values are used. A load chosen for efficiency is higher and would make the knee look smaller than it is, so the
  entry asks which it was.
- **Knee matters more at 28 V**: one volt costs about 4 % of the power, against 2.5 % at 48 V.
- **The node load falls with the square of the swing.** So 28 V suits lower power, such as MIMO modules, and a 100 W two-way
  Doherty at 28 V starts from a far harder output match. The tool says this at phase 1.
- **Two and a half times the periphery for the same power**, so the die plan needs its own sizes for a 28 V process.
- **Cds gets no help from the lower supply.** Ropt·mm is nearly the same, so ω·Cds·Ropt follows Cds per mm, which is usually higher
  at a lower voltage. The tool takes it at the process's own supply.
- **The silicon substrate matters most in the peaking device.** Its loss loads the main while the peaking device is off, so the
  off-state loss (§7.3) is needed from the start. Silicon also conducts heat less well than silicon carbide, so the
  temperature row (§5.1) should be filled in.
- **A 28 V main with a 48 V peaking device** is a supply ratio of 1.69 in swing, and is covered by the option in §6.3. It means two
  processes in one amplifier, which the process entry allows per device.

---

## 6. Phase 2 — Architecture

### 6.1 The two-way family: one set of equations

The classic Doherty, the asymmetric Doherty, the "black-box" combiner and the complex combining load are usually presented
as different amplifiers. They are one family with two dials, and the tool presents them that way.

Normalize to the main device: peak fundamental current 1, drain swing limit 1, so Ropt = 1. Let

- **Λ** be the output back-off as a power ratio,
- **α** the peaking device's peak fundamental current over the main's,
- **ν** the peaking device's drain swing over the main's (its supply ratio, knee aside),
- **βB** the drive at which the peaking device turns on, as a fraction of full drive,
- **θ** the lag of the peaking current behind the main current at peak.

Requiring full main swing at the break point and at peak, both loads real at peak, and a lossless reciprocal network with
one resistive load gives **[checked]**:

```
βB      = (1 + αν) / Λ
sin²θ   = βB (1 + αν − βB) / (1 − βB²)                 a solution exists when αν ≤ 1/βB − 1

Z11     = 1/βB
Z12=Z21 = (1 − 1/βB) e^{jθ} / α
Z22     = ν/α + (1/βB − 1) e^{j2θ} / α²                at the two current generators, load included

gain step, small signal to peak  =  10·log10[ βB (1 + αν) ]   dB
```

- **At the limit αν = 1/βB − 1** θ is 90° and this is the classic inverter: the current ratio is √Λ − 1, the gain is
  flat, and the load is real.
- **Below it**, less peaking current gives the same back-off, θ leaves 90°, and the price is gain compression. This is the design
  known for its complex combining load. Whether the load at the node itself is complex is a further choice (§6.6).
- For equal devices and equal supplies this gives exactly the published complex-combining-load design: at 9 dB both
  routes give a load span of 3.97, a normalized load reactance of 1.857 and θ = 43.3° **[checked]**. They are the same
  amplifier.

So the designer sees two controls, OBO and current ratio, and what each costs:

| OBO | Design | α | βB | θ | Efficiency at the dip | Gain step |
|---|---|---|---|---|---|---|
| 6 dB | classic, equal | 1.00 | 0.50 | 90° | 69.8 % | 0 dB |
| 8 dB | classic, asymmetric | 1.51 | 0.40 | 90° | 64.0 % | 0 dB |
| 8 dB | equal currents, complex load | 1.00 | 0.32 | 50.4° | 61.0 % | −2.0 dB |
| 9.5 dB | classic, asymmetric | 2.00 | 0.33 | 90° | 58.9 % | 0 dB |
| 9.5 dB | equal currents, complex load | 1.00 | 0.22 | 40° | 53.6 % | −3.5 dB |

Ideal devices, peaking current linear from turn-on, peak efficiency 78.5 % **[checked]**. The complex load saves periphery
and is not free: at 8 dB it costs 2 dB of AM-AM and 3 points at the dip. The linearizer pays for the first.

### 6.2 The phase branch, and using phase distortion

Below the classic limit there are two solutions, θ and 180° − θ. With ideal devices they perform identically at band
centre. With real devices they do not, because a transistor's phase shifts as it is driven, and the peaking device's
shifts differently from the main's.

Let the peaking lag at turn-on differ from its value at peak by θPM, falling linearly to zero. At 9 dB with equal devices
**[checked]**:

| θPM, towards quadrature at turn-on | Dip | Average, 9 dB PAPR | Main swing / limit |
|---|---|---|---|
| 0° | 56.2 % | 58.7 % | 1.00 |
| 10° | 61.3 % | 61.8 % | 1.01 |
| 20° | 66.5 % | 64.8 % | 1.06 |
| 30° | 71.3 % | 67.8 % | 1.12 |
| −20° (the other way) | 47.3 % | 53.0 % | 1.06 |

**The rule: phase distortion helps when it brings the two currents nearer to quadrature at turn-on than at peak, and
hurts by a similar amount when it does the opposite.** For any given device, one branch gains and the other loses.

The tool therefore:
- takes θPM from the device in phase 3 (or a typed estimate before that) and **picks the branch it helps**, saying so;
- shows the cost, which is main-device overvoltage and so compression. 30° asks for 12 % more swing than the supply
  gives. This table lets it through to show the trend; the tool limits it (D-6) and shows what is left;
- lets input matching and bias, which shape θPM, be optimized for it in phase 5.

At the classic limit, θ = 90°, there is nothing to gain, and the control is greyed with that reason.

### 6.3 Unequal supplies (option)

Different supplies for the main and peaking devices are rare in products, so the default is one supply, and no candidate uses
two until the designer types a second rail. While they are equal, the advisor (§6.4) still works out the gain and lists it apart from the
others, under **needs a second supply**, so the cost of staying with one is known.

Raising the peaking supply relative to the main's (in practice, lowering the main's) lowers the inverter's job at back-off, and this is the simplest strong
bandwidth lever. For the classic inverter at 8 dB, **one input**, floor 60 % and 1 dB **[checked]**:

| Peaking / main supply | Bandwidth | Limited by | Total periphery |
|---|---|---|---|
| 1.00 | 25 % | back-off efficiency | 1.00× |
| 1.25 | 34 % | back-off efficiency | 1.10× |
| **1.50** | **46 %** | both | 1.20× |
| 1.71 | 39 % | peak power | 1.28× |
| 2.00 | 33 % | peak power | 1.40× |
| 2.51 | 26 % | peak power | 1.60× |

**This gain belongs to the simple inverter.** In the architecture study, where the whole output network was optimized, two
supplies gave no useful improvement in average efficiency, and with the knee included the search chose equal supplies. So the tool
shows the benefit for the present network and for an optimized one. The second is usually near zero, which supports the
practice of using one supply.

At 2.51 = 1/βB the back-off load is independent of frequency, which is often quoted as the bandwidth solution. With
separate inputs retuned at each frequency it is. With one input the limit moves to peak power, and **a moderate ratio
near 1.5 does better than the extreme one, for less GaN**. Knee voltage counts against the lower supply, so the tool
applies it in the device's own volts, never as a fraction.

**How two rails are solved.** A peaking device on another rail is the equal-supply design seen through an ideal 1:ν transformer, with ν
the ratio of the *swings* (each rail less the same knee volts): solve with αν, multiply the node swing by ν and the peaking line's impedance
by ν². Placed, the amplifier has a VDDP pin and a DC block in the peaking path at the node.

**The size ratio is typed** (1:1.5, 1:2; three numbers for a three-way) and is a ratio of peak currents. Its classic value is √Λ − 1 over
ν. Above it the efficiency peak sits deeper than the target OBO, at 20·log10(1 + αν) dB, and the design is solved there; within 1 % it is taken as
classic.

### 6.4 Where the bandwidth goes, and the advisor

Four separate causes, which the tool evaluates separately because their cures differ:

| Cause | Measured by | Cures the tool offers |
|---|---|---|
| Inverter dispersion at back-off | main load at the break point over the band | less inversion: supply ratio, more devices; compensation by the peaking path |
| Peaking off-state reactance | its angle over the band | use it: a half-wave peaking path cancels the inverter's slope |
| Extra electrical length | path length beyond the minimum | absorb Cds and wires into the inverter; move the plane; change topology |
| Load transformation | node load to 50 Ω | more sections; higher-impedance node; transform before the node |

Compensation is worth having. For the same 8 dB amplifier **[checked]**:

| Output network, lossless, one input | Bandwidth |
|---|---|
| 90° inverter, peaking direct | 25 % |
| 90° inverter, peaking path 180° | **42 %** |
| 270° main path, peaking direct | 8 % |
| 270° main path, peaking path 180° | 10 % |

The advisor runs the present design against each cure, one at a time, and lists them by bandwidth gained, with what each
costs: efficiency, gain step, periphery, supplies, inputs, area. It is a ranked list of computed changes, each with
**Try it**, which makes a candidate. It is not a rule book.

### 6.5 The architecture catalogue

The candidates below were compared for this note, all on the same terms **[study]**: 700 W peak, 48 V class device with 40 V swing,
80 Ω·mm, 0.35 pF/mm, 3 nH·mm of wire, finite Q, the full match to 50 Ω, one RF input, class-C peaking devices. Each network was
optimized numerically, with the gain spread held to 3 dB and AM-PM to 25°. Efficiency is the worst in the band, **before the knee;
multiply by 0.83 for an 8 V knee at 48 V**.

| Architecture | Devices | B3 + B1: at 8 dB / average | B3 + B1 + B7 | Low band | Main difficulty |
|---|---|---|---|---|---|
| Three-way, tapped line | 3 | 72 / 74 % | 68 / 71 % | 70 / 73 % | Main driven into saturation; layout |
| Sequential balanced, unequal pair | 3 | 73 / 74 % | 70 / 71 % | 76 / 76 % | Low-impedance coupler at full power |
| Three-way, closed ring | 3 | 74 / 74 % | 69 / 64 % | 74 / 74 % | Fragile under spread |
| Sequential balanced, equal pair | 3 | 66 / 69 % | 65 / 67 % | 69 / 68 % | Coupler |
| Sequential circulator | 2 | 70 / 68 % | 68 / 66 % | 70 / 68 % | Circulator loss, not included, takes most of the gain |
| **Two-way** | 2 | 68 to 69 / 66 % | 68 to 69 / 64 % | 71 / 66 % | Peaking output lines of 3 to 4 Ω |
| Series-combined two-way | 2 | 72 / 66 % | – | – | Balun, ideal here |
| Load-modulated balanced, pair as main | 3 | 70 / 61 % | – | – | Coupler |

These runs aimed at average efficiency. Differences of 1 to 3 points are within the scatter of the search, and the results are the best
found, not proven optima.

**What it means for the tool:**

1. **The two-way is the right first choice.** Optimized for efficiency at 8 dB, nothing beat it by more than 1 to 2 points up to about 30 %
   bandwidth.
2. **Only more devices raise the average.** A two-way cannot pass about 66 % average for an 8 dB signal, whatever its combiner. Three devices
   turning on in turn gave about 6 points more, and about 3 points when production spread was counted. Which three-device combiner is used
   matters much less.
3. **The textbook network is the limit, not physics.** A bound over every possible lossless two-way combiner, with Cds and wires
   included, shows no loss at any of the three spans. Parasitics begin to bind near 6 GHz. But the plain 90° inverter with Cds and a
   three-section match gives 61, 40 and 59 % in the three cases, and with a single-section match every textbook combiner fails. Hence D-10.
4. **A second supply and a second input gave the two-way nothing useful** in average efficiency. Two inputs gave the sequential types 3 to 7
   points.
5. **No new architecture is proposed.** The closed ring was the only one not found in the literature. It is worth about a point and loses
   peak power badly under spread.

**Two complete B3 + B1 designs**, tolerant of spread, from the study, then rebuilt in circuitRF **[HB]**:

| | Two-way, 34 + 57 mm | Three-way, 21 + 39 + 54 mm |
|---|---|---|
| Efficiency at 8 dB, study / circuitRF | 74 / 71 % | 71 / 67 % |
| Average efficiency, study / circuitRF | 63 / 61 % | 69 / 66 % |
| Lowest peak power, study / circuitRF | 688 / 641 W | 664 / 567 W |
| 10 % worst case under spread: average, peak | 61 %, 605 W | 64 %, 594 W |
| Gain spread, circuitRF | 2.0 dB | 2.9 dB |

Harmonic balance uses the curved class-C current and a small knee, and harmonics were shorted in both. It confirms the efficiencies within 4
points and the order of the two, and gives less peak power, above all for the three-way. With an 8 V knee the two-way is near 52 % average
and the three-way near 57 %.

The two-way is built in **first**, the three-way tapped line second, and the sequential balanced type after that if there is demand. The
circulator types are ranked, not designed.

**As built (DOH-14):** the three-way tapped line is a family of the evaluator (main through a quarter-wave line to the first
tap, the first peaking device there, a quarter-wave trunk to the second tap and the second peaking device, sections to
50 Ω), its turn-ons the pair with the best average at the centre (assumed). With the textbook lines it gives 76.4 / 71.9 %
in B3 + B1 at 8.2 dB of gain spread; no pair of single conduction laws holds the study's 3 dB. Phases 3 to 5 take two
devices so far.

### 6.6 The combining impedance

The impedance where the two paths meet is the designer's choice. §5 gives 1.27 Ω for the reference design because it connects the
peaking device straight to the node, so the node swings only as far as the drain does. A peaking path that transforms, such as two quarter-wave
sections, lets the node swing further, and its impedance rises with the square of the swing.

It matters for two reasons. A higher node is easier to match to 50 Ω. And as the node swing approaches 2.5 times the drain swing at 8 dB, the main's
inverter has nothing left to transform at back-off and becomes independent of frequency. That is the same effect as the unequal supplies of
§6.3, **without a second supply**.

**A real node.** 100 W average, 8 dB, ideal lossless devices without Cds, quarter-wave inverter, matching sections to 50 Ω included, one input. Worst
efficiency at 8 dB over the bands, with peak power within 1 dB **[checked]**:

| Load at the node | Peaking path | B3 + B1, two sections | Low, two sections | B3 + B1 + B7, two sections | B3 + B1 + B7, three sections |
|---|---|---|---|---|---|
| 1.27 Ω | direct | 71 % | 63 % | **42 %** | 65 % |
| 1.27 Ω | 180° | 76 % | 72 % | 66 % | 67 % |
| 2.9 Ω | 180° | 77 % | 77 % | **77 %** | 76 % |
| 5.1 Ω | 180° | 77 % | 77 % | **77 %** | 77 % |
| 8.0 Ω | 180° | 77 % | 77 % | **77 %** | 75 % |
| 13 Ω | 180° | 77 % | 76 % | 74 % | 68 % |

The best node is **2 to 6 times the direct value**, and the optimum is wide. For one or two close bands it hardly matters. For three bands it is worth more
than any other single choice in phase 2. The price is in the peaking path, which is 180° long and has to transform the other way, and it is
shown in the same table once Cds, wires and loss are in.

**A complex node.** The equal-current design of §6.1 is often drawn with a complex load at the node. The load does not have to be complex. The same
amplifier at centre frequency can be built in many ways, each with its own line lengths, node level and reactance. For equal devices at 8 dB **[checked]**:

| Node swing / drain swing | Main line | Peaking line | Load at the node, over Ropt |
|---|---|---|---|
| 1.0 | 105° | 54° | 0.50, **real** |
| 1.5 | 112° | 54° | 1.10 + j0.18 |
| 2.0 | 120° | 54° | 1.73 + j0.68 |
| 2.5 | 129° | 54° | 2.12 + j1.46 |

(The other phase branch of §6.2 has 180° minus these lengths, and the opposite reactance.)

So reactance at the node is a **bandwidth** variable. What counts is how it moves with frequency. Worst efficiency at 8 dB, ideal load
at the node **[checked]**:

| Design | Node load | B3 + B1 | B3 + B1 + B7 | Low |
|---|---|---|---|---|
| Classic, ratio 1.51 | 1.27 Ω, constant | 67 % | 51 % | 60 % |
| Classic, ratio 1.51 | 1.27 Ω, reactance falling through zero | 78 % | 75 % | 77 % |
| Classic, ratio 1.51 | 2.9 Ω, reactance rising through zero | 78 % | 77 % | 78 % |
| Equal currents | 0.50 Ropt, constant | 56 % | 47 % | 48 % |
| Equal currents | 1.73 + j0.68 Ropt, constant | 51 % | 52 %, 2.7 dB low | 51 % |
| Equal currents | 1.73 + j0.68 Ropt, reactance rising | **71 %** | **66 %** | **69 %** |

Each row is the best of its realisations: either phase branch, and the peaking path with or without two more quarter-wave lines. For the
constant 0.50 Ropt row the first branch with the peaking line alone gives 56 / 41 / 47 %.

- **A reactance that varies with frequency helps every Doherty**, the classic one too. A rising reactance is an ordinary series
  resonance. A falling one needs a matching section that overshoots, and can only be approximated.
- **A fixed complex load is narrow.** The equal-current design reaches its potential only with a higher node and a reactance that moves the right way.
  This agrees with the published designs, which went from a few per cent of bandwidth to about 20 % by letting the load vary.
- **The equal-current design still pays 2 dB of gain step**, so it is chosen to save periphery, not for bandwidth.

**What the tool does.** Phase 2 has a **Combining node** control: resistance, reactance, and reactance slope, with **Best for this band**
beside it. It shows the trade above for the present band, and the line lengths and impedances each choice needs, with the ones that cannot be built
greyed. In phase 4 the node is no longer set. It is whatever the optimized network gives, and it is drawn over the band against the
phase 2 target. The study of §6.5 left the node free, so its results contain this effect without showing it.

---

## 7. Phase 3 — Devices, and the output chain

### 7.1 Segments, planes and locks

Each device's output path, from its current generator to the combining node, is a chain:

```
 current    Cds,     bond    in-package   wires     board or    │ combining │  common
 generator  Rds   ─  wires ─ capacitor  ─ to lead ─ chip match ─│   node    │─ network ─ 50 Ω
            locked   free?   free?        free?     free
            └──────── the access plane is wherever the designer's freedom begins ────────┘
```

- A segment is **locked** (its value or S-parameters are given), **free** (the tool may design it) or **absent**.
- The **access plane** is the first point the designer can connect to. A board designer's is the package lead. An MMIC
  designer's is the drain metal.
- A segment's content is any of: an element, a physical line, a wire array, a Touchstone file, an EM result, or a
  circuitRF cell. **A package lead is the Package component's lead**, between its inside and outside pins (§8.10).
- The combining node can sit at any plane: on the die, in the package, or on the board.
- **A segment may have a shunt branch.** The usual high-power part has two wire arrays at the drain: series wires to the lead, and shunt wires to
  an in-package capacitor. Both are drawn in the chain, with the baseband parts behind the second (§8.7).

### 7.2 Four levels of device

| Level | The device is | Speed | Used for |
|---|---|---|---|
| **0 Ideal** | A linear current source with a swing limit | instant | Phase 2 |
| **1 Class-C** | Conduction-angle current and DC, knee, Cds, Cgd, Cgs and input resistance, off-state loss | instant | Phases 2–4 |
| **2 Reduced** | Level 1 with laws extracted from the real model: current and phase **against drive and load**, effective Cds, Cgd and input capacitance, off-state admittance | instant, after a short extraction | Phases 3–4 |
| **3 Full** | The nonlinear model itself, in HB | seconds | Phases 5–6 |

Level 1 matters early. A class-C current is curved from turn-on, so if it is scaled to the right peak the main device is
**not** held exactly at full swing. At 8 dB the main would overdrive by 11 %, AM-AM has a 0.7 dB droop, and average
efficiency for 8 dB PAPR is 66.2 %, not the 63.5 % of the textbook linear current, because class C draws less DC
**[checked]**. The tool names which law each curve uses.

### 7.3 Choosing, scaling and extracting a nonlinear model

**Choosing.** Each device has its own model: main, each peaking device, and the driver if there is one. The peaking devices start with
the main's model, since one process is the usual case, and any of them can be changed. The picker lists:

- `.cmodel` files and device cells in the workspace and its libraries,
- devices of the installed process kits,
- circuitRF's own FET models, and Verilog-A,
- **none**, which keeps the device at level 1 of §7.2.

A model can be chosen at any phase, from phase 1 on. Phases 1 and 2 still work with none.

**Scaling. The unit gate width stays fixed and fingers are added in parallel.** The tool has the periphery from §5.1 and sets the finger count:

```
fingers per die = periphery / (dies × unit gate width), rounded to the process step
```

So the designer works in mm and dies, and the tool writes `N` and leaves `W` alone. The periphery shown is the one after rounding. Dies in
parallel are separate instances, never one large one (D-9). When the periphery changes, whether by hand, in the ledger or by the
optimizer, the finger counts follow. A model without finger parameters is scaled through the parameter the designer names, or by placing
copies in parallel, which is said on screen.

**Scaling the fingers does not scale everything, and the tool checks it.** The intrinsic device scales with periphery by definition. The
network round it follows the model's own rules, and lead and pad inductances are often fixed, because they were measured on
one small device. circuitRF's example radar GaN model, at 2 GHz into 80 Ω·mm **[HB]**:

| | 8 fingers, 2 mm | 100 fingers, 25 mm |
|---|---|---|
| Drain inductance, 52 pH, against Ropt | 2 % | **20 %** |
| Power at 3 dB compression, with its leads and pads held fixed | 14.1 W/mm | 20.5 W/mm |
| The same, with leads and pads scaled by the fingers, as the model now has them | 14.1 W/mm | 14.1 W/mm |

The device did not become better. The fixed inductance transforms the load, so 80 Ω·mm at the pins is no longer 80 Ω·mm at the current
generator. Therefore:

- after scaling, the tool compares the scaled device with the original, per mm and **at the current generator**, and reports any difference
  with the element that causes it;
- loads are always set and shown at the current generator (D-2), so a fixed lead does not shift the result unseen;
- **the leads and pads scale with the fingers by default.** A larger die needs longer bond pads, and longer pads take more wires in parallel. So lead
  inductances get the rule `perFingerInverse` and pad capacitances `perFinger`. Both rules exist today, and an inductance with that rule
  does fall as N0/N **[HB]**: 57.7, 28.8 and 4.6 pH at the drain for 8, 16 and 100 fingers. The rules live in the model file, so the tool
  writes its own copy of the model into the workspace, records which file it came from, and says when that file has changed;
- for each element the designer can instead **keep it fixed**, when it really does not change with size, or **leave it out**, when the wire array or
  EM segment already contains it. Counting the lead twice is the common mistake;
- **the number of bond wires follows the pad length**: pad length / wire pitch, rounded down, for gate and drain separately. Wires side by side couple, so
  the inductance of a short row falls more slowly than 1/wires. The tool takes it from circuitRF's wire-array model, not from a division;
- it warns when the size is far beyond the sizes the model was made from, since heat and phase along a large die are not in a small
  device's model. The die-size row of §5.1 still applies.

**Bias** is found from the model: the main's gate voltage from a quiescent current per mm, and the peaking device's from the turn-on of
§8.1. Both can then be moved by hand.

**Is the model good enough for a Doherty?** A model fitted for class AB may never have been tried where a peaking device works. Before use, the tool
checks four things and reports each in a line: a gate voltage far below threshold with the drain at twice the supply; the off-state
capacitance and loss; a smooth turn-on; and charge that conserves, so that HB and envelope runs agree. Where a model states its
range, a run that leaves it is reported.

**Extraction.** From the chosen model, its size and bias, the tool builds test benches, runs them, and keeps them in the workspace so they can be
inspected:

| Quantity | How |
|---|---|
| Ropt, peak current, knee | DC curves, then a load-line fit at the current generator |
| Cds and Cgd, off-state and effective | S-parameters of the pinched-off device at supply; then the reactance that makes the load line closed under drive |
| Off-state loss | Real part of the same off-state admittance. It loads the main below the break point |
| Off-state admittance vs drain swing | HB with the gate held at its bias and the **drain driven** from small to near Vdd (DOH-6). The peaking device's drain swings far past anything its own drive sweeps reach while it is off, and its loading follows this table |
| Current and phase vs drive, for each bias | HB drive sweeps into **several loads, from Ropt to the back-off load**. One load is not enough: feedback makes the phase depend on the load too (§8.8). This gives turn-on, gain, and θPM (§6.2) |
| Input impedance vs drive | The same sweep. The peaking input changes as it turns on, and it pulls the splitter |

It needs the model's **current-generator plane**. A composed model names it. For another model the designer names the
internal nodes, as in harmonicaRF, or gives the parasitic network to remove. Without either, the tool works at the access
plane and says that load lines are extrinsic.

The benches short the gate and drain harmonics, so the laws they give hold only where the design shorts them too: a level-2
comparison against HB must terminate the gate harmonics as the benches did (DOH-6 found a systematic back-off phase offset
until it did). The laws are tables of current against gate swing, one column per extraction load, read by the drain swing
each load made; the drain-swing dependence is what carries the load into the phase. DOH-6 extracts at the pins and says so.
Each load bench resonates the drain's own capacitance with a shunt inductance (DOH-6b), as the design's first shunt
inductance does, so an extraction load is the load the current generator sees: without it the highest extraction load
looked like 0.8 of itself at a −38° angle, and the design's main asked for drain swings no sweep had reached. The loads run
from 0.7·Ropt to the back-off load plus one at twice the back-off load, where the drain sits at the knee from small drive,
and the sweeps take 14 drives (10 left the knee between rows: 0.35 dB at one back-off point). Level 2 carries its own knee,
so the level-1 swing limit is not applied to it.

**Load-pull data in place of a model** (DOH-6b). A load-pull file gives level 2 |I1| against gate swing and load (from
the output power, the load, the power gain and the input impedance), the DC current, the input capacitance under drive and
the AM-PM. It never gives the phase of I1 to the gate voltage, Cgd, Cds or the device with the drain driven and the gate at
bias, so those stay the model's (or level 1's). The tool reads the file and draws it against the laws; it does not yet
build laws from it alone.

**A designer with measurements but no model** can give load-pull data instead: the loads for best power and for best
efficiency at back-off, and the off-state S22. That is enough for phases 3 and 4.

### 7.4 Is this part Doherty friendly?

A one-page report for a device with a fixed internal match. It can be run with nothing else designed.

At one frequency every lossless internal match can be used: some external network completes the inverter. **What an
unsuitable part costs is bandwidth, not possibility**, so the report is about bandwidth:

1. **Electrical length** from the current generator to the lead, as the main and as the peaking device.
2. **What is left to add** outside to reach a working total (90° for a main path, 0° or 180° for a peaking path), and
   whether it is positive. If the part has already used more than its total, the next one is 180° further, and the table in
   §6.4 shows the price: 25 % becomes 8 %.
3. **Which role suits it**: main, peaking, or either, including the inverted arrangement, where the inverter is in the
   peaking path.
4. **Off-state**: how close to an open the peaking path can be made, how far that rotates across the band, and the
   power lost in it at the break point.
5. **Load-modulation reach**: the loads needed at the lead at peak and at back-off, marked on the part's own contours.
6. **The bandwidth ceiling** with the best external network of reasonable size, beside the same die with no internal
   match.
7. **What to change inside**, if any segment may be changed: the wire, capacitor or lead value that raises the ceiling
   most.

The verdict is a sentence. An invented example: "As a main device this part supports 11 % at 8 dB; its internal match uses 140°,
so the board must add 130° to reach 270°. A shorter output match would allow 24 %." It is the sentence a product team
needs before the package is frozen.

### 7.5 Parallel dies, and the odd mode

High-power devices are often two dies in parallel, for example 2 × 25 mm for the main and 2 × 50 mm for the peaking device. Such
a device has two modes. In the **even** mode the dies work together, and this is the amplifier that is designed. In the **odd**
mode they work against each other, and the point where they join is a virtual ground:

```
  even mode                                    odd mode
  die A ─ wires ─┐                             die A ─ wires ─┐
                 ├── match ── load                            ╧  virtual ground: the match, the load
  die B ─ wires ─┘                             die B ─ wires ─┘  and the outside world are not seen
```

So **nothing at the amplifier's ports can damp or reveal an odd-mode oscillation**: not the match, not the load, and not a
stability factor calculated from the external S-parameters. Each die is left with its own wires, gate and drain, an inductance on each side of
its feedback capacitance, which is an oscillator circuit.

It is the normal case, not a rare one. Two 25 mm dies joined through 0.05 to 0.2 nH per side, with round-number device values
(0.25 S/mm, 1.2, 0.04 and 0.35 pF/mm) **[checked]**:

| Gate / drain inductance per die | Odd mode with no resistor | Gate-to-gate resistor for 5 % damping |
|---|---|---|
| 0.05 / 0.05 nH | grows, 3.8 GHz | 6 Ω |
| 0.10 / 0.05 nH | grows, 2.8 GHz | 13 Ω |
| 0.10 / 0.10 nH | grows, 2.6 GHz | 7 Ω |
| 0.10 / 0.20 nH | grows, 2.2 GHz | 4 Ω |
| 0.20 / 0.10 nH | grows, 1.9 GHz | 14 Ω |

Those frequencies are those of the half circuit with no input resistance; with §8.8's 0.5 Ω per 25 mm the first two cases do not grow (DOH-5). Those frequencies are in or next to the operating band. A resistor between the two drains, alone, did not stabilize any of
these cases. A resistor between the gates did, and because equal dies have no voltage across it in the even mode, **it costs
no gain**. The real values depend on the device, which is why the tool calculates them.

What the tool does:

1. **Phase 3:** asks for the number of dies and where they join, at the gate and at the drain. It calculates the odd mode at
   once, from the extracted device and the wire values, and proposes the bridge resistor with its margin.
2. **Phase 4:** keeps the bridge resistors as elements of the network, shows their dissipation when the dies or wires are not
   equal, and repeats the check when a wire array or an EM result replaces the estimate. Mutual inductance between the
   dies' wires has opposite sign in the two modes, so it must be included.
3. **Phase 5:** places each die separately (D-9) with WSProbes at every gate and drain, and checks small-signal and under drive
   (§7.6).
4. **Yield:** repeats the check with the dies, wires and resistors varied.

The same check covers two further loops: between the **main and peaking devices**, through the combiner and the splitter, which
is also invisible as a port measurement; and between the **cells inside one large die**, when the model has separate cells.

### 7.6 Stability: the classic checks and the WSProbe

Both are used, because they answer different questions. The classic factors say if the amplifier is safe with any source and
load. The WSProbe looks inside, at the loops the ports cannot see. Neither replaces the other.

| Check | Catches | When |
|---|---|---|
| **K, μ and stability circles**, at the amplifier's ports, at each device and at each stage, from near DC to past the device's gain limit | Oscillation provoked by a source or load, bias-circuit trouble at low frequency | Phases 3 to 5 |
| **WSProbe at every gate and drain**: start-up test and stability margin | Internal loops: odd modes between dies, main to peaking, driver to final | Phases 4 and 5 |
| **NDF** | Counts unstable poles of the whole circuit, so it says if a probe has been missed | Phase 5, small signal, when the models allow it |
| **WSProbe under drive** (harmonic balance) | Peaking devices once they conduct; parametric and half-frequency oscillation | Phase 5 |
| **Multi-probe analysis** over all the gates | Which group of dies oscillates against which, with three or more | Phase 5 |
| **Margin against source and load mismatch** | How an antenna VSWR moves the margins | Phase 5 |

**The case that shows why.** The two 25 mm dies of §7.5, 0.10 nH gate and 0.05 nH drain, run in circuitRF **[HB]**:

| | No gate resistor | 8 Ω between the gates |
|---|---|---|
| S-parameters at the ports | | identical |
| K and μ at 2.78 GHz | 5.0 and 1.8, "unconditionally stable" | the same |
| WSProbe at either gate | **margin collapses at 2.78 GHz** | −14 dB at worst |
| NDF | **2 unstable poles** | 0 |

The hand calculation of §7.5 gave 2.76 GHz. The same dies as a peaking pair, biased off and then driven at 1.99 GHz:

| Gate drive, peak (conducts above 1.0) | No gate resistor: start-up found | Gates joined by 6 Ω |
|---|---|---|
| 0.6 | none | none |
| 1.2 | none | — |
| 1.3 | **2.84 GHz** | — |
| 1.6 | **2.84 GHz** | — |
| 2.5 | **2.84 GHz** | none |

A separate time-domain calculation agrees: with no resistor the odd mode starts to grow between drives of 1.3 and 1.6, and with
6 Ω it always dies away. **At its bias point this peaking device passes every test there is.** That is why the check under drive
is not optional.

**How the tool uses it:**

- **Probes are placed for the designer.** Every cell the tool writes has a WSProbe at each die's gate and drain, named by die. The
  probe is transparent, so the same cell serves for performance and for stability.
- **Two readings, both shown.** The *start-up test* says whether it oscillates, and at what frequency. The *margin* says how close it is:
  below −15 dB deserves a look, and below −12 dB there is negative resistance at that node. A poor margin with no start-up is a
  warning, and a start-up is a failure.
- **One map for the peaking devices**: worst margin over drive and band, with start-ups marked. The scoreboard shows the worst
  case and which loop it is in.
- **A cure is proposed and priced.** For an odd mode, the bridge resistor. For a port or low-frequency problem, a series or
  shunt gate network. Each with its effect on gain and efficiency.
- **Optimization keeps the margin as a goal**, so a better efficiency is not bought with an oscillation.

**Limits, stated in the tool.** The sweep must be fine enough to see a narrow resonance, so it is refined round each dip. The
NDF needs models whose controlled sources circuitRF knows; with a closed model, the probes are used alone. The check under drive
takes one or two tones, not a modulated signal, so a modulated design is checked at several drive levels instead. And "no
start-up found" is reported with the frequency range, drive levels and probes it covers, never as "stable".

---

## 8. Phase 4 — Networks

### 8.1 Input: bias, split and phase

**What theory needs.** For a class-C device turning on at βB, conduction at peak is φ = 2·arccos(βB), and the peaking
device needs a drive-times-size product k = πα/(φ − sin φ) relative to the main. Taking gate drive power as proportional
to W·V² **[checked]**:

| Design | Peaking current capability needed | Input power, peaking over main | Gain given up in the split |
|---|---|---|---|
| 6 dB, α = 1, equal size | 1.28 × main (more than it has) | 8.2 dB | 8.8 dB |
| 6 dB, α = 1, peaking 1.28× | 1.28 | 7.1 dB | 7.9 dB |
| 6 dB, α = 1, peaking 2.56× | half used | 4.1 dB | 5.5 dB |
| 8 dB, α = 1.51, peaking 1.80× | 1.80 | 7.0 dB | 7.7 dB |
| 8 dB, α = 1.51, peaking 2.98× | 0.6 used | 4.7 dB | 6.0 dB |
| 8 dB, α = 1 (complex load), peaking 1.13× | 1.13 | 3.9 dB | 5.3 dB |

The answers this gives a designer:

- **Asymmetry is two ratios.** The power ratio follows from the OBO. The periphery ratio must be larger, because class C
  uses its current capability poorly.
- **Gain is the hidden cost of ideal Doherty action.** An equal split into equal devices cannot reach full modulation at
  6 dB. That is why practical designs turn the peaking device on early.
- **Early turn-on trades efficiency for linearity.** At 8 dB, moving turn-on to 0.9 of nominal costs 6 points at the
  break point but only half a point of average efficiency, and cuts the AM-AM droop from 0.7 to 0.2 dB. At 0.8 the average
  is down 3 points **[checked]**. Average efficiency is the one that counts, so the tool plots both against gate bias.

**What practice needs.** Those laws assume fixed gate impedances. Real ones vary with drive and frequency, so the practical
assessment is an HB sweep with level 3 devices over peaking bias, split and phase offset, at several frequencies,
shown as maps of average efficiency, AM-AM and AM-PM with the theory point marked. The designer sees how far the real
optimum is from theory, and how flat it is. A flat optimum survives production.

**What the second drive is worth.** Worst efficiency at back-off over the bands, ideal and lossless, centre frequency chosen
for each **[checked]**:

| Case | 90° inverter, one input | same, two drives | with 180° peaking path, one input | same, two drives |
|---|---|---|---|---|
| B3 + B1, 9 dB | 63 % | 73 % | 75 % | 75 % |
| Low band, 8 dB | 58 % | 70 % | 72 % | 73 % |
| B3 + B1 + B7, 8 dB | 49 % | 64 % | 63 % | 69 % |

**A better output network gives most of what a second drive would.** The study agrees: with the network fully optimized, the second
drive gave the two-way no better average efficiency. For B3 + B1 it gives all of it, so there is nothing to
buy. Only the three-band case still leaves a gap, 6 points. This is how the tool uses the benchmark: a large gap says the
output network, or the splitter's phase over frequency, is leaving efficiency behind, and a small one says stop working on
the drive. The two-drive phase against frequency is shown beside what the splitter gives, so the frequency to fix is visible.

Also in this phase:
- **Phase alignment across the band.** The tool computes the phase difference wanted at each frequency, then fits a fixed
  offset plus a delay, since a line is what will be built, and shows the remaining error.
- **One input is the product.** A passive splitter sets a fixed power ratio and phase against drive, and only the frequency
  dependence its own network gives. The tool designs it: uneven split, type (coupler, or Wilkinson with a delay line), phase
  offset and delay, with each device's drive-dependent input impedance as its load, and the isolation between its outputs
  as part of the stability loop (§7.5).
- **Two inputs is a benchmark.** A second RF chain is expensive and telecom products avoid it, but it shows what the
  output network could do if the drive were perfect. Amplitude and phase are then free at each frequency and drive level.
  It is off by default, adds one curve marked **two drives (research)** to the plots, and never feeds the scoreboard.
  The benchmark at each frequency is the efficiency at the back-off with the peaking current's amplitude and phase relative
  to the main's free, each drain held to its swing limit, class-B DC (DOH-11; it reproduces the table above to half a point).
- **Bias that moves with the envelope** is allowed as a law of gate voltage against drive, since it decides how hard the
  peaking turn-on can be. Its bandwidth is the signal's, and the tool states that.
- **Threshold spread.** Peaking turn-on is a threshold voltage. The sensitivity to it is shown beside the bias, and a yield
  run is offered in phase 5.

### 8.2 Output: from target to circuit

The targets are the loads each device should see at peak and at back-off, at each frequency, and the peaking off-state. The
steps:

1. **Put the device in the network.** Cds, wires and any locked segment are elements of it. Then compare three ways of handling Cds:
   absorbed into the inverter, resonated by shunt wires, or partly each. For one bare inverter absorbing is the wider (26 % against 19 % at 2 GHz,
   18 % against 12 % at 5.6 GHz **[checked]**). For a complete high-power network it is often the reverse, so nothing is assumed (§8.7).
2. **Choose a topology** for each path and the common network from a list: lumped π or T, tee-line, stepped line,
   coupled or multi-section, with short-circuited stubs that double as bias feeds.
3. **Solve** for starting values in closed form at band centre.
4. **Optimize** the free segments together over the band and over drive, on the instant evaluator. The score is average
   efficiency, peak power, AM-AM and AM-PM over the band, **not** impedance match. A network that misses the impedance and
   holds the efficiency is a good network.
   The search starts from several points and shows how much the answers differ, because one run can land 1 to 3 points short, and at times
   more. It also has limits on gain spread, AM-PM and overdrive: without them it buys efficiency with 9 to 13 dB of compression.
   Production spread is in the score, since the nominal best is often a fragile one.
5. **Check it can be built**: width, gap and length limits from the technology, inductor Q, wire current, capacitor
   values and voltages. A violated limit is a bound on the optimizer, so it is never discovered later.

Loss is included from step 4 on, because it removes combiners that only work without it. Harmonics are watched from here on
(§8.4).

**Know the wires before the network is designed.** With the two-way of §6.5 left unchanged, 30 % more or less Cds costs about 4 points at
8 dB. Half the wire inductance costs 6, and double costs 10 points and a third of the peak power. Redesigned for the new value, nearly
all of it comes back **[study]**. So the tool asks for the assembly first, and shows the sensitivity to each wire value beside the result.

### 8.3 Upgrading a segment

Right-click a segment → **Make physical** (line on the technology's substrate, inductor, wire array) → **Simulate by EM**
(planar, or 3D for wires and package). The old and new responses are overlaid, and the ledger gets a row. The coupling between
the main's and the peaking device's wires, and between them and the capacitor wires, belongs to one wire-array segment
spanning both paths, so it is not lost by modelling each path alone.

### 8.4 Harmonics, input and output

Harmonics are usually looked at last, when the network that sets them is already fixed. The tool tracks them from the first real
network, asks nothing of the designer, and speaks up only when they cost something.

**What they can cost.** The ideal 8 dB Doherty in circuitRF, class-B main and class-C peaking, all other harmonics shorted **[HB]**:

| Second harmonic at the two drains | Peak power | Efficiency at 8 dB | Average efficiency | AM-AM spread |
|---|---|---|---|---|
| Shorted | 0 dB | 76.8 % | 65.2 % | 0.7 dB |
| Short, 30° off | −0.5 dB | 76.6 % | 64.3 % | 0.8 dB |
| Short, 60° off | −1.4 dB | 74.9 % | 62.0 % | 1.5 dB |
| Short, 90° off | −2.0 dB | 72.2 % | 59.3 % | 2.1 dB |
| No harmonic control, combiner only | −2.7 dB | 67.0 % | 55.3 % | 2.8 dB |

| Second harmonic at the gates, drains shorted | Peak power | Average efficiency |
|---|---|---|
| None | 0 dB | 65.2 % |
| 10 % of the fundamental, best phase / worst phase | +0.1 / −0.4 dB | 67.2 / 62.3 % |
| 20 % of the fundamental, best phase / worst phase | +0.1 / −1.0 dB | 68.5 / 58.6 % |

These devices have no nonlinear capacitance, and the knee is simple, so the numbers show the size of the effect and not a
prediction. **10 points of average efficiency and 2.7 dB of peak power is as much as any other choice in this document.** And at the
gate, the phase alone decides if a harmonic helps or hurts.

**What is particular to a Doherty:**

- **The two devices share their second harmonic.** A 90° inverter is 180° long at 2f₀, so it connects the two drains directly there.
  In the run above a short at **either** device did the work of both. That is useful, since one trap may serve two devices. It
  is also a hazard: each device's harmonic load contains the other's harmonic current, so it changes as the peaking
  device turns on, and tuning one device alone in load-pull does not show it.
- **It holds only near the centre.** Away from it the line is not 180° at 2f₀, and the sharing turns into a mismatch. For the
  three-band case the second harmonic runs from 3.6 to 5.4 GHz and the third from 5.4 to 8.1 GHz.
- **The class-C device makes more harmonic current**, and its gate drive is the larger of the two, so its input harmonic is the one to
  look at first. At the gate it also moves the turn-on point, and so the AM-AM.
- **For a packaged part the internal match decides.** Its shunt capacitor and wires may already set the harmonics, for good or bad, and
  the board cannot change them. This is one more line of the Doherty friendly report (§7.4).

**What the tool tracks:**

| From phase | Tracked |
|---|---|
| 3 | Second and third harmonic load at each current generator and gate, from the fixed segments alone |
| 4 | The same over the band, on a Smith chart, with the region that costs under 1 point of efficiency drawn on it |
| 5 | The **active** harmonic loads from HB, including the other device's current, against drive and frequency, for drain and gate; drain voltage and current waveforms; peak drain voltage against breakdown; harmonic power at the output |
| 5 | **The harmonic row of the efficiency ledger** (§3.1): how many points harmonics cost, at each frequency and for each device |

- **How the cost is found.** Phase 4 reads the second harmonic at each current generator against the drain table above, taken in HB
  over |X₂|/Ropt (DOH-10b; the table is in brief DOH-10's findings), and speaks up only for what the network adds to Cds alone: Cds by
  itself is about 1.4 Ropt at 2f₀, which the table prices at about 9 points on every design, and a trap is a phase-5 variable.
  With full models in phase 5, the tool turns the phase of the harmonic load at each device's access plane through a full
  circle in HB and reports the gap between the present point and the best. A small gap means harmonics are finished.
- **A warning names the device, the frequency and the cure**, for example: "Peaking gate, second harmonic, costs 2.1 points at 2170 MHz. A
  short 40° shorter would recover it." The cures offered are a trap stub, its length or position, or a bias feed that also serves
  as one.
- **Harmonic data must exist.** An S-parameter or EM file that stops at 3 GHz says nothing about a harmonic at 5.4 GHz. The tool checks
  that every segment's data reaches at least the third harmonic of the top band, and marks the harmonic results
  **not known** where it does not, instead of extrapolating in silence. New EM runs are set to that range.
- **Harmonic terminations are free variables of the optimizer** in phase 5 and not before. Earlier, they are only kept out of the costly
  region. Designs that use harmonics on purpose, such as continuous-mode output networks for wide bands, switch them on in
  phase 4.

**The resonator at the gate.** A packaged part can short the second harmonic where it matters, at the gate pad: a MOS capacitor beside the die on wires of its own (G3), in shunt with the wires
that feed the gate (G2). Each device has its own switch (`gate2f0`); the main one is where it usually pays.

- **What is chosen**: the capacitor, and the resonance as a multiple of 2f₀. The wires follow: their inductance is 1/(ω²C) at that resonance, made by their number and loop height in the same coupled
  wire solve as every other array. They share the gate pad with G2, foot by foot, as the shunt L's wires share the drain's with the series ones.
- **It is not free at f₀.** Resonant at 2f₀, it looks like 4/3 of its capacitance across the gate at f₀. So each trial is matched and phased again before it is judged, and the input capacitor is retuned after the
  choice. The starting value is 10 pF at 2 GHz, scaled by frequency and held to half of the gate's own capacitance.
- **How the search is cheap**: the wires are drawn once. A trial puts the inductance the drawn wires are short of (or have too much of) in series with its capacitor, so nothing is solved for the wires until one is
  picked. Each trial is judged at the worst of three frequencies by the score the rest of Tune on model uses, and the choice is reported against the same amplifier with no resonator. The score is nearly flat in the
  capacitor's size, so another than the usual one has to win by 0.2 points; the list of trials is kept (`tried2f0`) and shown on the Input page.
- **What shows it**: the source impedance looking back from the gate pads, the dies taken out of the placed bench, at f₀ and 2f₀ over the band. The Review step and the report draw it from the same run.

### 8.5 The driver stage

A multi-chip module often contains the driver too, and the same designer owns both. The tool includes **one driver stage, as an option**.
It is off by default, and a design without it keeps only the two numbers the driver's designer needs: the power and the peak
power the Doherty asks for at its input.

**Why it belongs here.** The driver's cost comes straight from Doherty choices: the split, the peaking drive and the compression all
lower the gain of the final stage, and the driver pays for it. For a 100 W final at 50 % average efficiency with an 8 dB signal,
a class-AB driver at 18 to 22 % and 0.5 dB between the stages **[checked]**; the 50 %, the knee and the quiescent loss are assumed:

| Gain of the final stage | Driver average | Driver peak capability | Driver periphery at 10 W/mm | Lineup efficiency |
|---|---|---|---|---|
| 16 dB | 2.8 W | 22 to 35 W | 2 to 4 mm | 46 to 47 % |
| 14 dB | 4.5 W | 35 to 56 W | 4 to 6 mm | 44 to 45 % |
| 12 dB | 7.1 W | 56 to 89 W | 6 to 9 mm | 42 to 43 % |
| 10 dB | 11.2 W | 89 to 141 W | 9 to 14 mm | 38 to 40 % |

The range is for 1 to 3 dB of driver headroom above the signal's peak. 3 dB is what the linearizer needs if the final stage is
used to P3dB. So **the driver costs 3 to 12 points**, and 2 dB of final-stage gain is worth about 2 to 4 points of lineup efficiency. A
Doherty split that looks best on its own can lose once the driver is counted, and only a tool that holds both can show it.

**Two arrangements**, which are the same to the tool because a path may have more than one stage:

| | Driver, then split | Split, then a driver in each path |
|---|---|---|
| Drivers | One, class AB | Two: class AB for the main, class AB or C for the peaking path |
| Good | Simplest. The usual module | The split is at low power, so its loss is cheap. A class-C driver sharpens the peaking turn-on |
| Watch | It supplies all the split's lost gain | Phase tracking between two longer paths, over band and temperature |
| Usual in | Modules, boards | MMICs |

**What the tool does:**

1. **Target (phase 1):** a driver budget at once, from an assumed final-stage gain: power, periphery, lineup efficiency. The driver joins the
   power ledger, the efficiency ledger and the die plan, where a small driver die can serve many products.
2. **Load choice (phase 3).** A driver is tuned for gain and efficiency, not for most power, so its load sits nearer the
   maximum-efficiency point than the maximum-power one. The tool shows both, with the gain contours, and takes a load
   between them set by one slider. The peak power left at that load must cover the headroom above.
3. **Interstage network (phase 4).** From the driver's output to the splitter. Its load is the input of the final stage, which **moves
   with drive** as the peaking gate turns on, so the driver is load-pulled by the Doherty in normal use. The tool shows that
   path on the driver's contours.
4. **Whole lineup (phase 5):** gain, AM-AM and AM-PM of each stage and of both together. The driver's gain expansion may cancel part of the
   final stage's compression, and it is a goal the optimizer can use. The driver must not be what limits the peak.
5. **Stability:** the interstage loop gets a WSProbe (§7.6), and the driver's gates and drains are probed like any other die.
6. **Harmonics:** the driver's second harmonic is a source for the final gates (§8.4), so it is seen in the same plots.

**As built (DOH-13), assumed until §15 q2 is answered:** the driver is a level-1 device from the final stage's per-mm values,
class AB, its input matched at full drive into Ropt with Cgd in; its contours are read at 1 dB compression (at fixed full drive
the efficiency only rises into the knee). Its default size gives the 3 dB headroom at the chosen load with the final stage's
worst peak gain in band. The interstage is an L-section presenting the chosen load at full drive at the centre; the lineup
reads the final stage by the power it takes in, so its AM-AM is not the sum of the stages'.

**What is left out on purpose:** the linear pre-driver in front, and anything before it. Those go in the RF Chain Budget, which
takes this design as one block. A driver that is itself a Doherty is not drawn inside this document. It is another document (§8.6).
As built (DOH-13), the block is one Amplifier with the lineup's AM-AM at the centre as its table and its DC power at the
average output (assumed: one frequency, one DC power).

### 8.6 A Doherty driver, by reference

As built (DOH-13): the referred design is read at its own termination, which the interstage presents; the outer design's
moving load does not re-solve it (assumed).

The driver may be **another `.cpa` document**. The outer design refers to it; it does not copy it. A Doherty driver then needs
no new screens, since it is designed with the same tool, and the outer design stays as simple as with a class-AB one.

**What it is worth.** The driver at the same conditions as §8.5, with 3 dB of final-stage compression corrected by the linearizer
**[checked]**; the knee and other driver losses are assumed, and the Doherty driver's own lower gain is not counted:

| Gain of the final stage | Lineup, class-AB driver at 21 % | Lineup, Doherty driver at 41 % | Gained |
|---|---|---|---|
| 16 dB | 46.8 % | 48.4 % | 1.5 points |
| 14 dB | 45.1 % | 47.4 % | 2.3 points |
| 12 dB | 42.7 % | 46.1 % | 3.4 points |
| 10 dB | 39.3 % | 44.0 % | 4.7 points |

So it pays when the final stage has little gain, and hardly at all when it has plenty. The tool shows this number before the
designer starts a second Doherty.

**What passes between the two documents.** Each side states what it needs or gives, over the band and against drive:

| Outer design gives the driver | Driver gives the outer design |
|---|---|
| Output power needed, average and peak | Output power, gain, AM-AM and AM-PM |
| **The signal as the driver must deliver it** | DC power at each level |
| **The load it will see**: the interstage input, which moves with drive | Its output impedance |
| Band and supplies | Periphery, dies, cost for both ledgers, worst stability margin |

Two of these are easy to get wrong by hand:
- **The driver's signal is not the final's signal.** The linearizer adds drive at the peaks to undo the final stage's compression. With
  an 8 dB signal and 3 dB of compression the driver delivers about **10 dB PAPR** **[checked]**, so a Doherty driver wants its first peak
  near 9 to 10 dB, not 8.
- **The driver's load is not 50 Ω and not constant.** A Doherty is more sensitive to its load than a class-AB stage, because its combiner
  depends on it. The driver document is therefore evaluated in the real interstage load, not in the load it was designed for. An
  isolator or a pad between them is a segment like any other.

**How it behaves:**

- **Create driver** makes the second document with its Target already filled in from the outer design. **Use existing** picks a
  `.cpa` file.
- **Each value has one owner.** The driver's values are changed in the driver's document, and the outer design shows them read-only
  with an **Open** button. When the driver's document changes, the outer design's results are marked out of date and recalculated; when the
  outer design's needs change, the driver's document shows that its target has moved and offers to take the new one. Neither is
  changed in silence.
- **The reference is a relative path**, resolved by circuitRF's normal rules, so both documents move with the workspace. A missing document is
  named, and the outer design falls back to a class-AB budget, marked as such.
- **A reference that leads back to itself is refused**, naming the documents in the loop. Deeper chains are allowed: a Doherty driver may
  have its own driver.
- **In the schematic** the driver is the driver document's own amplifier cell, placed once as an instance. The whole lineup is simulated with
  full models in phase 5, so nothing depends on the summary above.
- **The two AM-AM curves are shown together.** Each Doherty has its own turn-on, and two turn-ons at the same output level add up. Moving
  one of them by a decibel can smooth the sum.

The same reference serves two other places: a class-AB driver shared by several designs, and the **set of amplifiers** of §5.3, where each
band's amplifier may be its own document.

### 8.7 High-power output match: shunt wires, and baseband

**The usual network for a 25 to 50 mm die.** Two wire arrays leave the drain. Series wires go to the package lead, often through a second in-package
capacitor. Shunt wires go to a MOS capacitor that blocks DC, and tune out most of Cds:

```
 drain ──┬── series wires ──┬── series wires ── lead ── board
         │                  │
         │ shunt wires      ┴ Cmatch (optional)
         │
         ├───────── L baseband ── C baseband, 10 nF or more
         ┴ Cshunt, 50 to 200 pF: RF ground, DC block
```

**When Cds can be absorbed, and when it cannot.** The same two-way amplifier at three sizes. Everything from the dies to 50 Ω is optimized together with
loss, for a realistic build: board lines of 6 Ω or more and 0.05 nH in each lead (§8.10 repeats it with real package leads). Worst efficiency at 8 dB **[checked]**:

| Main die (average power) | Band | Cds absorbed | Shunt stub on the board | Shunt wires | Shunt wires and Cmatch |
|---|---|---|---|---|---|
| 12.5 mm (50 W) | B3 + B1 | 76 % | 76 % | 76 % | 76 % |
| 25 mm (100 W) | B3 + B1 | 75 % | 75 % | 76 % | 75 % |
| 50 mm (200 W) | B3 + B1 | **70 %** | 74 % | **75 %** | 75 % |
| 12.5 mm | B3 + B1 + B7 | 75 % | 74 % | 75 % | 74 % |
| 25 mm | B3 + B1 + B7 | 73 % | 73 % | 74 % | 74 % |
| 50 mm | B3 + B1 + B7 | **31 %** | 61 % | **72 %** | 72 % |

- **Up to about 25 mm it makes little difference. At 50 mm shunt wires win, and over three bands they are the only answer found.** The optimizer then sets
  the main's shunt wires at 0.8 to 1.0 times the resonant value. Over two bands it also finds that design from
  every start, where pure absorption gets there from two in nine.
- **Cds itself is not what runs out.** ω·Cds·Ropt does not depend on die size: it is 0.35 at 2 GHz for 0.35 pF/mm and 80 Ω·mm. What does not
  scale is round it. Absorption needs a series inductance of about Ropt/ω, 0.13 nH for 50 mm, and lines of a few ohms, while the lead adds 0.05 nH whatever the
  die. Without the lead inductance, or with lines down to 3 Ω, the 31 % becomes 65 to 73 %, the first at 2 dB less peak power. So a large Cds is a sign of the
  problem rather than its cause.
- **Cds does set a frequency limit.** An inverter of impedance Z_T can absorb it only while ω·Cds·Z_T is below 1. That is 5.7 GHz with the node at the drain's
  swing. With the node raised to twice that (§6.6) it is 2.8 GHz, so the two choices have to be made together.
- **Shunt wires help in other ways.** The load at the lead is closer to real and moves less in reactance, the path from generator to lead is electrically
  shorter, which leaves more of the 90° for the board (§7.4), and the resonance can be placed to help the second harmonic (§8.4).
- **What they cost:** current that flows at all power levels (§8.9), loss, a capacitor in the package, and the baseband problem below.

**Baseband.** Cshunt is a short at RF and nearly open at 100 MHz, where it resonates with the inductance of the drain feed. That peak sets the signal
bandwidth (D-7). For a 25 mm main with 0.74 nH shunt wires, 100 pF, and 2 nH to the board's decoupling **[checked]**:

| Cshunt | Inductance to the 10 nF | Drain feed | Impedance stays below 1 Ω up to | First peak above 1 Ω | RF current in the 10 nF branch |
|---|---|---|---|---|---|
| 100 pF | no 10 nF | 2 nH | 76 MHz | 297 MHz | — |
| 200 pF | no 10 nF | 2 nH | 72 MHz | 213 MHz | — |
| 100 pF | 0.1 nH | 2 nH | 272 MHz | none | **176 %** |
| 100 pF | 0.3 nH | 2 nH | 233 MHz | 939 MHz | 27 % |
| 100 pF | 0.5 nH | 2 nH | 207 MHz | 755 MHz | 15 % |
| 100 pF | 1.0 nH | 2 nH | 168 MHz | 575 MHz | 7 % |
| 200 pF | 0.3 nH | 2 nH | 231 MHz | 670 MHz | 12 % |
| 100 pF | 0.3 nH | 0.5 nH | **450 MHz** | 1,007 MHz | 27 % |
| 100 pF | 0.5 nH | 0.5 nH | **417 MHz** | 835 MHz | 15 % |

(RF current is at 1.98 GHz, as a share of the current in the shunt wires. The 10 nF has 0.15 Ω in series here, less than most designs use. The RF load is left out, and it damps the peaks.)

- **The inductance to the decoupling capacitor is a designed value with an optimum, not a parasitic to remove.** It isolates the capacitor from the passband. Too little is the worst case:
  at 0.1 nH the branch resonates with Cshunt at 1.6 GHz, carries more RF current than the shunt wires bring, and loses 2.8 W at average power. From 0.3 nH the loss is below 0.1 W.
- **Too much gives the bandwidth back**, and moves the second resonance, of this inductance with Cshunt, down towards the signal.
- **A larger Cshunt isolates better and lowers that second resonance.** Without the decoupling capacitor it only makes the first one worse.
- **The feed outside the package matters as much.** Only the rows with a 0.5 nH feed cover the 365 MHz that B3 and B1 need together.
- **The capacitor is C, series resistance and self-inductance.** The designer types the inductance or the self-resonance, and the added inductance separately. 10 nF behind a total of 0.3 nH resonates
  at 92 MHz, and above that the branch is an inductor, which is what the table shows.

- **Cshunt is an input for each device**, 100 pF at first. Its slider runs from 50 to 200 pF and any value can be typed. Like any segment it can be locked, or left free for the optimizer within that range. When it changes, the
  shunt wires are retuned, because its reactance is in series with them. For the 25 mm main, 10 nF through 0.3 nH and 0.5 Ω, and two 90° bias lines **[checked]**:

| Cshunt | Shunt wires for resonance at 1.98 GHz | Stays below 1 Ω up to | High resonance | RF current in the 10 nF branch | Average efficiency lost there | First resonance with no baseband network |
|---|---|---|---|---|---|---|
| 50 pF | 0.96 nH | 198 MHz | 1,215 MHz, 20 Ω | **74 %** | 0.7 points | 394 MHz |
| 100 pF | 0.82 nH | 212 MHz | 883 MHz, 6.8 Ω | 27 % | 0.1 points | 289 MHz |
| 150 pF | 0.79 nH | 216 MHz | 715 MHz, 4.3 Ω | 17 % | under 0.1 | 239 MHz |
| 200 pF | 0.77 nH | 217 MHz | 613 MHz, 3.3 Ω | 12 % | under 0.1 | 209 MHz |

  The 1 Ω bandwidth hardly moves. What changes is the isolation, and how high and how strong the upper resonance is. **A small Cshunt needs more inductance to the 10 nF**: at 50 pF, 0.5 nH in place of 0.3 nH brings the RF current from
  74 to 35 % and the loss to under 0.2 points. Without a baseband network the choice reverses, and the smaller capacitor gives the higher resonance.

- **How much RF current is acceptable is the designer's decision.** It costs efficiency, so the tool shows the cost beside the current: at 0.15 Ω, 176 % costs 1.2 points of average efficiency and 27 % costs
  less than 0.1. At 1 Ω, 27 % costs 0.2 points **[checked]**. The designer sets the limit, as a share of current or in points of efficiency.

- **A series resistor smooths what is left.** Designers often add 0 to 1 Ω in series with the decoupling capacitor, most often 0.5 Ω, against other low-frequency resonances in the network. It is an
  input, 0.5 Ω at first. For 100 pF, 10 nF through 0.3 nH, and one 90° bias line of 30 Ω **[checked]**:

| Total series resistance | Low resonance, 22 to 27 MHz | High resonance, 0.8 to 0.9 GHz | Stays below 1 Ω up to | Average efficiency lost |
|---|---|---|---|---|
| 0.02 Ω | 6.5 Ω | 166 Ω | 17 MHz | none |
| 0.15 Ω | 1.9 Ω | 23 Ω | 18 MHz | under 0.1 points |
| **0.5 Ω** | **0.8 Ω** | **7.8 Ω** | **184 MHz** | 0.1 points |
| 1.0 Ω | no peak | 4.7 Ω | 132 MHz | 0.2 points |

  0.5 Ω removes the low resonance as a problem and divides the high one by three, for a tenth of a point. More than that lowers both a little further, but the resistance itself then adds to the
  impedance and the 1 Ω bandwidth falls. The capacitor's own resistance counts towards the total.

**When there is no baseband network.** Not every design has one, often because there is nowhere to connect it. A switch turns it off for each device. Then:

- Its parts leave the schematic, the layout, the optimizer and the checks. The values are kept, and come back if it is switched on again.
- The baseband plot stays, now with the bias lines and Cshunt alone, because that is what the linearizer will see. The limit on the first resonance becomes a note rather than a failure, as the designer has no part left to
  meet it with except the bias lines.
- **With shunt wires, it matters.** Cshunt and one 90° bias line resonate at 221 MHz, and two at 292 MHz, with nothing to damp them but the RF load. The tool says so once, beside the switch.
- **Without shunt wires there is no Cshunt and no such resonance.** The first one is at 761 MHz with one 90° line and 987 MHz with two, and the bias lines alone set the impedance below it. So off is the default there **[checked]**.

**Bias lines on the board.** Drain current usually arrives through a quarter-wave line, ended by a capacitor that is series-resonant at RF and followed by the larger baseband capacitors. At a quarter wave it is open at RF
and does nothing to the match. **Shortened, it is a shunt inductor at the lead**, which tunes out what is left of Cds and widens the match. It also has less inductance at baseband.

The 25 mm main of §5 and its peaking device, 30 Ω bias lines on both sides of each lead, and a simple network, one line for the main, two for the peaking device and two sections to 50 Ω. Everything else is re-optimized for each length.
Worst efficiency at 8 dB over the band **[checked]**:

| Length of each bias line | B3 + B1, no shunt wires | B3 + B1 + B7, no shunt wires | B3 + B1 + B7, shunt wires at 1.5 × resonance | B3 + B1 + B7, shunt wires at resonance |
|---|---|---|---|---|
| 90° | 75 % | 63 % | **72 %** | 63 % |
| 60° | 75 % | 64 % | 69 % | 53 % |
| 45° | 76 % | 69 % | 65 % | 26 % |
| 30° | 76 % | **72 %** | 47 % | 28 % |
| 20° | 72 % | 63 % | 30 % | 27 % |

- **Over three bands, shortening from 90° to 30° is worth 9 points** when there are no shunt wires. Over two bands this network does not need it.
- **Shunt wires and a short bias line do the same job.** Together they overcompensate, and the match collapses. So a part with strong shunt wires wants its bias lines near 90°, and a board designer can use
  the bias line to finish what the package leaves undone. The tool shows the **total** shunt inductance at each drain against the resonant value, so the two are never tuned blindly against each other.
- **There is a shortest useful length**, about 30° here. Peak power at the band edge also falls a little, from 1.1 to 1.3 dB below the target in the second column.

At baseband, the same 25 mm main with 100 pF Cshunt **[checked]**:

| Length, two 30 Ω lines | Baseband inductance | Below 1 Ω up to, no 10 nF in the package | With 10 nF through 0.3 nH |
|---|---|---|---|
| 90° | 1.9 nH | 74 MHz | 231 MHz |
| 60° | 1.3 nH | 105 MHz | 263 MHz |
| 45° | 0.95 nH | 132 MHz | 292 MHz |
| 30° | 0.63 nH | 179 MHz | 345 MHz |

- **Low impedance and more than one line help in the same way.** Two lines at each lead halve the inductance.
- **A single 90° line has a second trap**: its 3.8 nH resonates with the 10 nF in the package at 22 MHz and reaches 1.9 Ω, inside the signal bandwidth. 0.5 Ω in series cures it.
- **The length also moves the second harmonic.** A line that is 90° at f₀ shorts 2f₀ if its capacitor still does. Shortened, it no longer does (§8.4).

**What the tool does:**

1. The output chain (§7.1) has a template for each arrangement: series wires only, series and shunt wires, and both with Cmatch. The baseband network is
   a switch on the last two. A wire array, its capacitor and the baseband parts are free, locked or absent like any segment.
2. **The designer picks the arrangement**, and that choice is kept. Phase 4 optimizes it, and on request the others the package allows, side by side as in the table above, with how often
   the search succeeded. If another would do clearly better, a note says by how much. Nothing switches by itself.
3. **Bias lines are segments** at any lead or at the combining node. For each: one or two lines, length, width, the RF capacitor with its self-resonance, and a list of baseband capacitors with their
   self-inductance and resistance. They open at 30 Ω, with 12 pF and 10 µF. The 12 pF must be series-resonant near the RF band, so the tool
   works out the inductance that does it and warns when the part typed resonates elsewhere. Length opens at 90° and is a **slider and a free variable** of the optimizer, separately for the main and peaking devices, with RF efficiency, baseband impedance and second harmonic redrawn together.
   The line also carries the DC, so its width has the current limit of §8.9.
4. Baseband impedance is computed with the same elements, at each current generator, from DC to the widest carrier spacing. The bias lines and feeds sit at the lead, behind the series wires and the lead's inductance. The checked numbers
   above took them at the drain, except the two rows without shunt wires; at the lead the shunt-wire rows read 2 to 7 % lower in frequency. The optimizer holds the first
   resonance above a limit, and the RF current in the decoupling branch below the designer's, so RF bandwidth is never bought with signal bandwidth.
5. Series and shunt wires couple, and so do the main's and the peaking device's. They belong to one wire-array segment (§8.3).

### 8.8 Feedback capacitance

Cgd is in every nonlinear model, but waiting until then is too late. Its main effect is on the **input**, and on a Doherty it is larger than on
a class-AB amplifier, because the load moves. The input capacitance is about Cgs + Cgd·(1 + voltage gain). Between the break point and peak the main's load falls by 2.5
times, and its voltage gain with it. With 1.2 and 0.04 pF/mm and 0.25 S/mm, the feedback part falls from 1.04 to 0.44 pF/mm, so the gate is matched
at one end of the drive range and not at the other.

The 100 W amplifier in harmonic balance at 2 GHz, with Cgs and an input match in both devices and everything else ideal **[HB]**:

| | Peak power | Efficiency at 8 dB | AM-AM | AM-PM |
|---|---|---|---|---|
| No Cgd | 609 W | 76 % | 0.7 dB | 0° |
| 0.02 pF/mm added, nothing else changed | 346 W | 48 % | 2.7 dB | 19° |
| 0.04 pF/mm added, nothing else changed | **187 W** | 38 % | 4.1 dB | 22° |
| 0.04 pF/mm, inputs redesigned for efficiency | 603 W | **77 %** | 2.0 dB | **44°** |
| 0.04 pF/mm, inputs redesigned with AM-PM held to 10° | 649 W | 76 % | 2.0 dB | 10° |

**The power and the efficiency come back completely, and the phase is paid for with gain.** The first redesign needs 6 dB more drive at the main than without Cgd, and
4 dB more at the peaking device. Its main gate still turns 37° between the break point and peak. Holding AM-PM to 10° takes a further 3 dB at the main and 2 dB at the peaking device,
from a deliberately detuned input match and a different splitter phase. The sizes depend on the input resistance, 0.5 Ω for 25 mm here. With a lower one they are larger.

So the answer to "is anything needed before the nonlinear model" is yes, four things, all in phases 3 and 4:

1. **Cgd, Cgs and input resistance join the device at level 1** (§7.2), from three numbers per mm. The instant evaluator then solves input and output together.
2. **The absorbed output capacitance is Cds + Cgd**, about 10 % more than Cds here, and the off-state value depends on what the gate is connected to.
3. **The input match is designed for the whole load trajectory**, not for one impedance. The tool shows the input impedance from break point to peak, on a Smith chart,
   with the gain and the phase it causes. Matching at peak, at the break point, or between them is a visible choice.
   The search varies each match's reactance, the drive, the split, the phase offset and the peaking bias, with the output network fixed from phase 4's
   search (DOH-11). The level-1 knee is the describing function of HB's tanh knee, solved by Newton on the gate and drain phasors: limiting the swing by
   lowering the generator found a dead operating state when the gate was resonant with its drain through Cgd.
4. **The phase it causes is θPM of §6.2.** It can be turned into an advantage by choosing the phase branch, and it is the reason the branch must not be chosen before
   Cgd is in. The main and peaking devices turn in different ways, since their loads move differently.

Two further effects are checked rather than designed. The drain swing reaches the peaking gate through Cgd while that device is off, about 3 % of it with the gate open and
more when the gate network resonates, which can turn it on early. And Cgd closes the loops that the stability checks look for (§7.6). Where the process or the layout offers a
choice, such as a field plate or shield that lowers Cgd and raises Cds, the tool can compare the two devices.

### 8.9 Current and temperature: wires and board traces

A network can be excellent and still burn. High-impedance lines are narrow, shunt wires carry current at every power level, and an optimizer
uses both freely unless it is told not to.

**Wires.** The limit is **225 °C at average power, with the signal**. It can be raised to 300 °C at most. The temperature in a CW test at peak is shown beside it. circuitRF's wBond component already calculates wire temperature from the currents of a DC, harmonic-balance or
envelope run, and the tool uses the same calculation. It counts heat flow only along the wire, not into a mold or the air, so it errs on the safe side.
Current per wire that reaches 225 °C, gold, with the die end at 150 °C and the other end at 110 °C **[checked]**:

| Diameter | Length | DC | 2 GHz, peak amplitude |
|---|---|---|---|
| 1 mil | 1 mm | 1.2 A | 1.0 A |
| 1 mil | 2 mm | 0.6 A | 0.5 A |
| 1.5 mil | 2 mm | 1.4 A | 0.9 A |
| 2 mil | 1 mm | 4.9 A | 2.8 A |
| 2 mil | 2 mm | 2.4 A | 1.4 A |
| 2 mil | 3 mm | 1.6 A | 0.9 A |

The limit falls in proportion to length. At DC it rises with the square of the diameter, at RF only with about the 1.5th power, because of skin effect. Allowing 300 °C adds about 30 %.

The wires of the 25 mm main of §5 **[checked]**:

| Array | At average power, 8 dB signal | CW at full peak |
|---|---|---|
| Series, 12 wires, 2 mil, 2 mm | 150 °C, no rise above the die end | 187 °C |
| Series, 8 wires | 154 °C | **268 °C** |
| Shunt, 6 wires, 2 mil, 2.5 mm | 157 °C | 169 °C |
| Shunt, 4 wires, 1.5 mil, 2.5 mm | **270 °C** | higher |

**The shunt wires are the ones to watch in service.** They carry ω·Cds·V, and the main holds nearly full swing at all levels above the break point. So at average power they
still carry 80 % of their peak current (3.5 of 4.4 A), while the series wires carry 40 %. The series wires are hottest in a CW test at peak. The 8-wire row passes, since its 268 °C is not at average power, and the tool says that such
a test would go above 225 °C.

**Board traces.** circuitRF has no quick trace heating calculation today. railRF's via check is a current limit, and the 3D thermal solver needs a 3D model. The tool
needs a fast one: conductor and dielectric loss per length, against conduction through the board to the baseplate with the heat spreading under the trace. An estimate for
0.5 mm board, 0.6 W/(m·K), 35 µm copper, baseplate at 85 °C **[checked]**:

| Width | Impedance | Current for a 40 °C rise: DC | 2 GHz, peak amplitude |
|---|---|---|---|
| 0.2 mm | 115 Ω | 2.9 A | 1.2 A |
| 0.5 mm | 79 Ω | 5.7 A | 2.1 A |
| 1 mm | 54 Ω | 9.9 A | 3.4 A |
| 2 mm | 34 Ω | 18 A | 6.0 A |

A 0.5 mm drain feed for that main rises 12 °C at average power, and **91 °C in a CW test at peak**. A board that conducts half as well lowers every current by about 30 %.

**What the tool does:**

- Currents come from the evaluator in phase 4 and from HB or envelope in phase 5. They are the currents **at the place along the line where they are highest**, which for a
  mismatched line or stub is well above the average. DC, fundamental and harmonics are added as heat, and averaged over the signal.
- **Minimum wire count and minimum trace width are bounds on the optimizer**, worked out from those currents, so a burning network is never proposed (D-13). Since more wires lower
  the inductance, the bound and the match are solved together.
- The worst wire array and the worst trace are on the scoreboard, at average power. CW at peak is one click away. Each gives a cure: more wires, thicker wires, shorter
  ones, a wider trace, or a bias feed in parallel.
- Capacitors have the same check, since Cshunt carries all the shunt current. Its resistance and the capacitor's rating decide, so both are inputs.

**The trace calculation should be a circuitRF feature, not part of this tool**: a temperature reported by every microstrip part after a DC, HB or envelope run, the way wBond does. Any
board design would use it. It is checked first against the 3D thermal solver. It gets its own brief, before step 5 of §13.

### 8.10 The package

Often the package is given and the network has to live in it. It decides the lead's inductance and capacitance, how long the wires must be, which leads are free for bias and
baseband, and if there is room for Cshunt, Cmatch and the decoupling capacitors at all. That settles much of §8.7 before any optimization.

**What circuitRF has (built).** The **Package component**, described in [`package-library.md`](package-library.md):

- **35 types**: overmolded and air-cavity ceramic power packages that mount in a board cutout, among them 2- and 4-lead types and types with two
  extra bias or video leads (`-2` in the name), and leadless and small surface-mount ones. `circuitrf reference packages` lists them and gives each type's pins and lead values.
  No manufacturer is named, and the sizes are typical and rounded.
- **Each lead has two pins**: the outside one for the board, and the inside one (`D1i`) where bond wires land. The flange or pad is the last pin. So a wire array and a board line meet at the
  right planes, which is what the chain of §7.1 needs.
- **Its model** is a series inductance per lead with its capacitance to the flange split between the ends. The values are estimated from the type's dimensions, and `L`, `C`, `L[k]` and
  `C[k]` replace them. Neighbouring leads couple (`M[j,k]`, `Cm[j,k]`). CER-780S-4 and TO-248-4 carry factors from a 3D solve of the package alone, to 3 GHz; the other types are the estimate alone.
- **Land pattern and mounting**: cutout types draw the board opening, and the leads sit level with the board's copper.
- **wBond arrays land on it.** Each lead and the flange have a bond spot. The layout editor snaps a wire's foot to it at its height, LVS joins the foot to the inside pin, and in 3D the wire stands on the package's body.
  Wire temperature (§8.9) is then computed on the real wire lengths and end heights.
- **Dies sit inside it.** A die placed on the flange stands on it in 3D, in its own technology's stackup, and what is drawn on the inside pins stays out of the board's Update Layout and LVS.
- **3D and EM**: a 3D view made from the layout brings the package body, which can be shown, put in the solve, or hidden. So `model=em` can solve the leads, wires and flange together.
- The example **3D Package** follows the whole path with a die in a DFN: schematic, layout, wires to the leads, 3D, and an EM run beside the circuit model.

- **Its inside** (`PackageInside`): the area dies and capacitors may stand on and each lead's inner end. Given the parts as rectangles it reports the free area and each part that does not fit, with the reason.

**Not built yet**: dimensions as parameters, New ▸ Package…, corrections for the types not yet solved, and coupling across the package (between a lead and the one facing it).
Between neighbours the coupling is small on both solved types: k of 0.3 to 0.4 % and Cm of 0.5 to 1 % of a lead's C.

**What the tool does with it:**

- **Phase 1** takes a Package type, or the designer's own cell. Its lead table decides **which lead is which device**: on a 4-lead type, main on one pair and peaking on the other. A type
  with bias or video leads gives the baseband network of §8.7 its connection to the board, so the baseband switch starts on. A type without them starts with it off, unless there is room inside for it.
- **The leads become locked segments** of the chain (§7.1), with the component's L and C. They replace the 0.05 nH assumed in §8.7.
- **Wire lengths** come from the type's dimensions: lead height over the flange, and the distance from the die's edge to the inside of the lead. The room for Cshunt
  and Cmatch is read from the package's inside (the `package` host call, DOH-10b): each device's dies as one bar along its drain lead, then Cshunt and Cmatch bars between
  die and lead, with the die length per mm of gate, the die's depth and a capacitor's depth typed. An arrangement that does not fit is greyed with the reason, for example
  "no room: main Cshunt, on lead D1's inner end". The room can still be typed instead.
- **Place** writes the product as ordinary cells: the Package component, the dies on its flange, the wBond arrays between the dies, capacitors and bond spots, and the capacitors themselves, in
  schematic, layout and 3D. LVS and the EM run then check it.
- **A manufacturer's STEP file stays in the user's own workspace.** circuitRF imports it as a 3D view, to compare with the type's body or to solve. Such files often show only the outside,
  so the cavity, the floor and the thickness of the lead inside may have to be added.

**Does a real lead change §8.7?** The same comparison with each type's estimated lead in place of 0.05 nH, worst efficiency at 8 dB **[checked]**:

| Lead | Main die | B3 + B1: Cds absorbed | B3 + B1: shunt wires | B3 + B1 + B7: absorbed | B3 + B1 + B7: shunt wires |
|---|---|---|---|---|---|
| 0.05 nH, as §8.7 | 25 mm | 75 % | 75 % | 60 % | 72 % |
| TO-248-4, 0.17 nH and 0.51 pF | 25 mm | 75 % | 75 % | 63 % | 73 % |
| CER-780S-4, 0.29 nH and 2.25 pF | 25 mm | 75 % | 75 % | 63 % | 72 % |
| 0.05 nH, as §8.7 | 50 mm | 64 % | 75 % | 69 %, from 1 start in 6 | 72 % |
| OM-1230-4, 0.09 nH and 1.0 pF | 50 mm | 68 % | 75 % | **42 %** | 72 % |
| CER-1230S-4, 0.13 nH and 5.2 pF | 50 mm | 64 % | 75 % | **43 %** | 70 % |

The network here is simpler than in §8.7, one line per path, so absolute values differ from that table; the comparison across a row is what counts. Over three bands every case is 1.1 to 1.9 dB short of the peak target.

- **The conclusion of §8.7 holds with real leads**: at 25 mm the package makes little difference, and at 50 mm shunt wires are needed, more so over three bands.
- **A lead is a short line, not an inductor.** The ceramic 780's estimate is a line of about 11 Ω, 18° long at 2 GHz. Its capacitance helps as much as its inductance hurts, which is why it does no worse than the overmolded one.
- **These are estimates.** On a type without corrections, or above the range they hold to, a design that will be built in a package gets one `model=em` run of the package, wires and dies before phase 5 ends.

**A small leadless package at 3.5 GHz.** What §8.7 and the cutout package assume does not carry over to a 7 mm wide body, and the tool now asks for each of these **[built]**:

- The blocking capacitor beside the die (*Blocking capacitor*), not between die and lead: a series wire over it is 1 to 2 nH, 22 to 44 Ω at 3.5 GHz. Beside the die the series wires are 0.6 to 0.8 nH.
- Loops up to 0.6 mm, inside the mould, and a board line no wider than clears the next pad, used or not.
- The output lines meet on the peaking device's axis (*Lines join at*): its short line and the main's quarter wave come out of the layout by themselves.
- A match in the package at the gates. Without it a gate of this size shows a Q of 3 to 5, and the board's match is right at one frequency only.
- Two C-line-C matches turn the phase alike, so the lag comes from a piece of line before one of them.

The combiner on the board against one inside the package, wires and a line on a passive die, with the same dies (3.0 + 6.5 mm, 48 V, 3.4 to 3.6 GHz, harmonic balance): 56.5 to 57.0 % over an 8.2 dB signal inside and 53.9 to 56.4 % on the board,
49.5 to 49.6 dBm against 49.4 to 49.8 dBm. Inside is flatter over the band and smaller, but nothing in it can be trimmed. The tool builds both (`PackageCombiner`): in the package the main's drain wire, a line on a passive die, and the wire on to the peaking's drain pad are one quarter wave with Cds at each end, so no wire has
to be shorter than the bonding rules allow; 1.05 nH, 0.5 × 1.25 mm of line and 0.58 nH did it for 3 and 7 mm of gate at 3.5 GHz.

On a leadless package the last trim, on the transistor model, moves the input too (capacitors, lines, lag). The input is matched first for the source each gate was tuned with, at the lead, and the board's bias feeds and the real drive ratio are
not in that: moving only the output left 2 to 4 points of efficiency.

The board is trimmed with real chip parts (*Board capacitors*): at 3.5 GHz the inductance of an 0603 is 9 Ω, more than the reactance of a 33 pF DC block. The gain's fall toward peak power is part of the trim's score (*AM-AM max dB* in *Board size*), since efficiency and peak power
alone accept boards that no DPD likes.

---

## 9. Phases 5 and 6 — Circuit, and linearized efficiency

### 9.1 The hand-off

**Place** writes a cell for each block (main output, peaking output, combiner, splitter and input networks, bias), one for
the amplifier, and test benches:

| Bench | Analysis |
|---|---|
| Drive-up over the band | HB swept over power and frequency |
| Device check | The same at the current generators: load lines, loads |
| Bias, split and phase map | HB sweep |
| Small-signal stability | S-parameters: K, μ, NDF, and a WSProbe at every die |
| Stability under drive | HB over drive and band, with the same WSProbes: where the peaking dies conduct |
| Modulated | Envelope |

**Placing.** The chosen models are placed at their scaled sizes, one instance per die, with bias, WSProbes and the networks. Until a model is chosen, a
class-C device of the right size stands in, so a design can be placed and simulated from phase 2 on. It asks for a name once. Double-clicking the
amplifier in a schematic opens its `.cpa`.

**Updating.** When a value changes in the tool, the placed design is marked **out of date**, and **Update Schematic** brings it up to date. It
works like circuitRF's Update Layout from Schematic:

- **Only what changed is touched.** A new value changes that parameter: finger count, bias, line length, capacitor. The drawing, the wiring and
  anything the designer added stay as they are.
- **A new topology rebuilds one block.** If the peaking output gets another section, only that block's cell is redrawn. Each block is its own cell
  with fixed pins for this reason, so the amplifier around it is not disturbed.
- **Changes are listed first**, old and new value side by side, and applied as one step that Undo reverses.
- **A value edited by hand is a conflict, not a casualty.** The tool remembers what it last wrote. Where the schematic now differs, the designer picks for each:
  **keep the schematic's value**, **use the tool's**, or **take the schematic's value into the tool**. The last is how a tuned or
  optimized design comes back, so the plots and ledgers describe the real circuit. *Keep* pins the value, and it is shown as pinned in the
  tool.
- **Keep in step** is a switch, off by default. On, each change in the tool goes to the schematic at once, as long as there is no conflict.
- **Results know their age.** Simulated curves made before the last update are drawn faded and marked, and the scoreboard does not count them.
- **A layout follows by circuitRF's own Update Layout from Schematic**, which the designer runs. The tool does not touch artwork;
  for the packaged product circuitRF runs it once at placement (DOH-12b).

**Built (DOH-12).** Place writes, leaves first: a device cell per device (level 1: an SDD generator with Rin, Cgs, Cgd, Cds,
off-state loss and the knee, an ideal 30 mΩ harmonic short at the drain and a choke from VDD; one instance per die), an input
and an output block per device (the output block is phase 4's device side as parts, then its lines), the combiner, the bias
block, the amplifier, and the drive-up bench (each gate's source as the evaluator drives it, HB swept over drive and the band;
Pout, Pdc, efficiency). Every block's values are its VAR rows. Placed with level-1 devices, HB gives the evaluator's answer to
0.42 % in power and 0.25 points in efficiency at every point of a 5-frequency × 10-drive band map **[HB]**. Not yet: taking a
schematic value into the tool's design (a kept value is pinned instead).

**Built (DOH-12b).** With an Input step splitter, Place writes it as a cell (the Wilkinson or coupler, the delay line, and an
ideal transformer from each port to the gate's source resistance, assumed) and the benches drive it from one source; HB gives
the evaluator's answer through that splitter to 0.6 % in power and 0.12 points at centre, 3.7 % and 1.1 points inside the
band, and 18.5 % and 6.9 points at 2170 MHz, where the gates load the splitter and the evaluator leaves that out (§8.1, DOH-11). All six
benches are written (the device check reads each device's first die through its WSProbe; the stability bench has no NDF,
since a level-1 die's generator cannot be passivated through the hierarchy). With a package chosen, Place also writes the
packaged product as DOH-7 drew it by hand: a die cell per device in the die technology, the capacitors as cells, the Package
part, the wire arrays, and from them, by circuitRF's own Update Layout from Schematic, the layout with the dies, capacitors and
wires in the package and the 3D view; it passes `check` and `lvs` with no hand edits. The tool's 5 Circuit step runs any bench
from a button, with progress and Stop.

**Built (DOH-12c).** The evaluator now takes the gates' loading of the splitter: the source the gates see is a matrix (the
splitter's outputs, their match and the isolation between them), so each gate's drive follows the other gate's reflection.
Through the splitter HB then gives the evaluator's answer to 0.30 % in power and 0.21 points at every point of the band map
**[HB]** (without the loading, 18.5 % at 2170 MHz), and Place keeps the splitter. Run draws HB over the evaluator on the same
grid: the drive-up over the band, and the bias, split and phase map (phase ±20°, split 0.8 to 1.2, peaking bias ±0.4 V, over
drive, two sources at the gates) as average efficiency, AM-AM and AM-PM. Place also writes an optimizer bench: bias, split
and phase to optimize, the output network's values offered for the second stage, goals from the scoreboard. The packaged
product is wired into an amplifier of its own with a drive-up bench; its input match is still the bare gate's, so that
bench is not yet a result.

**What a placed design looks like.** Signal runs left to right, main on top and peaking below, pins on the net they name and turned to face it. The benches use the
splitter of the Input step and one source; two sources only for *two drives*, and in the map and optimizer benches. Place designs the input first if it has not been. A drive-up
comes with its data display: Pout against Pin, gain, AM-PM and efficiency.

**The packaged product in 3D.** Dies are drawn in the die technology (*Plain die*: a slab Die Thickness high with an opened bond pad metal; or any `.ctech`), gate and drain pads on one
substrate, 0.1 mm of margin around them because the real outline is not known. The board's ports are wave or wall ports on its edges with the reference plane at the
cutout, and the bias leads leave bent beside the drain or straight out of the package's ends (`plugins.md` §6.3).

Goals, tunable values and their ranges are already written into the benches, so circuitRF's Tuning, Optimizer, Sensitivity
and Yield panels work at once. The tool reads the results back, shows them on its own plots over the theory, and fills the
scoreboard and ledger.

**Optimizing with full models.** The starting point from phase 4 matters more than the algorithm. The order is bias,
split and phase first, then the networks, then all together, over band edges and centre, with goals on average efficiency,
peak power and gain shape. Each EM-backed segment uses circuitRF's existing EM-in-the-loop and correction modes.

### 9.2 What is reported

**Two views of efficiency, one switch.** Peak power changes over the band, so "efficiency at 8 dB" has two meanings, and designers want both:

| View | Question | Power at each frequency |
|---|---|---|
| **At output power** (default) | What does the amplifier draw while it delivers the watts the system needs? | The same everywhere: the specified average, or any value typed |
| **At back-off from actual peak** | How good is the combiner, whatever peak it reaches here? | The actual peak at that frequency, less the OBO. It changes over the band |

Each works for CW, average and linearized efficiency, on the efficiency plots, the band map, the scoreboard and the Compare table. A pass or fail against the
specification always uses the first. The second view labels each point with the power it stands for. A simple design shows why that is needed: classic
two-way, 100 W average, two-section match, stretched over B3 + B1 + B7, centred at 2.2 GHz **[checked]**:

| | 1805 MHz | 2026 MHz | 2248 MHz | 2469 MHz | 2690 MHz |
|---|---|---|---|---|---|
| Peak power | 443 W | 582 W | 627 W | 529 W | 333 W |
| Average efficiency delivering 100 W | 45 % | 64 % | 66 % | 58 % | 33 % |
| Average efficiency at 8 dB below actual peak | 42 % | 63 % | 66 % | 56 % | 29 % |
| … which delivers | 70 W | 92 W | 99 W | 84 W | **53 W** |

**Neither number is enough alone.** At 2690 MHz the first view looks better only because the signal's peaks are clipped by 2.8 dB, which no linearizer can repair. So the fixed-power view always
shows the **headroom** beside it, the actual peak over the peak the signal needs, and marks a point that lacks it.

**Linearized, the two views meet.** The definition in §9.3 finds the highest power that passes ACLR and EVM. The tool also gives **linearized efficiency at the specified output power**: the efficiency if
the limits are met there, and otherwise **not met**, with the shortfall in dB. This is the number to compare amplifiers with, because all of them then do the same job.

**The rest of the report.**

Peak power, gain, drain efficiency, PAE, AM-AM, AM-PM, efficiency and gain against back-off, average efficiency and average
gain for the signal, dissipation of each device at average power, and worst value over the band for each. Dissipation is
separate per device because at average power the main carries nearly all of it and sets the thermal design.

### 9.3 Linearized efficiency

**Definition.** The efficiency at the highest average output power at which the linearized signal meets both ACLR and EVM,
with the signal, crest-factor reduction and linearizer stated. It is always reported with that average power. When the design
has a driver, **lineup efficiency**, with the driver's DC power counted, is reported beside the final stage's. The linearizer's
own power is an option.

| Step | What it does | What it can see |
|---|---|---|
| **L1** | Average efficiency from the CW curve and the signal's power distribution | Nothing about linearity |
| **L2** | Drives the signal through the CW AM-AM and AM-PM with a perfect memoryless inverse, clipped at peak power | The power lost because the peak is too low. Best case |
| **L3** | An envelope run without linearization | Memory, and raw ACLR and EVM |
| **L4** | Envelope run and DPD, repeated until settled | The real number |

Average power is swept in L2 to L4, so the result is a curve of linearized ACLR against efficiency. Two amplifiers are
compared on that curve. L4 is where a Doherty with a better CW curve can lose to one with less memory.

**The DPD interface.** Until the DPD analysis exists, the tool assumes only this: a linearizer takes the wanted complex
envelope and the simulated output envelope at a stated sample rate and returns a new drive envelope and its model. Two-input
designs need one envelope per input. circuitRF's modulated source already plays an I/Q file, so that loop can be closed
without new engine work. The interface is to be matched to the DPD analysis when it lands, not the other way round.

**Built (DOH-15).** Step 6 Linearized and the ledger's last rows. **L1** is the evaluator's average over the signal's
distribution. **L2** clips the signal at each frequency's actual peak and judges the clip with the clipping table (§5.1): the
perfect inverse leaves only clipping, so a peak short of the signal's is marked clipped with its shortfall past the table's
allowance (1.0 dB at −45 dBc and 8 dB PAPR, ACLR binding). Both §9.2 views are given: the specified average (met, or the
shortfall in dB) and the highest average meeting the limits, with its efficiency. Question 6 is open, so a second, assumed
highest power holds the peak at P3dB (the linearizer keeps the whole allowance). With a driver the lineup's L2 is given beside
the final's. **L3 and L4** are the DPD analysis on the placed design (Run DPD), at the specified average output power: its two
states, no DPD and DPD, give ACLR, EVM and drain efficiency, each with its conditions (signal, CFR, model, iterations, record,
and the modulated benches' 1 Ω harmonic short). The DPD analysis closes the loop itself, so the interface above is the
analysis's: an envelope analysis, a source and an output named on one line. L2 to L4 are not swept in power yet; one
envelope record costs about two minutes on a level-1 two-way.

---

## 10. What designers usually find out late

Each is in the tool because it has no natural place in a spreadsheet-and-schematic flow:

| Issue | Where |
|---|---|
| **Signal bandwidth.** Bias-network baseband impedance creates memory that DPD must remove | 4 (bias feeds), 6 |
| **Stability**, above all odd modes: between parallel dies, and round the loop through both devices and the splitter | 3, 4, 5 (§7.5, §7.6) |
| **Load mismatch.** A Doherty's efficiency and peak power change with the angle of the antenna load, and an array's load moves with the beam | 1, 5 |
| **Drain voltage in class C.** The peaking gate sits far below threshold while the drain swings to twice the supply, which is the worst breakdown case | 3 |
| **Charge trapping in GaN.** Memory on time scales longer than the signal | 3, 6, when the model has it |
| **Thermal.** The main heats, the peaking device does not, and their drift differs | 5 |
| **Wires and traces that overheat**, above all shunt wires in service and drain feeds in a CW test | 4, 5 (§8.9) |
| **Feedback capacitance.** The gate match moves with the load, and turns the phase | 3, 4 (§8.8) |
| **Low-frequency resonance** of the in-package DC block with the drain feed | 4 (§8.7) |
| **Driver stage.** The split's gain loss is paid for by the driver. Lineup efficiency is the fair comparison | 1, 4, 6 (§8.5) |
| **Harmonics**, at the drains and at the gates | 3, 4, 5 (§8.4) |
| **Production spread** of threshold, Cds, wires and capacitors | 5 |

---

## 11. Computation

### 11.1 The instant evaluator

Phases 2 to 4 use one function: given the device laws, the networks at each frequency and the drive laws, return currents,
voltages, powers and efficiencies over a frequency × drive grid. The networks are linear, so each point is a small linear
solve with the swing limit applied (D-6). It must redraw while a control is dragged.

**One evaluator serves every architecture.** An architecture is its devices, its drive laws and an N-port network, so a new
one is added by describing it, not by writing another calculator. This is also what makes a comparison fair.

### 11.2 The simulator

Phases 5 and 6 use HB and Envelope. A two-device ideal Doherty over 21 frequencies and 50 drive levels, 1,050 HB solves at 8
harmonics, takes 2.5 s through the command line, start-up included, on the development machine **[HB]**. A full map
is therefore something to press a button for, and a reduced one can follow a slider.

### 11.3 Agreement between the two

With ideal devices the evaluator and HB must agree. They do: at 8 dB back-off, 55.1 % against 54.9 % at 0.8 f₀, and
78.5 % against 76.8 % at centre, where the difference is the small knee the HB device has and the calculation does not
**[HB]**. This comparison is a permanent test, at every device level that has an HB equivalent.

### 11.4 Showing the working

Each number and plot has **Explain**: the formula with the present values in it, the assumptions in force, and the level of
device and network used. The user page holds the same derivations. A designer must be able to reproduce any number by hand.

**Built** (DOH-4, `src/PaDesign/Working.cs`): the Explain tab lists phases 1 and 2's numbers and the driver budget with their
working; the user page (`docs/user/src/reference/pa-designer.md`, DOH-16) holds the same derivations. Phases 3 to 6
show their working as notes and readouts, not yet as Explain rows.

---

## 12. Plugin or built-in tool?

**Recommendation: start as a plugin, with the plugin system extended as below, and decide again after phase 4.**

It fits the plugin idea well in phases 1 to 4: parameters in, plots out, cells placed at the end. From phase 5 on, the
work is done by circuitRF's own analyses on placed cells, so the plugin does not have to run them itself. That is the
other reason for D-8.

The plugin system may be adapted to what this tool needs, so a missing feature is work to schedule, not a reason against a
plugin. These are the changes it needs. The test for each is that other plugins would use it too:

| # | Today | Needed |
|---|---|---|
| X1 | Parameter values are remembered per user and workspace. **There is no document to save, open, copy or undo** | A plugin declares a document type. circuitRF owns New, Open, Save, undo and the tab; the content is the parameters plus the plugin's own state. A document may **refer to another of its type**; circuitRF resolves the path, refuses a loop, and tells the plugin when the other file changes |
| X2 | The parameter list is fixed in the manifest | A **table parameter** with rows added and removed, for segments, candidates and supplies |
| X3 | Tabs, groups and splits | A **step list** down the left, with a state per step |
| X4 | An update is sent 150 ms after a change, and a dragged marker reports when dropped | A **slider**, and **live drag** with old requests dropped. Plots from a binary payload instead of JSON numbers |
| X5 | `simulate` runs S-parameters, DC and HB; it refuses loadpull and EM | Envelope, loadpull, optimizer and EM from a **button**, with progress and cancel, never from an update |
| X6 | No way to reach circuitRF's matching synthesis | A host call for the absorbing match, as `lineModel` is for lines |
| X7 | Places schematic, symbol, layout, 3D and EM setup files. A placed cell can only be **replaced whole** | Also data displays and wire-array designs. **Update a placed cell**: change named parameters, giving the value expected there; circuitRF refuses where it finds another and returns it. One undo step. Read placed values back. Double-click on the placed cell opens the document |
| X8 | A file parameter picks a file by its extension, and knows nothing of what is in it | A **device picker**: models, device cells and kit devices, with their size parameters and the names of their intrinsic nodes |
| X9 | A plugin cannot ask for wire or trace temperatures | A host call for both: geometry, materials and currents in, temperatures out, from the same code as the components (§8.9) |

**Build it so the decision stays cheap.** The calculations go in one C# library with no UI and no circuitRF references. The
plugin is a thin shell over it. If the tool becomes built-in, the library moves into `src/Design` unchanged, and only the
shell is replaced.

**It should move in if**, after phase 4: dragging the drive or frequency cursor is not smooth through the plugin boundary;
or the designer is copying values by hand between the tool and the schematic; or more than about half the plugin features
added turn out to be useful only to this tool. My expectation is that X4 decides it. It should be measured first, with a
load-line plot and one slider, before anything else is built.

**X4, measured (DOH-1, 2026-12-17).** A slider dragged for 3 s through a C# plugin drew 94 frames per second for three
plots of 21 × 50 points, against a gate of 30, and 88 through Python. At 60 slider events per second every event was
drawn. One round trip, slider to drawn frame, took 11 ms at 21 × 50 and 5 ms at 3 × 50. The process hop and the
plugin's own work were about 1 ms of it; composing and drawing the plots took the rest. So the boundary is not the cost,
and the tool goes on as a plugin. The slider, its drop-stale rule and plot data in the binary payload are kept, behind
the manifest's `experimental` flag, for DOH-3. Detail in `docs/briefs/brief-doh-1-spike-live-load-lines.md`.

**X1–X4, built (DOH-3, 2026-12-18).** They are plugin contract version 2 (`plugins.md` §3.2, §3.1, §4.1, §5.1): a
document type owned by circuitRF with the plugin's own `state` inside it, table and document-reference parameters, a
step list whose states the plugin sets, the slider without the experimental flag, a bound marker sent while dragged,
and `cursors` shared by several plots. The production drag measured 92 frames per second through Python at 21 × 50
(9 ms median), against the spike's 88 through Python and 94 through C#. Detail in
`docs/briefs/brief-doh-3-plugin-extensions.md`.

**Decided after phase 4 (DOH-12, 2026-12-18): it stays a plugin.** The three conditions, measured on what DOH-1 to DOH-11
built:

| Condition | Measured | Moves it in? |
|---|---|---|
| Dragging drive or frequency smooth through the boundary | A drag through the whole phase-1-to-4 plugin: 41 ms per update (median of 30, both sliders), of which the process hop is about 1 ms (DOH-1); the rest is the tool's own recalculation of every step, which a built-in tool would pay too | No |
| Values copied by hand between tool and schematic | Before DOH-12 every value was (Place placed nothing). Place now writes 10 cells, 64 named values in 8 blocks; Update Schematic changes them, lists a hand change as a conflict and reads values back (X7) | No |
| More than half the plugin features useful only to this tool | 11 platform features added (X1 document, X2 table, X3 steps, X4 slider and drag, X8 device picker, X9 temperature, `read`, `package`, `cell`, a placed netlist drawn, `state` on `placed`); only `package` is mainly this tool's | No (1 of 11) |

The library stays free of UI and circuitRF references, so a later move is still the library into `src/Design` and a new
shell. Detail in `docs/briefs/brief-doh-12-place-and-circuit.md`.

**Headless.** Every calculation runs from `circuitRF plugin run` and MCP with the same inputs and results.

---

## 13. Build order

Each step is usable on its own.

The briefs that build it are the DOH series, `docs/briefs/brief-doh-0-overview.md`.

| Step | Delivers | Built |
|---|---|---|
| 0 | **Spike:** plugin with load lines and a live drive slider; measures X4 and settles the shape of X1–X3 | **Built** DOH-1 |
| 1 | Evaluator library, two-way family, class-C law, **combining node**, both efficiency views, phases 1–2, candidates, both ledgers, **periphery and die plan**, driver budget. Checked as §14 | **Built** DOH-2, DOH-4 |
| 2 | Plugin extensions X1–X4 | **Built** DOH-3 |
| 3 | Segments and locks; parallel dies and the odd-mode check; the **Doherty friendly** report. Useful alone to product teams | **Built** DOH-5 |
| 4 | Choosing and scaling a model (X8); extraction from it or from load-pull data | **Built** DOH-6 |
| — | **Package component** (§8.10): built, with coupling between neighbours, EM corrections for CER-780S-4 and TO-248-4, and the inside's free area (DOH-8). Still wanted: dimensions as parameters, corrections for other types | **Built** DOH-7, DOH-8 |
| — | **Trace temperature** in circuitRF's microstrip parts (§8.9), under its own brief. Useful to every board design | **Built** DOH-9 |
| 5 | Output and input networks solved together (§8.8), the in-package arrangements, bias lines and baseband (§8.7), temperature limits (§8.9, X9), optimizer on the evaluator, physical segments | **Built** DOH-10, DOH-11 |
| — | **Decision: plugin or built-in** | **Decided** DOH-12: stays a plugin (§12) |
| 6 | Place, **Update Schematic** with conflicts and read-back (X7), HB maps, optimizer setups | **Built** DOH-12; taking a schematic value back into the design's inputs and EM from a button not built |
| 7 | **Driver stage**: load choice, interstage network, lineup results; then a Doherty driver by reference | **Built** DOH-13 |
| 8 | The three-way tapped line, then other three-device types (§6.5) | **Phases 1–2 built** DOH-14; phases 3–5 show the two-way twin; other three-device types not built |
| 9 | Linearized efficiency, with the DPD analysis | **Built** DOH-15, at the specified average; not swept in power; two-input DPD not built |
| 10 | User page, and three examples: a packaged-device board design, an MMIC, and a module with its driver | **User page and the three examples built** DOH-16 (`docs/user/src/reference/pa-designer.md`, `examples/Doherty Packaged`, `examples/Doherty MMIC`, `examples/Doherty Module`) |

### 13.1 What the build measured

Each row's detail is in its brief's Findings (`docs/briefs/brief-doh-<n>-*.md`).

| Brief | Measured |
|---|---|
| DOH-1 | The slider through a C# plugin: 94 frames per second for three plots of 21 × 50 points (gate 30); 88 through Python; one round trip 11 ms |
| DOH-2 | The evaluator library: every gate value of this note met |
| DOH-3 | X1–X4 as plugin contract 2; production drag 92 frames per second through Python at 21 × 50 (9 ms median) |
| DOH-4 | §5's 100 W target: 631 W (58.0 dBm) peak, 63.1 mm at the rating, main 25.1 mm with Ropt 3.18 Ω seeing 8.00 Ω at back-off; every phase-1 and phase-2 gate met |
| DOH-5 | §8.8 by the evaluator against HB: 615.3 W / 76.6 % against 609 W / 76 % (no Cgd), 346.1 W / 48.4 % and 187.2 W / 37.9 % at 0.02 and 0.04 pF/mm, all within the gate. §7.5's odd-mode frequencies 3.77, 2.78, 2.57, 2.20, 1.92 GHz (note 3.8 to 1.9). §7.5's gate-bridge column not reproduced |
| DOH-6 | Level-2 extraction from HB at the generator's loads: power within 0.3 dB and phase within 3° at all 9 check points. The 20.5 W/mm of §7.3 is not reproduced: HB stops converging first |
| DOH-7, DOH-8 | A two-die product in CER-780S-4-2 through schematic, layout, 3D, `check`, `lvs` and an EM dry run; lead and coupling corrections for two package types from 3D solves of each package alone |
| DOH-9 | §8.9's trace table: the microstrip model within 5.2 % (DC) and 4.7 % (RF) of the note at 0.2 to 2 mm |
| DOH-10 | §8.7 (absorbed against shunt wires, bias-line length, baseband rows) and §8.10 (package leads) met within a point or the note's spread; the §8.4 harmonic table, checked in HB, not met |
| DOH-11 | §8.8 with the input solved: evaluator within 1 % of HB on power and 0.1 point on efficiency on every row; §8.1's theory and two-drive tables met |
| DOH-12 | §11.3 on a placed level-1 B3 + B1 design (26 + 26 mm, two dies each, 5 frequencies × 10 drives): worst 0.42 % in power and 0.15 point in efficiency with two drives, 0.30 % and 0.21 point through the splitter once the gates' loading is in the evaluator. A drag through phases 1–4: 41 ms per update, about 1 ms of it the process hop |
| DOH-13 | The lineup's moving load against HB at 1979 MHz: VSWR 1.0004 to 1.0009 at three drives, output within 0.3 %; over the band VSWR ≤ 1.0017. Packaged, the evaluator against HB: saturated power within 3 %, but 19 to 53 % apart over drive (not met): the package's gate-drain coupling is not in the evaluator |
| DOH-14 | The three-way tapped line in the evaluator; §6.5's gate against the study not met (no turn-on pair holds the gain spread to 3 dB with single conduction laws on quarter-wave lines) |
| DOH-15 | §9.2's three-band design: peak and L1 at every frequency to the note's digit. L4 on the placed B3 + B1 design at 1979 MHz and 100 W: ACPR1 −36.7 dBc after one DPD iteration (−45 not met), EVM 2.25 %, drain efficiency 51.2 % (52.2 % without DPD) |
| DOH-16 | The packaged example (B3 + B1 in CER-780S-4-2, wires 24/2/36/2): at most 27.3 W (29 %, at 0.8 of full drive) at 1987.5 MHz in HB of the placed design and 37.6 to 136 W at the band's other four frequencies, with its staged runs on the workspace's board, against 540 W with the network's own wire values. Make physical: main series 0.29 nH against 0.05 nH wanted, peaking series 0.22 against 0.05 nH, peaking shunt 1.19 against 2.12 nH. The MMIC example (n78, 5 W average, 28 V GaN, chain with no wires or leads): 38.8 W and 65 % at 3550 MHz at full drive, 27.3 to 38.8 W peak and 59 to 63 % at 8 dB below peak over the band, against 32 W designed. The module example (B41, 8 W average, 28 V GaN, with driver; lead 0.224 nH per path): lineup 63.3 W and 51 % from one supply at 2593 MHz, 35 to 38 % at 8 dB below peak; the Doherty alone 51.8 W, 49 % |

### 13.2 3D EM

The **3D EM** step simulates the placed design a second time on its solved metal, beside the line models, which every other step keeps using. Place writes what is solved: the product's
view, the board's, and the board's two sides as cells of their own (`EmBlocks.Sides`), each with its setup (`derive.em`): 0 Hz to the fifth harmonic, the mesh sized at a frequency
of its own, bond wires round or, where asked, as ribbons. *Split* solves three and joins them at the edge of the board's opening; *One solve* solves the board as placed. `EmBlocks.On` puts the results into the bench in place of
the metal, with every die, capacitor and chip on its own port, so the readings of §9.2 are unchanged. A solve is kept until its drawings change. `src/PaDesign/RESOLVED.md` has the sizes measured.

**Rematch on 3D** moves the board's lines, the input capacitors and the four drain loops on the solved package (`EmBlocks.Resized`), the loops first by themselves. wBond then turns each change of inductance into a
loop height, kept in the state as `emLoops` over the heights *Simulate wires* found, and dropped when the wires are designed again. With *Resize drain wires* off only the board moves and the package's solve is kept.

---

## 14. Verification

**Done for this note**, in stand-alone scripts and then as a netlist in circuitRF:

| Check | Result |
|---|---|
| Closed form of θ against a numerical solve of the lossless condition | Equal at every ratio tried |
| Complex-load design against the black-box design | Same θ to 0.01° at 8, 9 and 10 dB |
| 1 dB back-off efficiency bandwidth of the quarter-wave Doherty against the published table (14, 18, 23, 28, 34 %) | 14.4, 18.4, 22.8, 28.0, 33.9 % |
| Phase distortion helping one branch and hurting the other | Reproduced, with the published overvoltage |
| Two-port for unequal supplies: swings at limit, lossless residual | 1.0000, below 1e-14 |
| Evaluator against circuitRF HB | §11.3 |
| Scaling by fingers at fixed gate width | §7.3, in HB, from 2 mm to 25 mm |
| Architecture study against circuitRF HB | §6.5, for the two B3 + B1 designs. The other architectures, harmonics, stability and EM were not checked |
| Harmonic loads at drain and gate | §8.4, in HB with ideal devices. To be repeated with a full model |
| Combining impedance, real and complex | §6.6; a second evaluator, written for rev 2, which first reproduced the §5.3 table to within a point. Node families solved exactly; bandwidths are the best found by search, within 1 to 3 points |
| Absorbed against shunt wires | §8.7; 9 to 14 starts per case, best found. Fundamental only: no harmonics, coupling between arrays, or EM |
| Baseband impedance | §8.7; linear circuit without the RF load |
| Package leads | §8.10; 6 starts per case, best found, with the Package component's estimated L and C as a π. Fundamental only |
| Bias-line length | §8.7; 8 starts per case, best found, fundamental only. The same length at both devices |
| Feedback capacitance | §8.8, in HB with ideal current generators and linear capacitances, at one frequency. To be repeated with a full model |
| Wire temperature | §8.9, with circuitRF's own wire calculation |
| Trace temperature | §8.9; closed form, not yet compared with a thermal solver or a measurement |
| Odd mode of two parallel dies | §7.5; natural frequencies of the half circuit, with assumed device values. Confirmed in circuitRF by WSProbe, NDF and HB, §7.6. To be repeated with a full model |
| Power ledger and die-plan example | §5.1, §5.2; loss, roll-off and spreads are assumed inputs, not measurements |

**For the build**: the same cases as tests; each architecture against its published curves; a round trip that places a
design and simulates it, where HB with level-1 devices must match the evaluator; and one real amplifier with measured data
that can be published. The B3 + B1 case is the first complete example.

**Done in the build:** the round trip (DOH-12, §13.1) and the B3 + B1 case as the first complete example, in a package
(DOH-16, `examples/Doherty Packaged`). Each architecture against its published curves was checked for the two-way family
and the three-way tapped line (DOH-2, DOH-14). One real amplifier with publishable measured data is still wanted.

---

## 15. Open questions

1. **The combined signal.** 9 dB PAPR for B3 + B1 together is an estimate. It should be confirmed with a real two-band signal
   after crest-factor reduction, which the Signal Designer can make.
2. **A device to develop against.** circuitRF ships a synthetic 48 V GaN model that can serve, scaled by fingers. At 80 Ω·mm it gives 14 W/mm
   with self-heating off, more than the 10 W/mm used here. Is there a real model at this size, and may its results be shown in the repository?
3. **The DPD analysis**: its inputs and outputs, and which models it fits. One input is enough; two matter only for research.
4. **Three-device designs**: is about 3 to 6 points of average efficiency worth a third device, a quarter more periphery and 3 dB of AM-AM?
5. **Which internal segments** can typically be changed for a packaged product? Assumed now: both wire arrays, Cshunt, Cmatch and the baseband parts, but not the lead. Is that right?
6. **What the linearizer leaves behind** in a typical product. It decides how much of the 1 dB allowance in §5.1 is usable.
7. **Maximum current per mm**: is it known separately from the 10 W/mm figure? It settles the class-C step.
8. **100 mm dies**: is there side-by-side data against two 50 mm or four 25 mm dies, or pulsed IV on both?
9. **Die plan**: is 20 % oversize acceptable, and are split main or peaking dies on one chip wanted?
10. **28 V process values**: 4 W/mm and 70 Ω·mm (the maximum-power load) are approximate. Cds per mm and the typical average power are
    still needed.
11. **Final-stage gain at P3dB** in a typical product, at 2 and 2.7 GHz. It sets the driver's size and its cost.
12. **Packages** (§8.10): should the tool start with the four-lead cutout types, and is a two-device type with video leads the usual starting point? The open questions of `package-library.md` apply too.
13. **Trace limit**: is 40 °C above the baseplate right, or should it be an absolute board temperature?

# DOH-5 — phase 3: devices, segments and the Doherty-friendly report

**Status: done 2026-12-18; §7.5's bridge-resistor column not reproduced (see Findings).** Series overview: `brief-doh-0-overview.md`. Needs DOH-4.

Read: `docs/design/doherty-designer.md` §7 (segments and locks, four levels of device, parallel dies and the odd mode, stability,
Doherty friendly), §8.8 (feedback capacitance), D-3, D-9, D-12; `docs/design/stability-wsprobe.md`; `src/Engine/NdfCalculator.cs`.

## Why

Real devices change the architecture's answer: Ropt, Cds, the off-state admittance, the class-C law and phase distortion (§3).
Feedback capacitance has to be in from here on, because it moves the input match with drive and turns the phase by tens of degrees
(§8.8). This phase is useful alone to a product team choosing a device.

## What to build

**R-doh5-1. The chain** of §7.1: for each output path, current generator to combining node, segments that are locked, free or absent,
each with its content (element, line, wire array, Touchstone, EM result, cell), the access plane, and a shunt branch on a segment.
The input path the same way.

**R-doh5-2. The level-1 device** (§7.2): conduction-angle current and DC, knee, Cds, **Cgd, Cgs and input resistance**, off-state loss,
from per-mm values. The evaluator solves input and output together from here on (D-12). The output sees Cds + Cgd.

**R-doh5-3. Parallel dies** (§7.5, D-9): each die kept separate in everything placed; the odd-mode check from the half circuit, with
the gate resistor that cures it.

**R-doh5-4. Stability** (§7.6): the classic checks and a WSProbe at each die, small-signal and under drive, as the note's §7.6 case
describes.

**R-doh5-5. Doherty friendly** (§7.4): the report, from the device's off-state admittance, Cds, and how much of the 90° the package and
wires use.

## Gate

Checked once, numbers in the findings. **One permanent test**: the Cgd 0.04 pF/mm case against HB.

- §8.8's table: with Cgd 0, 0.02 and 0.04 pF/mm and the networks unchanged, the evaluator's peak power and 8 dB efficiency are within
  5 % of the HB values (609, 346, 187 W; 76, 48, 38 %). Built as the note built it: same device values, same deck.
- §7.5's odd mode of two 25 mm dies: the natural frequency and the gate resistor that removes it, as the note gives them.
- §7.6's case: the peaking device that passes every small-signal test is found unstable under drive.
- UiSnapshot of the chain editor and the Doherty-friendly report.

## Findings

Checked once on one Apple-silicon laptop, in a scratch harness outside the repository; HB through circuitRF's own engine.

**What was built.**
- `src/Doherty/Level1.cs`: `PerMm` (gm, Cgs, Cgd, Cds, Rin, off-state R, per mm), `Level1Device` (conduction-angle
  generator gm·max(0, vg − threshold) with its knee), `InputPath` (source, EMF at full drive, elements to the gate pin).
  A problem with level-1 devices is solved by `JointEvaluator` (D-12): unknowns are each intrinsic gate and drain
  voltage; each generator is its describing-function conductance h·vg, iterated to its own gate swing, and the swing
  limit (D-6) lowers h until the drain is inside its limit. The output sees Cds + Cgd. `Grid` gains `GateVoltage`,
  `InputImpedance` (at the gate pin, Rin included), `AvailableInput` and `TransducerGainDb`. `Level1.FromIdeal` turns an
  architecture's ideal devices into level-1 ones with the same peak currents and turn-on, inputs matched to Rin + Cgs, and
  a shunt L absorbing Cds + Cgd at the centre. `InputMatching.Match` makes the input match "Cgs only", "at break point" or
  "at peak" (§8.8 item 3) at the plane outside the input segments, keeping the available power; `WithOffState` gives the
  ledger's off-state row.
- `src/Doherty/Chain.cs`: `Segment` (locked/free/absent; element, line, wire array, Touchstone, EM, cell; a shunt branch;
  a reference) and `Chain` (segments and the access plane), the electrical length of a chain (−arg S21 at Ropt both ends,
  so a lumped quarter-wave π reads 90°), and the plane transforms.
- `src/Doherty/OddMode.cs`: the half circuit of equal parallel dies (Lg and Ld per die, half of each bridge, Rin, Cgs,
  Cgd, Cds, off-state loss, gm), its poles by polynomial roots, the largest gate bridge that gives 5 % damping, the check
  under drive with gm averaged over the cycle (the fraction of the cycle the device conducts), and K, μ of the even mode.
- `src/Doherty/Friendly.cs`: §7.4's seven answers and the verdict sentence. The bandwidth ceiling completes the inverter
  with the one line that makes inside + line a pure inverter at the centre (A = D = 0), sets the node so the main sees Ropt,
  and joins an ideal peaking device through an ideal transformer; "one line cannot" when no line does.
- Plugin: steps **3 Devices** (per-mm values, input match, level 1 against ideal), **Chain** (the chain table, device
  outwards: path, segment, state, what it is, value, °, shunt or file, access), **Dies and stability** (dies, wire L per
  die, gate bridge; odd mode and the check under drive), **Doherty friendly** (verdict and table). The efficiency ledger's
  "peaking off-state loading" row is filled. All new params are in `HeavyKey()` (none excluded).

**Gate.**

| Case | Note | Measured | |
|---|---|---|---|
| §8.8, no Cgd, peak / η at 8 dB | 609 W / 76 % (HB 609.27 / 76.1) | 615.3 W / 76.6 % (knee 0.5 V); 630.0 / 78.5 with no knee | met (+1.0 %, +0.7 %) |
| §8.8, 0.02 pF/mm | 346 W / 48 % (HB 346.17 / 48.4) | 346.1 W / 48.4 % | met |
| §8.8, 0.04 pF/mm | 187 W / 38 % (HB 187.34 / 37.9) | 187.2 W / 37.9 %; AM-AM 4.13 dB, AM-PM 21.7° (HB 4.13, 21.72) | met |
| §7.5, odd-mode frequency, five cases | 3.8, 2.8, 2.6, 2.2, 1.9 GHz | 3.77, 2.78, 2.57, 2.20, 1.92 GHz (no input resistance) | met |
| §7.5, gate bridge for 5 % | 6, 13, 7, 4, 14 Ω | 5.1, 11.2, 5.2, none, 12.2 Ω (no Rin); 6.3, 13.7, 6.0, none, 13.7 Ω with 0.1 Ω | **not met** |
| §7.6, peaking pair, small signal | passes | at bias: odd mode does not grow, K 1.00, μ 1.00 | met |
| §7.6, under drive, start-up | none at 0.6, 1.2; 2.84 GHz at 1.3, 1.6, 2.5; none with 6 Ω | the same drives, 2.85 GHz; 6 Ω gives ζ 0.048 to 0.098 | met, with 2 Ω·mm input resistance |

- The §8.8 deck is the note's own: 25.1 + 45 mm at 40 V, gm 0.25 S/mm, Cgs 1.2 pF/mm, 0.5 Ω input resistance at 25 mm, a
  series-resonant input match from a source of Rin, drain tanks that absorb Cgd, a 3.1846 Ω quarter-wave inverter into
  1.2678 Ω, the peaking source 90° behind and biased 2.65 V below threshold, 50 drives. HB devices are the note's SDDs
  (softplus, tanh(vd/0.5 V) knee); the evaluator uses a 0.5 V knee as a swing limit.
- **The §7.5 bridge column.** The half circuit reproduces every frequency with no input resistance, but the largest
  gate bridge giving 5 % damping comes out 1 to 2 Ω below the table, and the 0.10/0.20 nH case cannot reach 5 % with a
  gate bridge alone (the odd mode only stops growing below 1.9 Ω). The value was not moved; the tool shows its own
  number. What the note's calculation held that this one does not is unknown (owner question).
- **Input resistance decides the odd mode.** With §8.8's 0.5 Ω per 25 mm (the tool's default, 12.5 Ω·mm) the first two
  §7.5 cases do not grow at all, and §7.6's peaking pair never starts up. §7.6's HB table is reproduced with 2 Ω·mm
  (0.08 Ω at 25 mm): the onset of growth falls between drives 1.2 and 1.3 only for a gate loss of about that size. The
  tool therefore shows the odd mode both with the device's Rin and with none, and proposes a bridge for each.
- **The check under drive** uses gm times the fraction of the cycle the device conducts: a small signal at the odd-mode
  frequency sees the time average of gm(t). It is the instant counterpart of the WSProbe under drive; the probes
  themselves go into placed cells in phase 5 (DOH-12).
- **K and μ** are of the even mode at the joins at 50 Ω. With the peaking device off and no loss they are exactly 1:
  the classic test cannot tell the pair from a passive circuit, which is §7.6's point.
- **Speed.** A level-1 grid of 41 frequencies × 50 drives with the input match is 29 ms; a §8.8 point solve about 1 ms
  for 50 drives.
- **Input match "at break point"** on the §8.8 deck with Cgd 0.04: the output collapses above drive 0.9 once the swing
  limit acts. The unlimited solution is smooth; with the limit, the peaking gate (resonant with its drain through Cgd)
  falls below turn-on and its off path then shorts the node. Two operating states exist there and the limit iteration
  lands on the dead one. Not checked against HB. "Cgs only" (the default) and "at peak" (324 W, 47.6 %, AM-PM 26°) do not
  show it. DOH-11 owns the input design and should settle it.

**Permanent test** (`tests/Doherty.Tests`, one added, 150 ms): `Level1WithFeedbackCapacitance_AgreesWithHarmonicBalance`
— the 0.04 pF/mm case, the evaluator's peak power and 8 dB efficiency within 5 % of circuitRF's HB on the same deck
(three HB solves: full drive and the two drives either side of 100 W).

**UiSnapshot**, looked at: the four new steps at the panel's size, the chain table at 2200 px wide (all columns), and
the stability step with 2 Ω·mm input resistance (start-ups shown, bridges proposed). At the panel's own width the chain
table and the stability table scroll sideways.

**Assumed:** per-mm values from §7.5/§8.8 (0.25 S, 1.2 / 0.04 / 0.35 pF, 12.5 Ω·mm) and a lossless off state, both
shown as "assumed" in the Devices step; the default chain's wire and lead values are placeholders to be typed over;
level-1 widths are the first numbers (25.1 / 38.0 mm at the rating).

**Not built here:**
- The chain's segments are not yet inserted into the evaluated output network: at phase 3 the networks stay ideal with
  Cds + Cgd absorbed; the segments feed the length readout, the friendly report and (input rows) the input match.
  Touchstone, EM and cell segments are kept with their file or cell and named on screen as not read at level 1.
- Mutual inductance between the dies' wires, unequal dies and the bridge's dissipation (phase 4); the main-to-peaking loop
  and cells inside one die; NDF and multi-probe analysis (phase 5).
- §7.4 item 5's contours (no load-pull data yet); the ceiling as a peaking device.
- A problem mixing ideal and level-1 devices is refused.
- The scoreboard and η-vs-f still show phase 2's devices; level 1 is in the Devices step.

## For DOH-6

- A reduced (level 2) device can be a `Level1Device` with extracted per-mm values, or a new `IDevice` with its own
  describing function; `JointEvaluator` only needs h(|vg|), the DC law, and the linear Cgs/Cgd/Cds/Rin/off-state parts.
- `Level1.FromIdeal` keeps peak currents and turn-on and finds the gate swing; extraction should report Cgd, Cin and the
  phase "against drive and load" in the same terms so the two levels can be laid over each other (D-1).
- The input resistance per mm is the number the odd mode is most sensitive to; extraction should give it.

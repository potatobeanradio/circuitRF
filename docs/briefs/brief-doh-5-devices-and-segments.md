# DOH-5 — phase 3: devices, segments and the Doherty-friendly report

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-4.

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

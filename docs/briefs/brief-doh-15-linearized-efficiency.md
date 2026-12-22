# DOH-15 — phase 6: linearized efficiency, with the DPD analysis

**Status: done 2026-12-18; L2 to L4 not yet swept in power (For DOH-16).** Series overview: `brief-doh-0-overview.md`. Needs DOH-12. Blocked on §15 questions 3 (the
DPD analysis) and 6 (what the linearizer leaves behind) for L4; L1 to L3 can be built before.

Read: `docs/design/doherty-designer.md` §9.2, §9.3; the Envelope section of `docs/user/src/reference/simulations.md`;
`src/Engine/Envelope` (ACLR and EVM); the Signal Designer (`src/Ui/Signals`).

## Why

The number that decides a product is the efficiency at the highest average power where the linearized signal meets ACLR and EVM
(§9.3). Everything before it is a step towards it, and the efficiency ledger ends on it.

## What to build

**R-doh15-1. L1 to L4** of §9.3, each a separate number on the ledger, so the cost of each effect is visible: CW curve with the signal's
distribution; a perfect memoryless inverse clipped at peak; an envelope run without linearization; envelope with DPD, repeated until
settled.

**R-doh15-2. The DPD analysis**: a circuitRF analysis on the envelope result that fits a linearizer and applies it, with its model and
order stated. The inputs and outputs are what §15 question 3 settles.

**R-doh15-3.** Linearized efficiency **at the specified output power** and the highest power meeting the limits, both, as §9.2 defines
them; lineup efficiency when there is a driver.

## Gate

Checked once, numbers in the findings. **One permanent test**: L2 on one small case.

- L1 and L2 for the §9.2 3-band design reproduce its average efficiencies and mark the 2690 MHz point as clipped.
- L4 on a placed level-1 design: ACLR and EVM before and after DPD, and the linearized efficiency, reported with their conditions.

## Findings

**Built.** `src/Doherty/Linearized.cs` (L1, L2, the two §9.2 views, the highest average meeting the limits);
`PeakAllowance.Quality` reads the §5.1 clipping table at any clip. Step 6 Linearized in the plugin: the L1/L2 table per
frequency, the verdict at the specified average and the highest power, Run DPD (model, iterations) with the L3/L4 table and
its conditions, the ledger's L1 to L4 rows replacing the phase-6 placeholder, the scoreboard's linearized efficiency (L4 when
run, else L2), and with a driver the lineup's L2 beside the final's. Place writes a `Doherty_dpd` bench; the plugin host's
`simulate` runs a DPD analysis from a button only (refused from update and commit, as em, lp and env are).

**Gate 1, the §9.2 three-band design** (classic two-way, class C, two sections, B3 + B1 + B7, centre 2.2 GHz, 100 W, 8 dB PAPR):

| | 1805 | 2026 | 2248 | 2469 | 2690 MHz |
|---|---|---|---|---|---|
| Peak (note) | 443 W (443) | 582 (582) | 627 (627) | 529 (529) | 333 (333) |
| L1 at 100 W (note) | 45.2 % (45) | 63.5 (64) | 66.1 (66) | 58.0 (58) | 33.4 (33) |
| At actual peak less PAPR (note) | 41.9 % at 70.2 W (42, 70) | 62.8, 92.2 (63, 92) | 66.0, 99.3 (66, 99) | 56.4, 83.8 (56, 84) | 28.5, 52.7 (29, 53) |
| L2 clip at 100 W | 1.54 dB | 0.35 | 0.03 | 0.77 | 2.78 (note 2.8) |
| L2 | clipped, 0.54 dB short | met | met | met | **clipped, 1.78 dB short** |

Met. 2690 MHz is clipped; so is 1805 MHz, which the note does not mention: its clip (1.5 dB) is past the table's 1.0 dB
allowance at −45 dBc (ACLR −39.6 dBc, extrapolated past the table's last row). L2 efficiency equals L1 wherever the limits
are met, since a perfect inverse changes no drain current.

**Gate 2, L4 on a placed level-1 design** (the DOH-12c B3 + B1 two-way with its splitter; run from the plugin's Run DPD):

| 1979 MHz, Pout 50.0 dBm | ACPR1 | EVM | Drain η |
|---|---|---|---|
| L3, no DPD | −23.9 dBc | 13.2 % | 52.2 % |
| L4, DPD | −36.7 dBc | 2.25 % | 51.2 % |

Conditions: NR 20 MHz 64-QAM, CFR 8 dB (PAPR 9.5 → 7.9 dB), MP K9 M4 by ILA, 1 iteration, one 0.5 ms slot at 122.88 MS/s,
Pout driven to the specified 100 W average, 1 Ω harmonic short (assumed). **ACLR not met after one iteration** (−36.7 against
−45 dBc); EVM met. Cost: 266 s wall (CW sweep 0.4 s, two envelope runs), peak 0.8 GB. Each further iteration adds about
2 minutes, so Iterations is capped at 3 to stay inside the action's 9-minute simulate limit. L1 and L2 for the same design at
100 W: 47.7 % worst in band, highest 108 W at 48.0 %; L3/L4 read higher (52 %) because they are at the band centre and from
the circuit, not the evaluator.

**The modulated benches were wrong before this brief** (detail in `src/Doherty/RESOLVED.md`): the supply decoupling to ground
held the supply current at its HB value through a short record (drain η 24.6 % read for 29.8 %), and the 30 mΩ harmonic tank
cut a 20 MHz carrier's edges by 11 dB. CTB now returns to VDD (HB unchanged); the env and dpd benches use a 1 Ω tank (HB
moved about 1 %). DOH-12b's modulated numbers carried both.

**Choices taken with the owner away** (also in the owner questions):
- §15 q6: L2 is judged by the clipping table, the best case. The second, assumed, highest power holds the peak at P3dB.
- The 1 Ω harmonic short in modulated benches, shown as assumed in the conditions.
- DPD settings: MP K9 M4, 1 iteration by default (1 to 3), the analysis's CFR 8 dB, rate 122.88 MS/s, warm-up 5 µs.
- L3/L4 run at the centre frequency and the specified average only.

**Not done.** L2 to L4 are not swept in power, so the §9.3 curve of linearized ACLR against efficiency is not drawn, and L4's
highest power meeting the limits is not searched (it needs one DPD run per power, about 4 minutes each). The lineup's L4 is
not run (the lineup bench has no DPD analysis); the lineup is linearized at L2 only. Two-input DPD (§9.3) is not built. The
ledger pane shows about seven rows in the snapshot; its last rows (L1 to L4) were read from the reply and scroll into view.

## For DOH-16

- A power sweep of L2 (cheap) and L4 (about 4 minutes a point) for the §9.3 curve, and the highest L4 power meeting the limits.
- Use the DPD's measured ACLR, not the clipping table, once more iterations or a GMP model reach −45 dBc on a level-1 design.


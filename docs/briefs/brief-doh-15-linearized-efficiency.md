# DOH-15 — phase 6: linearized efficiency, with the DPD analysis

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-12. Blocked on §15 questions 3 (the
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

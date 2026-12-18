# DOH-4 — phases 1 and 2: target and architecture

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-2 and DOH-3 (or the built-in
shell if DOH-1 decided so).

Read: `docs/design/doherty-designer.md` §1 to §4 (who it is for, the decisions, the flow, the window and its plots), §5 (target,
power ledger, die plan, reference bands, 28 V processes), §6 (architecture). The Signal Designer (`src/Ui/Signals`).

## Why

These two phases decide most of an amplifier: how much periphery, which Doherty, which current ratio, which phase branch, and what
the best possible bandwidth is. They need only a specification, and they are useful alone to someone sizing a product.

## What to build

**R-doh4-1. The window** of §4: scoreboard on top, step list on the left, the phase's inputs, the plots, the efficiency ledger and the
notes. **Two cursors, drive and frequency, shared by every plot.**

**R-doh4-2. Phase 1, Target**, with the inputs and defaults of the table in §5, including Package (a type name only at this stage;
DOH-10 uses it), temperature limits and the power for the temperature check. The signal comes from the Signal Designer or is CW. Bands
come from the list of cellular bands or are typed.

**R-doh4-3. The power ledger and die plan** (§5.1, §5.2): periphery step by step, the class-C step, compression, and the die plan with
its sizes. The 28 V entry of §5.4. Values the note marks as assumed are shown as assumed (§15 questions 7, 9, 10).

**R-doh4-4. Phase 2, Architecture** (§6.1 to §6.4, §6.6): the two-way family with current ratio, OBO, unequal supplies as an option,
phase branch and phase distortion; **the combining impedance as a control**, real or complex, with its Smith chart plot. The advisor of
§6.4 lists computed changes, each with its cost.

**R-doh4-5. Candidates**: several named designs in one document, Compare overlays them and tabulates them. **Trade-offs** plot with the
Pareto front.

**R-doh4-6. Plots** of §4.1 that these phases can draw: load lines, V and I vs drive, load modulation, efficiency vs output power,
efficiency vs frequency **with the §9.2 switch**, combining node, band map, AM-AM and AM-PM, trade-offs.

**R-doh4-7. Driver budget** (§8.5 item 1): power, periphery and lineup efficiency from an assumed final-stage gain, in both ledgers.

**R-doh4-8. Explain** on every number (§11.4): the formula with the values in it, the assumptions, the level of device and network.

## Gate

Checked by hand and with UiSnapshot. **No new tests**: the numbers come from DOH-2's library, which is already tested.

- The reference target of §5 shows the first numbers the note gives for it, and the B3 + B1 and three-band designs of §5.3.
- Switching the §9.2 view on the efficiency-vs-frequency plot changes the values to the §9.2 table, with 2690 MHz marked for headroom.
- A candidate added, compared and removed; the document reopened shows the same candidates.
- UiSnapshot of each phase's panel and each plot, looked at.

## Out of scope

Real devices, networks, the circuit.

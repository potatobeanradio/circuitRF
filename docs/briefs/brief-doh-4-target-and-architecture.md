# DOH-4 — phases 1 and 2: target and architecture

**Status: done 2026-12-18, phases 1 and 2 in the plugin; every gate met; the 0.78 dB compression case and four small items left (below).** Series overview: `brief-doh-0-overview.md`. Needs DOH-2 and DOH-3 (or the built-in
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

## Findings

**Where it lives.** Calculations that DOH-2's library lacked are in `src/Doherty`: `Target.cs` (process presets, the
reference bands, first numbers, the power ledger with its lognormal range, the class-C step, heat at average power, the
peak allowance, the driver budget), `DiePlan.cs`, `Architecture.cs` (build, best centre, evaluate, node options, the
advisor, the Pareto front) and `Working.cs` (Explain's rows). The plugin (`src/Doherty.Plugin`) only reads inputs, calls
them and draws: `Inputs.cs`, `Designer.cs`, `Plots.cs`. Contract v2, document `.cdoherty`; bands, products and candidates
are `table` params; drive and f are sliders bound as plot cursors.

**Gate numbers** (by the real panel controller in a scratch harness, and by UiSnapshot):

- §5 reference target, 100 W: 631 W (58.0 dBm), 63.1 mm at the rating, main 25.1 mm with Ropt 3.18 Ω seeing 8.00 Ω at
  back-off, peaking 38.0 mm, derated 88.4 mm (31.6 + 56.8), node 1.27 Ω, 39:1. 120 W: 757 W, 75.7 mm, 30.1 mm, 2.65 Ω,
  6.67 Ω, 45.6 mm, node 1.06 Ω, 47:1. All as the note.
- §5.1 ledger: 63.1 / 70.8 / 79.4 / 88.4 mm, 10.0 / 8.9 / 7.9 / 7.1 W/mm; range at 80 % 80.5 to 97.1 mm (note 81 to 97);
  ranking density, roll-off, loss. Heat 65 W main, 26 W peaking. Peak allowance 1.0 dB at −45 dBc.
- Class-C step: neither 0.46 dB, both compressed 0.23 dB, early turn-on 0.40 dB, equal currents 0.28 dB, peak current
  ratio 1.80. **Main at P3dB with the peaking device not compressed: 0.72 or 0.98 dB against the note's 0.78**, depending
  on what is held equal. Not offered: compression is "neither" or "both at 3 dB".
- §5.4 28 V: swing 23.7 V, knee 4.3 V, 0.68 A/mm, node 0.44 Ω (113:1), 221 mm derated, ω·Cds·Ropt 0.31. As the note.
- Die plan, two in parallel: 5 / 4 / 3 sizes at 10 / 15 / 20 % oversize, as the note; 20 % gives 12.6 / 22.7 / 34.1 mm
  (note 12.7 / 22.8 / 34.1: the lower end of the feasible interval is taken). One die per device: 7 / 6 / 6 only with the
  50 mm cap lifted — the note's table proposes dies above 50 mm while its text says none are proposed. The cap is a
  parameter (default 50).
- §5.3 (linear law, no match section, best centre), worst η at 8 dB in band, direct / 180° / two supplies direct / two
  supplies 180°: B3 + B1 67 / 76 / 74 / 76 %; three bands 49 / 63 / 63 / 66 %. As the note.
- §9.2 (classic, class C, two sections, B3 + B1 + B7, centre 2.2 GHz): peaks 443 / 582 / 627 / 529 / 333 W; average η
  delivering 100 W 45.2 / 63.5 / 66.1 / 58.0 / 33.4 %; at 8 dB below the actual peak 41.9 / 62.8 / 66.0 / 56.4 / 28.5 %,
  delivering 70 / 92 / 99 / 84 / 53 W. The view switch changes the table and plot; 1805 and 2690 MHz are marked for
  headroom (−1.5 and −2.8 dB). **The note's centre was 2.2 GHz, not the band midpoint** (2247.5 MHz gives 406 / 560 / 631 /
  560 / 406 W); the note now says so.
- Driver budget: 16 / 14 / 12 / 10 dB final gain give 2.8 / 4.5 / 7.1 / 11.2 W average and 22–35 / 35–56 / 56–89 /
  89–141 W peak. As the note.
- Candidates: Keep and Try each added a row, the Compare table showed it with its Pareto mark, a row was removed, and the
  written `.cdoherty` reopened with the same candidates and the same Compare table.
- UiSnapshot: every step panel and every plot tab rendered and looked at.

**Speed.** A full recompute is ~0.36 s (the advisor and node options run their trials in parallel); a drive or f cursor
move is ~7 ms, because the heavy part is cached by every input except the cursors.

**Assumed, shown as "assumed" where used:** Imax is the class-B implied current (§15 q7); 20 % oversize and no split dies
(q9); the 28 V values approximate with Cds 0.35 pF/mm (q10); final gain 14 dB (q11); a line is buildable between 2 and
120 Ω; driver efficiency 18–22 % and headroom 1–3 dB; roll-off 0.5 dB as an estimate; the die-size row off.

**Left for later:** the V/I-vs-drive plot has no switch to output power on its x-axis; §5.3's "set of amplifiers" is not a
candidate kind; the die plan does not answer the reverse question or check heat; Explain is one table tab rather than per
number; the Signal Designer is read as a typed PAPR only (reading an exported I/Q file needs a host call). The band map is
a family of curves, as the plot types have no contour.

**Defect found on the way:** assigning one `JsonNode` to several keys of a `JsonObject` throws ("node already has a
parent"); the first reply was an error and the panel showed nothing. Each key gets its own value.

## For DOH-5

- `ArchitectureSpec` + `ArchitectureContext` are what a segment's devices plug into; `Architecture.Build` returns the
  `TwoWay` problem with ideal devices, and `Evaluate` is the single place the scoreboard, η-vs-f and Compare read.
- The efficiency ledger's rows "peaking off-state loading" (phase 3), "network loss", "harmonics" (phase 4) are drawn as
  "—"; fill them from the device and network models.
- `Heavy` in `Designer.cs` is cached by `Inputs.HeavyKey()` (every param except drive, f, view92, tryRow, loadRow): a new
  param that changes the result must not be added to that exclusion list.
- Steps devices / networks / circuit / linearized are notes "Not yet in this version."; replace them.
- Candidate rows carry name, OBO, α (0 = classic), ν, path, node, slope, sections and on; add columns at the end so older
  documents still read.


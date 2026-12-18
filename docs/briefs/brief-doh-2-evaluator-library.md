# DOH-2 — the evaluator library

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Independent of DOH-1.

Read: `docs/design/doherty-designer.md` §5 (target, the power ledger, the die plan, reference bands), §6.1 to §6.4 and §6.6
(the two-way family, phase branch, unequal supplies, where the bandwidth goes, the combining impedance), §9.2 (two views of
efficiency), §11 (computation), §14 (what was checked and how).

## Why

Phases 2 to 4 all run on one function: device laws, networks and drive laws in; currents, voltages, powers and efficiencies over
a frequency × drive grid out (§11.1). Every plot, ledger and comparison in the tool is drawn from it, so it is built and proved
first, with no UI, against the numbers the note already contains.

## What to build

A C# library, `CircuitRF.Doherty` or similar, referencing no circuitRF project and no UI (§12). It is a candidate to move into
`src/Design` unchanged, so it follows that project's rules.

**R-doh2-1. The problem description.** An architecture is devices, drive laws and an N-port network at each frequency. Nothing in the
evaluator knows "two-way". Two-way, its phase branch and unequal supplies are descriptions built by a family function (§6.1 to §6.3).

**R-doh2-2. Devices at level 0 and the class-C law.** An ideal current generator with a knee and a swing limit, and the conduction-
angle law for the peaking device (§5.1, §6.1). Level 1 is DOH-5's; leave the interface for it.

**R-doh2-3. The solve.** At each frequency and drive: the linear N-port solve, then **the swing limit (D-6)**: where a drain voltage
would pass its limit the current is reduced until it does not, and the power lost is returned with the point.

**R-doh2-4. The combining node is a variable** (D-10, §6.6): its impedance, real or complex, and the families of §6.6 solved exactly.

**R-doh2-5. Results.** Output power, DC power, drain efficiency, gain and phase, load at each generator, swing and current against
their limits. Average efficiency over a signal's power distribution. **Both views of §9.2**: at a fixed output power, with the
headroom beside it, and at back-off from the actual peak, labelled with the power it stands for.

**R-doh2-6. Bandwidth by D-5's rule**: worst value inside the stated bands, or the contiguous band where efficiency at the back-off
and peak power both meet their limits. Always returned with its conditions.

**R-doh2-7. Ledgers.** The power ledger of §5.1 and the efficiency ledger of §3.1, as ordered lists whose rows add up.

**R-doh2-8. Headless.** A CLI and MCP route, `circuitrf plugin run` or a verb of its own if DOH-1 decided "built in", taking a JSON
description and returning the grid.

## Gate

Checked once in a scratch harness, the numbers written into the findings:

| Case | Expected |
|---|---|
| §5.3, quarter-wave inverter and with a 180° peaking path | 67 / 49 / 58 % and 76 / 63 / 72 %, to 1 point |
| D-4, textbook Doherty at 8 dB, 1 dB efficiency bandwidth | 28.5 % at fixed drive, 22.8 % at fixed output power |
| §14, 1 dB back-off efficiency bandwidth against the closed form | 14.4, 18.4, 22.8, 28.0, 33.9 % |
| §6.6, the three tables | Each value to 1 point |
| §9.2, the 3-band table | Each value to 1 point, and the 2690 MHz point flagged for headroom |
| §6.3, unequal supplies | Swings at limit 1.0000, lossless residual below 1e-12 |
| §11.3, evaluator against HB, ideal devices | 55.1 / 54.9 % and 78.5 / 76.8 %, the difference explained by the knee |

The HB comparison runs circuitRF's own HB on a netlist the harness writes.

**Permanent tests, two:** the §5.3 quarter-wave case, and the evaluator against HB at band centre (the series' one cross-check).

**Speed:** measure (scratch harness) one frequency × drive grid of 21 × 50 points for the two-way family. It must allow a slider to
redraw (§11.1); report the time.

## Out of scope

UI, real devices, networks other than ideal elements and lines, the optimizer.

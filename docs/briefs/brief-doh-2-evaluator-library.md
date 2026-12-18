# DOH-2 — the evaluator library

**Status: done 2026-12-17. Every gate value met.** Series overview: `brief-doh-0-overview.md`. Independent of DOH-1.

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

## Findings

Measured 2026-12-17 on one Apple-silicon laptop, Release build, in a scratch harness that is not in the repository. Each
gate row was checked once. The note's own scripts were rerun beside it where a value came from a search, and their
parameters were evaluated here, so a row compares the evaluator with the note and not two searches with each other.

**What was built.**
- `src/Doherty` (`CircuitRF.Doherty`): no reference to any circuitRF project and no UI; gated by `tests/Firewall.Tests`.
  A problem (`DohertyProblem`) is devices (`IDevice`; level 0 is `IdealDevice`), one drive law each (`DriveLaw`: class B,
  linear from turn-on, or class C; phase at the centre, scaling with frequency or not, a slope, θPM) and an `INetwork`.
  `StarNetwork` is N element chains to one node and a load chain to a termination R + j(X + slope·(f/f0 − 1));
  `TabulatedNetwork` takes a matrix per frequency. Nothing in the evaluator knows "two-way": `TwoWay` writes the
  descriptions (`Classic`, `FromNode`), and holds §6.1's closed forms (`Design`), §6.6's exact node solve (`SolveNode`)
  and §6.3's check.
- `Evaluator.Solve` returns a `Grid` (frequency × drive): output and DC power, efficiency, gain against the specified peak,
  transfer phase, each generator's current, voltage and load, swing and current over their limits, and the power the
  swing limit took. `EfficiencyViews` gives §9.2's two views with headroom and the power each point stands for;
  `SignalDistribution` the clipped-Rayleigh signal or any histogram; `Bandwidth` D-5's contiguous band and the worst
  inside stated bands, each with its conditions; `PowerLedger` and `EfficiencyLedger` the two ledgers.
- `src/Doherty.Plugin`: a panel plugin over the library, `circuitrf.doherty-designer`. Its one parameter is a JSON
  description (a family and its values, or devices, drives and a network; `DohertyJson`); it returns three table views,
  the grid, the per-frequency views and the power ledger, and two readouts.

**Headless route: `circuitrf plugin run`.** DOH-1 kept the tool a plugin, and plugins.md §11 already makes `plugin run`
(and the MCP `plugin` tool) the headless form of any plugin, with the same inputs: a verb of its own would have been the
built-in route. `circuitrf plugin run circuitrf.doherty-designer --set description=<file.json> -o <dir>` wrote
`grid.csv` (1,050 rows for 21 × 50), `frequencies.csv`, `powerLedger.csv` and `readouts.json`. Like every plugin, it
runs only once the person has permitted it in the window (§9.4); the run linked the folder through `CRF_PLUGIN_PATH`.

**The gate.**

| Case | Expected | Measured |
|---|---|---|
| §5.3, quarter-wave inverter | 67 / 49 / 58 % | 66.7 / 48.7 / 57.9 % (best centres 1.988, 2.248, 0.845 GHz; peak flat) |
| §5.3, peaking path 180° | 76 / 63 / 72 % | 75.8 / 62.9 / 71.9 % |
| D-4, 8 dB, 1 dB efficiency bandwidth | 28.5 % fixed drive, 22.8 % fixed power | 28.5 %, 22.8 % |
| §14, ξb 0.30 to 0.50 | 14.4, 18.4, 22.8, 28.0, 33.9 % | 14.4, 18.4, 22.8, 28.0, 33.9 % (fixed drive: 20.5, 24.4, 28.5, 33.0, 38.0 %) |
| §6.6 real node, 24 values | each to 1 point | every value equal to the note's script to 0.1 point, and within 0.5 of the table |
| §6.6 node solutions, swing 1.0 / 1.5 / 2.0 / 2.5 | 105, 112, 120, 129° main; 54° peaking; 0.50, 1.10 + j0.18, 1.73 + j0.68, 2.12 + j1.46 | 104.7, 112.4, 120.5, 129.4°; 54.3°; 0.50, 1.10 + j0.18, 1.73 + j0.68, 2.12 + j1.46; residual below 1e-13. The other branch: 75.3° / 125.7°, opposite reactance |
| §6.6 node bandwidths, 18 values | each to 1 point | 67.4 / 51.2 / 59.8; 77.7 / 74.9 / 76.9; 77.7 / 76.6 / 77.7; 56.3 / 47.0 / 48.2; 51.4 / 51.5 (2.65 dB low) / 51.5; 71.0 / 65.8 / 68.7 % |
| §9.2, peak power | 443, 582, 627, 529, 333 W | 443, 582, 627, 529, 333 W |
| §9.2, average efficiency delivering 100 W | 45, 64, 66, 58, 33 % | 45.2, 63.5, 66.0, 58.0, 33.4 % |
| §9.2, at 8 dB below actual peak | 42, 63, 66, 56, 29 %, delivering 70, 92, 99, 84, 53 W | 41.9, 62.7, 66.0, 56.4, 28.5 %, delivering 70, 92, 99, 84, 53 W |
| §9.2, headroom | 2690 MHz flagged | −1.5, −0.4, 0.0, −0.8, −2.8 dB; 2690 MHz and 1805 MHz flagged (below the 1 dB peak tolerance) |
| §6.3, unequal supplies, ν = 1 to 2.51 | swings at limit 1.0000, lossless residual below 1e-12 | 1.000000 at the break point and at peak, both devices; det(Re Z)/Re Z11² at most 2e-16, power balance at most 4e-16 |
| §11.3, evaluator against HB | 55.1 / 54.9 % at 0.8 f₀, 78.5 / 76.8 % at centre | evaluator 55.1 / 78.5 %, HB 55.1 / 76.1 % |

- **§6.6's "equal currents, 0.50 Ropt, constant" row** is the best of four realisations of that node (two phase branches,
  peaking line alone or followed by two quarter-wave lines); the table's 56 / 47 / 48 % are the column maxima. The first
  branch with the line alone gives 56.3 / 40.6 / 47.2 %. The note's text does not say so; the values stand.
- **Peaking laws.** §5.3 and §6.6 used the peaking current linear from turn-on with a DC of 2/π of it; §9.2 and §11.3 the
  conduction-angle law. Each row above uses the law of its note value.
- **The HB difference is the knee.** The HB devices are SDD current sources with a tanh(vd/0.5 V) knee (the netlist is
  written by `tests/Doherty.Tests/DohertyHb.cs`, with drain tanks at the operating frequency and the inverter a
  quarter-wave line at f₀). With a 0.05 V knee HB reads 78.2 % at centre, 0.3 points from the evaluator. At the break
  drive HB delivers 96.7 W against 100 W, and 567 W against 631 W at full drive. The note's HB netlist was not kept, so
  76.1 against its 76.8 % is a different, equally small knee.
- **Also checked, not in the gate:** the §5.1 power ledger gives 63.1, 70.8, 79.4 and 88.4 mm at 10.0, 8.9, 7.9 and
  7.1 W/mm, a class-C step of 0.46 dB, 31.6 + 56.8 mm and a peaking-to-main peak current of 1.80. The efficiency
  ledger's calculable rows for the B3 + B1 two-section design: 66.2 % at centre (§5.1's ideal figure), −4.0 over the
  band, −10.4 for an 8 V knee at 48 V, 51.9 %, and the rows add up.

**Speed.** 21 × 50 grid of §9.2's amplifier (class C, two-section match): the solve takes 0.69 ms (median of 400, p90
0.73 ms); with both §9.2 views and the average efficiency at every frequency, 0.92 ms. The swing limit acts at 532 of the
1,050 points. That is under a tenth of DOH-1's 11 ms round trip, so it does not limit a slider.

**Permanent tests**, `tests/Doherty.Tests` (2 tests, 0.26 s together, Debug): `QuarterWaveInverter_WorstOverB3B1_IsTheNotesValue`
(§5.3, both networks, B3 + B1) and `Evaluator_AgreesWithHarmonicBalance_AtBandCentre` (78.5 % from the evaluator, HB at
most 3.5 points below, over 11 HB solves).

**Left for later briefs.** Level 1 devices (DOH-5) implement `IDevice` and put their linear parts in the network. The
efficiency ledger has the rows this library can calculate (centre, band, knee); DOH-4 and later append the rest in §3.1's
order. The plugin's panel is the description field, two readouts and the three tables (rendered with `tools/UiSnapshot`
and looked at); DOH-3 and DOH-4 give it its document, plots and sliders.

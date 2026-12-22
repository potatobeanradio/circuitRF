# DOH-14 — three-device architectures

**Status: written 2026-12-17; R-doh14-1 in the evaluator and phases 1-2, and R-doh14-3, done 2026-12-18 (gate not met, see
Findings); phases 3 to 5, Place and HB not yet on three devices; R-doh14-2 waits on §15 q4.** Series overview: `brief-doh-0-overview.md`. Needs DOH-12. §15 question 4 decides how far
this goes; until answered, only the three-way tapped line is built.

Read: `docs/design/doherty-designer.md` §6.5 (the architecture catalogue and the study behind it).

## Why

A third device buys about 3 to 6 points of average efficiency at deep back-off, for a quarter more periphery and about 3 dB more AM-AM
(§6.5). The evaluator already takes any N-port (DOH-2), so a new architecture is a description, not a new calculator.

## What to build

**R-doh14-1.** The three-way tapped line as a family: devices, drive laws, network. Every phase 1 to 5 view works on it unchanged.

**R-doh14-2.** The other three-device types of §6.5, one at a time, each only after the previous one passes its gate.

**R-doh14-3.** Compare: a three-way candidate beside the two-way ones on the trade-offs plot.

## Gate

Checked once, numbers in the findings. **No new test**: a family is a description run through the tested evaluator.

- §6.5's three-way results, from the study, in the evaluator and in HB of the placed circuit, to the note's tolerance.

## Findings

**What was built.** `src/Doherty/ThreeWay.cs`: `TappedLineNetwork`, an N-port of devices tapped onto a line (each device's
own path to its tap, trunk chains between taps, the load chain after the last), solved as one linear system as
`StarNetwork` is; and `ThreeWay.TappedLine`, the family: the main through a quarter-wave line to the first tap where the
first peaking device joins, a quarter-wave trunk to the second tap where the second joins, quarter-wave sections to 50 Ω.
Every device reaches its full swing at full drive, so the lines follow from the currents (main Vmax/I1, trunk
Vmax/(I1 + I2), tap Vmax/ΣI); the drive laws are the main's class B and two class-C peaking laws lagging 90° and 180°.
`ArchitectureSpec.Family` picks it, with `Currents` (default the study's 21 + 39 + 54) and the two turn-ons; the
evaluator, the scoreboard, η vs f, band map, the ledger, Candidates (a Family column, added last) and the trade-offs plot
read it unchanged. No test (a family is a description run through the tested evaluator).

**The turn-ons (assumed, shown on screen):** the pair with the best average efficiency for the signal at the centre, scanned
on a 0.025 grid: 0.900 and 0.925 for 21 + 39 + 54 at 8 dB. The main saturates at drive I1·ΣI/(I1 + I2)² = 0.665, so from
there to the turn-ons only the swing limit holds the main: §6.5's "main driven into saturation". **No pair holds the gain
spread to the study's 3 dB** with single conduction laws on quarter-wave lines (scanned: none); the chosen pair gives
8.2 dB at the centre. The study held it through its optimized network.

**Gate (evaluator, ideal devices before the knee, as phase 2 judges; 700 W peak, 8 dB, worst in band): not met except one
value.** Study values from §6.5's table:

| Bands | three-way η@8 / avg, tool | study | two-way, tool | study |
|---|---|---|---|---|
| B3 + B1 | 76.4 / 71.9 % | 72 / 74 % | 69.5 / 62.1 % | 68-69 / 66 % |
| B3 + B1 + B7 | 37.3 / 34.1 % | 68 / 71 % | 36.3 / 39.2 % | 68-69 / 64 % |
| low band (729-960 MHz) | 66.6 / 65.6 % | 70 / 73 % | 58.1 / 54.8 % | 71 / 66 % |

B3 + B1's average is 2.1 points under the study, within the 1 to 3 points the note gives as the search's scatter; its
η@8 dB is 4.4 above, at 8.2 dB gain spread against the study's 3 dB. The three-band and low-band cases are well under, as
the tool's own two-way is: phase 2's network is the textbook one, and the study optimized every network over the band
(the note's point 3). The order of the two holds in all but the three-band average (+9.8 and +10.8 points of average in
B3 + B1 and low band; the study's is about 6 to 8). The complete design's lowest peak in B3 + B1 is 577 W (study 664 W,
circuitRF HB 567 W).

**Not done, and why:**
- **Phases 3 to 5 take two devices**: the level-1 devices, chain, dies and the Doherty-friendly report (`Devices.Compute`:
  main and peaking widths, one off-state device), phase 4 (`Networks`, a two-path output with one Cshunt arrangement and
  one combining node), the input (a two-way splitter) and Place (`PlaceSpec.Dies` and the main/peak tags) all index two
  devices. With the three-way chosen, those steps show its two-way twin, marked attention, with "3-way: steps 3 to 5 show
  its two-way twin." on screen. So **HB of a placed three-way was not run**.
- R-doh14-2 (the other three-device types) waits on §15 q4.
- The phase-2 advisor and node levels are the two-way's and are empty for a three-way; the power ledger and die plan
  stay the two-way's (two devices).
- The efficiency ledger's phase-2 rows are the three-way's (74.3 % ideal at the centre, 71.9 % over the band, 59.9 % with
  the knee) but its phase-3 and phase-4 rows come from the twin, so the off-state row reads −7.7 points: the two
  designs mixed, until phase 3 takes three devices.

UiSnapshot of 2 Architecture with the three-way family and the Trade-offs tab with a three-way candidate beside two
two-way ones, looked at: the Family group, the two-way's own controls disabled, the design table (devices, assumed
turn-ons, lines, gain spread), the warning, and the three crosses with the Pareto front; and Candidates with the
three-way row in the Compare table (gain step "—": the two-way's closed form does not apply).

## For the next agent

- A three-device phase 3 needs `Devices.Compute` per device (widths from `ArchitectureResult.Problem.Devices`), the
  off-state loading of two peaking devices, and the Friendly report's two lead paths extended; phase 4 needs a tapped-line
  output (`TappedLineNetwork` is the evaluator's side of it); Place needs a third die and tag.
- The study held the gain spread to 3 dB; a turn-on search with that constraint finds nothing here, so a three-way that
  meets it needs the network optimized over drive as well (phase 4's optimizer, extended to three paths).

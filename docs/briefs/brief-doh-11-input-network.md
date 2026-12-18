# DOH-11 — phase 4, input network, solved with the output

**Status: done 2026-12-18; every gate met; the output network is not re-searched with real devices (see Findings).** Series overview: `brief-doh-0-overview.md`. Needs DOH-10.

Read: `docs/design/doherty-designer.md` §6.2 (the phase branch, θPM), §8.1, §8.4 (gate harmonics), §8.8, D-12.

## Why

Feedback capacitance moves the gate's match with drive, by more on a Doherty than on a class-AB amplifier, because the load moves (§8.8).
Without redesigning the input for it, adding 0.04 pF/mm cut peak power from 609 to 187 W in the note's HB check; redesigned, it came
back, at the cost of 4 to 9 dB more drive depending on how hard AM-PM is held. So the input and output are solved together (D-12).

## What to build

**R-doh11-1. The theory of §8.1**: drive-times-size product, peaking current capability, input power ratio and the gain given up in
the split, for the current design. Gate bias with its effect on break-point and average efficiency and on AM-AM.

**R-doh11-2. The splitter** (§8.1): uneven split, type (coupler, or Wilkinson with a delay line), phase offset and delay, fitted across the
band with the remaining error shown, with each device's drive-dependent input impedance as its load, and its isolation in the stability
loop.

**R-doh11-3. The joint solve** (§8.8): the input match designed for the whole load trajectory. The input impedance from break point to
peak on a Smith chart, with the gain and the phase it causes; matching at peak, at the break point or between them is the designer's
visible choice. The resulting phase feeds θPM (§6.2).

**R-doh11-4. Two drives as a benchmark** (§8.1): off by default, one curve marked research, never on the scoreboard.

**R-doh11-5. Checks** (§8.8): drain swing reaching the off-state peaking gate through Cgd, with the gate network as built; the closed loops
Cgd adds, passed to the stability checks of DOH-5.

**R-doh11-6. Envelope-tracking gate bias** as a law, and threshold spread as a sensitivity (§8.1).

**R-doh11-7. Gate harmonics** (§8.4).

## Gate

Checked once, numbers in the findings. **No new permanent test** unless the joint solve breaks silently; DOH-5's Cgd test covers the device.

- §8.8's table in HB and in the evaluator: unchanged inputs 187 W / 38 %; redesigned 603 W / 77 % with AM-PM 44°; with AM-PM held to
  10°, 649 W / 76 %. The evaluator within 5 % of HB on power and 2 points on efficiency.
- §8.1's table of split ratios and gain given up, and its two-drive table.
- §8.4's gate-harmonic table.

## Findings

Checked once on one laptop, in scratch harnesses outside the repository; HB through circuitRF's own engine on §8.8's own deck
(the note's generator, 25.1 + 45 mm, 40 V, SDD devices with a tanh(vd/0.5 V) knee, 50 drives).

**What was built.**
- **The break-point collapse (DOH-5's defect) is fixed** (`Level1.cs`): the level-1 knee is the describing function of
  gm·max(0, vg(t) − Vt)·tanh((vd(t) − Knee + κ)/κ), κ = min(Knee, 0.5 V) — HB's knee exactly at 0.5 V, a process's wider knee
  keeping its meaning as the reachable swing — solved by Newton on the gate and drain phasors and continued from the drive below.
  Lowering the generator to hold the swing (the old limit) is the fallback only. One test holds it.
- `src/Doherty/Input.cs`: §8.1's theory (`InputTheory.Split`, the gate-bias sweep, threshold shift, envelope-tracking bias as a
  law: `Level1Device.EnvelopeBias`, the gate bias rising linearly with drive); the joint input design (`InputDesign`: the
  phase-4 output design made level 1 with Cds left in the network, the match at Cgs only / break point / a drive between /
  peak, `InputVars` = each match's reactance, drive, split, phase offset, peaking bias, the search with §8.8's merit and an AM-PM
  hold, the input reflection from break point to peak, θPM from the solve, the lag wanted at each frequency); `InputChecks`
  (drain-to-gate feedthrough through Cgd with the gate network as built, the Cgd loop gain); `TwoDrives`; `GateHarmonics`
  (`Level1Device.GateHarmonic`, quadrature).
- `src/Doherty/Splitter.cs`: uneven Wilkinson (with quarter-wave transformers to 50 Ω) or uneven branch-line coupler, each with a
  delay line in one output; the line fitted to the wanted lag (offset plus whole turns, picked for the slope); ratio error,
  isolation and match over the band; the splitter as each device's frequency-dependent feed (`InputPath.Feed`) in the joint
  solve; the waves the gates reflect, and the loop through the isolation (`Splitter.Loaded`).
- Plugin step **Input** (after 4 Networks): match point, AM-PM hold, extra-drive limit, Design input, splitter type, the info
  (line and its error, gate loading of the splitter, θPM and its branch, the peaking turn-on and feedthrough, Cgd loops, threshold
  spread, envelope bias and its bandwidth, gate impedance at 2f0), input designs table (as matched, designed through the
  splitter, with envelope bias), splitter table, gate-bias table and plot, split theory table, gate-harmonic table; views
  **Input Γ** (Smith chart, both gates, the match drive marked) and **Gate bias**; "Two drives (research)" adds the phase-4
  one-input curve and the two-drive curve to η vs f (never the scoreboard).

**Gate: §8.8** (HB re-run once; evaluator on the same decks):

| Row | Note | HB here | Evaluator |
|---|---|---|---|
| No Cgd | 609 W / 76 % | 609.27 / 76.1 | 609.4 / 76.1 (was 615.3 / 76.6 with the old limit) |
| 0.04 pF/mm unchanged | 187 W / 38 %, 4.1 dB, 22° | 187.34 / 37.9 / 4.13 / 21.72 | 187.2 / 37.9 / 4.13 / 21.66 |
| redesigned for efficiency (note's design) | 603 W / 77 %, 2.0 dB, 44° | 603.67 / 77.0 / 1.98 / 44.34 | 607.5 / 77.0 / 2.00 / 44.28 (+0.6 %) |
| AM-PM held to 10° (note's design) | 649 W / 76 %, 2.0 dB, 10° | 649.36 / 75.9 / 2.00 / 10.04 | 644.1 / 75.9 / 2.02 / 9.96 (−0.8 %) |
| the tool's own search, efficiency | — | 629.5 / 76.8 / 2.36 / 36.3 | 630.7 / 76.9 / 2.37 / 36.3; main +5.7 dB, peaking +3.6 dB drive (note 6 / 4) |
| the tool's own search, AM-PM ≤ 10° | — | 636.9 / 75.8 / 0.98 / 10.0 | 631.3 / 75.8 / 0.97 / 9.9; +7.7 / +6.1 dB (note +9 / +6) |
| input matched at the break point | (DOH-5: 0 W above drive 0.9) | 399.56 / 47.5 / 3.84 / 22.72 | 397.6 / 47.5 / 3.83 / 22.73 |

Met: the evaluator is within 1 % of HB on power and 0.1 point on efficiency on every row. Each search takes 1.7 s at one
frequency; the plugin's Design input (three frequencies, then the wanted lag at seven) about 9 s.

**Gate: §8.1's theory table** (βB = (1 + α)/λ): 6 dB α 1: 1.28 / 8.2 / 8.8; × 1.28: 1.00 used / 7.1 / 7.9; × 2.56: 0.50 / 4.1 / 5.5;
8 dB α 1.51 × 1.80: 1.79 / **6.9** (note 7.0) / 7.7; × 2.98: 0.60 / 4.7 / 6.0; α 1 complex load × 1.13: 1.13 / 3.9 / 5.4 (note 5.3). Met
to rounding. Gate bias at 8 dB (ideal, class C): turn-on 0.9 costs 5.7 points at the break point (note 6) and 0.5 of average
(note 0.5), AM-AM 0.71 → 0.21 dB (note 0.7 → 0.2); 0.8: average −3.2 (note −3). Met.

**Gate: §8.1's two-drive table** (one input / two drives, worst over the band, centre chosen): B3 + B1 9 dB 62.9 / 73.4 and
74.7 / 74.7 (note 63 / 73, 75 / 75); low band 57.9 / 70.5, 71.9 / 73.2 (58 / 70, 72 / 73); three bands 48.7 / 64.3, 62.9 / 68.6
(49 / 64, 63 / 69). Met to half a point.

**Gate: §8.4's gate-harmonic table** (evaluator, gm-only level-1 devices, 0.5 V knee, drains shorted; HB not re-run — compared
with the note's HB values): none 65.2 % (65.2); 10 %: +0.13 / −0.46 dB, 67.2 / 62.4 % (+0.1 / −0.4, 67.2 / 62.3); 20 %: +0.17 /
−0.98 dB, 68.3 / 58.7 % (+0.1 / −1.0, 68.5 / 58.6). Best phase 0°, worst 180°. Met.

**Permanent test** (`EvaluatorTests.InputMatchedAtBreakPoint_KeepsItsPowerAtFullDrive`, under 0.1 s): the §8.8 deck matched at
the break point gives HB's 399.6 W at full drive within 5 %. Doherty.Tests 7/7, Firewall.Tests 83/83.

**UiSnapshot**, looked at: the Input step before and after Design input (info, designs table, splitter table), the Input Γ Smith
chart (main and peaking, match drive marked), the Gate bias plot, η vs f with two drives on (phase-4 one-input and two-drive
curves beside phase 2's), the gate-harmonic table, and envelope bias on. The info text scrolls inside its box at the panel's width.

**Assumed** (on screen where used): extra drive at most 10 dB; ideal lossless 50 Ω splitter lines; threshold σ 0.1 V; envelope
bias 0 (fixed bias) by default.

**Not done, and why.**
- **The output network is not re-searched with real devices.** The joint solve evaluates input and output together on level-1
  devices (D-12), and the input search runs on phase 4's output network as found with ideal devices. Running DOH-10's search
  with level-1 devices costs about 100 × per merit (the knee is a Newton solve); left for a follow-up or phase 5.
- **Level 2 is not used in the Input step** (level 1 only); `Level2Evaluator` takes the same `InputPath` and feed, so it can.
- The loop through the splitter's isolation is reported, not fed to DOH-5's odd-mode check; θPM is reported with the branch it
  helps, not written back into phase 2's drive law (phase 2 runs before it).
- The plugin's gate-harmonic table uses the phase-4 design's ideal devices: a level-1 gate makes no harmonic of its own, so the
  table says what a harmonic would cost, and the gate's impedance at 2f0 is shown beside it.

## For DOH-12

- `InputDesign.FromOutput` + `InputVars` is the input half of the hand-off: each match's reactance, the source resistances and
  EMFs, the split and the line (`SplitterFit.Design`) are what Place draws; the peaking bias is `GateBias × Bias`.
- The Input step keeps its design in the plugin state `p11` (key, vars, wanted lag).
- `Level1Device.GateHarmonic` and `EnvelopeBias` exist only in the evaluator; HB decks for them are the user's in phase 5.

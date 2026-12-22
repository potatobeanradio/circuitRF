# DOH-6 — choosing and scaling a model, and level-2 extraction

**Status: done 2026-12-18 (DOH-6b completes it) — scaling, level-2 extraction from HB at the generator's loads, the evaluator running
level 2 over every drive of the default design, the overlay, a `device` parameter kind (X8), and load-pull files read and shown
against the laws. Not done: laws built from a load-pull file alone, and generator-plane extraction by probing (see Findings).** Series overview: `brief-doh-0-overview.md`. Needs DOH-5. §15 question 2 (a device to
develop against) must have an answer, or the shipped synthetic 48 V GaN model is used and labelled.

Read: `docs/design/doherty-designer.md` §7.2, §7.3 (choosing, scaling and extracting a model), §8.8; `docs/design/model-composer.md`;
the loadpull engine (`src/Engine/Loadpull`) and the `.spl` interchange; `docs/design/harmonicarf.md` (the intrinsic plane).

## Why

Level 1 is drawn from three numbers per mm. A real design runs on a nonlinear model, and the evaluator stays fast only if it runs a
reduced device whose laws were taken from that model (§7.2). Feedback makes those laws depend on the load as well as the drive (§8.8),
so one sweep into Ropt is not enough.

## What to build

**R-doh6-1. X8, a device picker**: models, device cells and kit devices, with their size parameters and the names of their intrinsic
nodes. A plugin parameter kind, if the tool is still a plugin.

**R-doh6-2. Scaling** (§7.3): by fingers at fixed unit gate width, from the process rules; the scaled model is what is placed.

**R-doh6-3. Level-2 extraction** (§7.2, §7.3): HB drive sweeps into **several loads, from Ropt to the back-off load**, for each bias.
From them: current and phase against drive and load, effective Cds and Cgd, input capacitance, off-state admittance. Also from measured
load-pull data (`.spl`) where that is what the designer has.

**R-doh6-4. Overlay**: every plot of phases 2 to 4 can lay level 1 and level 2 over each other (D-1).

## Gate

Checked once, numbers in the findings. **One permanent test**, on a small device: extraction at several loads beats one load at the back-off load.

- §7.3's scaling case: 2 mm to 25 mm in HB, as the note checked it.
- Level 2 extracted from the synthetic model, run in the evaluator, against HB of the same two-way circuit at 3 drive levels and 3
  loads: power within 0.3 dB, phase within 3°. Report where it is worse and why.
- Extraction from one load is shown to miss the phase at the back-off load by more than extraction from several (the reason R-doh6-3
  sweeps the load).

## Findings

Developed on the shipped synthetic 48 V GaN model (`examples/Pulsed Radar/radar-gan/radar_gan_8x250.cmodel`, 8 × 250 µm), labelled
"assumed, §15 q2" on screen. 2 GHz, Vdd 48 V, Ropt 80 Ω·mm at the pins, self-heating off.

**Scaling (§7.3), in HB.** Transducer-gain P3dB with the drain harmonics shorted:

| Case | W/mm | Note |
|---|---|---|
| 8 fingers, 2 mm | 14.35 | 14.1 |
| 100 fingers, 25 mm, leads scaled with fingers | 14.29 | 14.1 |
| 100 fingers, leads fixed | ≥ 17.6 at 0.45 dB below small-signal gain; HB did not converge at 38, 40 and 44–50 dBm in, so P3dB was not reached | 20.5 |

ωLd/Ropt for the 52 pH drain lead: 1.6 % at 40 Ω, 20.4 % at 3.2 Ω (note 2 %, 20 %). Scaled leads give the same W/mm; fixed leads
make the device look better, as the note says, but the note's 20.5 W/mm is not reproduced — HB stops converging first. **Not met as
a number; consistent in direction.** Nothing in the note was moved.

**Level 2 against HB of the same two-way circuit** (main 8 fingers at −2.6 V, peaking 12 fingers at −7 V, λ/4 40 Ω, gate and drain
harmonics shorted, extraction 4 loads 0.7·Ropt to 2.5·Ropt × 10 drives plus a drain-driven off-state sweep, 80 s in-process):

| RL, drive | HB W | Level 2 ΔP | Δphase | One load ΔP | Δphase |
|---|---|---|---|---|---|
| 20 Ω × 0.5 | 9.03 | +0.13 dB | 0.5° | +0.30 | 0.6° |
| 20 Ω × 0.7 | 31.6 | −0.11 | 0.0 | −0.13 | 0.0 |
| 20 Ω × 0.9 | 50.0 | +0.21 | 1.6 | −0.27 | 5.4 |
| 16 Ω × 0.5 | 10.6 | +0.11 | 0.4 | +0.29 | 0.5 |
| 16 Ω × 0.7 | 33.3 | −0.03 | 1.5 | +0.20 | −0.6 |
| 16 Ω × 0.9 | 53.1 | +0.12 | **3.2** | +0.38 | 1.4 |
| 25 Ω × 0.5 | 7.7 | +0.17 | 0.6 | +0.26 | 0.7 |
| 25 Ω × 0.7 | 27.8 | −0.13 | 0.2 | −0.19 | 0.1 |
| 25 Ω × 0.9 | 43.2 | +0.21 | 2.0 | −0.52 | 7.3 |

Power within 0.3 dB at all 9; phase within 3° at 8 of 9 — **16 Ω × 0.9 misses by 0.2°**. Where it is worse is always full drive: the
main gate is at ~4.9 V swing, where the gate conducts and the main's drain swing (|vd| 43 V) is at the top of what the sweeps
showed; the laws are read there at the edge of their table. With the extraction loads starting at Ropt (3 loads) instead, the same
rows were 3.5° and 5.5° — starting below Ropt is what the main needs once the peaking device pulls its load down, and the plugin
now does that.

**One load against several, at the back-off load (2·Ropt, not extracted at)**, worst over the drive sweep: N = 8 — several loads
1.05°, 0.15 dB; one load 15.9°, 3.5 dB. N = 12 — 0.46°, 0.03 dB against 16.3°, 3.5 dB. The permanent test
(`Level2ExtractionTests`, 2 fingers, ~9 s, so tagged Benchmark) holds the same claim.

What it took to get there, in `src/Doherty/RESOLVED.md`: laws as tables against gate swing per load column read by drain swing (a
Y-matrix linear in vd did worse with more loads); the off-state admittance from a drain-driven bench; harmonic terminations matching
the benches; bisection for the drain swing in the knee.

**In the plugin.** "Model and level 2" step: the model (`file` parameter, `.cmodel`), leads and pads (scale with fingers / fixed / leave
out), the finger step, the scaling table (N per die, rounding, Ropt per die, ωLd/Ropt), the extraction biases and swings, and an
**Extract** button that writes a model copy and the benches to the plugin's staging folder and runs them through the `simulate` host
call (~60 s for both devices). The laws are kept in the document's state with the model's hash, and say so when the model changes. A
Level 2 tab plots |I1| and its phase against gate swing per extraction load, level 1 beside it. "Levels" overlays level 1 and level 2
on η vs Pout and AM-AM/AM-PM; the phase-3 table gains a Level 2 column. `circuitrf plugin run … --action extract` (new, and on MCP as
`action`) presses the button headless; UiSnapshot's `--plugin-action` now waits long enough for it and keeps the state it returns.

**Not done.** X8 as its own parameter kind (device cells, kit devices, FET models, Verilog-A, intrinsic node names) — the picker is the
existing `file` kind on `.cmodel`. `.spl` extraction. Generator-plane extraction: the laws are at the pins and say so. The fixed-lead
P3dB above. In the plugin, the level-1 design converted to level 2 (input matched at full drive into Ropt, swing set to level 1's peak
current) runs past the extracted drain swing before full drive on the default design; those drives are not drawn and the note says
where it stops.

### DOH-6b

**Why level 2 stopped early on the default design** (drawn to drive 0.30, 41 W). Two causes, neither the drive range:
- **The damped fixed point had not settled.** With its step only ever shortened, it stalled at the knee, at 21 of 41
  frequencies. The evaluator now runs Newton on each device's gate and drain swing (finite-difference Jacobian, halving line search),
  with the damped iteration behind it.
- **An extraction load at the pins is not the load the generator sees.** The design absorbs the drain capacitance in its first
  shunt inductance; a bench with 2.5·Ropt at the pins showed the generator 0.8 of that at −38°. So the main asked for drain swings
  past every sweep (55-58 V against 50.7 V) at the low band edge. Each load bench now resonates the capacitance the drain-driven
  bench measures first (0.735 pF at 8 fingers), so the extraction loads are the design's own; one load at twice the back-off load is
  added (5 loads), where the drain sits at the knee from small drive. Extending the sweeps alone did not help (a 5·Ropt load at the
  pins: still drawn to 0.30).

**The swing limit is off for level 2**: the laws carry the knee; on top of them it found the wrong branch above drive 0.9.

**Default design, plugin extraction** (5 loads × 14 drives + the drain-driven bench, 133 s, 0.1 GB): every drive drawn at every
frequency, 1805-2170 MHz; peak 635-693 W, η at full drive 66-75 %. Gate swing at peak 4.7 / 10.1 V.

**Gate, re-checked once** (same two-way circuit, 5 loads × 14 drives at the generator):

| RL, drive | HB W | ΔP | Δphase | One load ΔP | Δphase |
|---|---|---|---|---|---|
| 20 Ω × 0.5 | 8.84 | −0.01 dB | −0.1° | +0.24 | 0.4° |
| 20 Ω × 0.7 | 31.1 | −0.01 | −0.2 | +0.02 | −0.2 |
| 20 Ω × 0.9 | 50.0 | −0.08 | 1.2 | −0.35 | 4.0 |
| 16 Ω × 0.5 | 10.2 | −0.11 | 0.2 | +0.22 | 0.4 |
| 16 Ω × 0.7 | 32.9 | −0.24 | 0.9 | +0.21 | −0.6 |
| 16 Ω × 0.9 | 53.1 | −0.03 | **0.7** | +0.30 | −0.2 |
| 25 Ω × 0.5 | 7.6 | −0.01 | −0.1 | +0.20 | 0.5 |
| 25 Ω × 0.7 | 27.7 | −0.10 | 0.0 | −0.10 | 0.1 |
| 25 Ω × 0.9 | 43.1 | +0.07 | 0.1 | −0.58 | 5.9 |

**Met: power within 0.3 dB and phase within 3° at all 9** (16 Ω × 0.9 was 3.2°, now 0.7°). At 10 drives two back-off points were
−0.35 and −0.30 dB: the knee fell between two rows of the gate-swing table. The plugin's default is now 14 drives.
**Held out at 2·Ropt**: N = 8 — several loads 0.32°, 0.48 dB; one load 4.0°, 5.3 dB. N = 12 — 0.33°, 0.10 dB against 4.8°, 5.4 dB.
One load still misses by far more; with the capacitance absorbed its phase error is smaller than before (it was 16°).

**Not met — left as found:** placing Ropt at the generator in the level-1 → level-2 conversion (the peak-swing target and the input
match) is the truer reading, but it moved the input match so the joint solve found the peaking device on at back-off at the low band
edge. That step keeps Ropt at the pins, as DOH-6 gated it.

**X8, the `device` parameter kind** (`apiVersion` 2, `docs/design/plugins.md` §3.1): one list of the workspace's `.cmodel` files,
device cells (a cell whose schematic places a composed FET with a model file) and the devices of the process kits the workspace
references, as `name : kit`; "…" picks any `.cmodel`. It resolves to the model file, the instance token, terminals, the intrinsic
node names, the size parameters with their limits and the base fingers and unit width. The Doherty plugin's Device uses it; above a
kit device's largest finger count the scaling says so (and does not refuse). Checked on the shipped example kit and a scratch
workspace with a model and a device cell; UiSnapshot shows the list and the readout.

**`.spl` (R-doh6-3).** A load-pull file holds, per load and drive, powers, gains, efficiency, DC bias currents, the load, often the
input impedance and the AM-PM against the first drive. From it level 2 can take |I1| against gate swing and load (from Pout, the load,
Gp and Zin), the DC current, Cin under drive and the AM-PM. It cannot give the phase of I1 to the gate voltage, Cgd, Cds, or the
device with the drain driven and the gate at bias. A new host call `read` stages any load-pull file as `.npy` through the reader the
Data Display uses; the step's Load-pull group reads one and lists what it holds and what it lacks, and the Level 2 tab draws its
|I1| and AM-PM against the main's laws at the same loads. Laws are not yet built from a file alone (the missing phase and off-state
would have to come from the model anyway). The file is named as text: a `file` parameter cannot be left empty, and one in
error stops every update of the panel, so an optional file cannot be one today. Checked on a 7-load `.spl` of the shipped model
from `circuitrf lp`, in process and in UiSnapshot.

**Generator-plane extraction by probing the intrinsic nodes: not done.** The loads are at the generator (above); the measured
currents are still at the pins.

## For DOH-7/next

- Level 2 covers every drive of the default design; the extraction is 133 s on the button (5 loads × 14 drives).
- The level-1 → level-2 conversion keeps Ropt at the pins (see DOH-6b); moving it to the generator needs the joint solve's
  branch choice understood first.
- `Level2Laws.AtPins` turns a generator load into the pin load the laws take; any new caller of `CurrentInto` with a design load
  needs it.
- Laws from a load-pull file alone, and probing the intrinsic nodes, are still owed.
- A plugin using `device` or `table`/`document` needs `apiVersion` 2.

# DOH-6 — choosing and scaling a model, and level-2 extraction

**Status: done 2026-12-18, in part — scaling, level-2 extraction from HB, the evaluator running level 2 and the overlay are
built and gated; X8 is a `file` parameter (no new kind) and `.spl` extraction is not started (see Findings).** Series overview: `brief-doh-0-overview.md`. Needs DOH-5. §15 question 2 (a device to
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

## For DOH-7/next

- Level 2 in the plugin stops early on the default design: its drain swing leaves the extracted table (the main at 8 dB back-off is
  asked for more swing than any sweep reached). Either extend the drain-driven and high-load sweeps to the swings the design asks
  for, or set the extraction loads from the design's own load modulation. The evaluator now leaves such points out (NaN) and warm
  starts each drive from the one below.
- The level-1 λ swing limit still applies to level 2, although the laws already carry the knee; on the default design it settled on
  a wrong branch above drive 0.9 (peaking |vd| 1.6 V). Those points fall outside the extracted swing and are dropped, but the limit
  should probably be off for level 2. Above the extracted swing G21 is now held as 1/|vd|.
- Extraction is ~60 s per run on the shipped model at 50/76 fingers per die; it runs only on the button.
- `.spl` and the X8 kind are still owed.

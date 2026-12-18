# DOH-6 — choosing and scaling a model, and level-2 extraction

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Needs DOH-5. §15 question 2 (a device to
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

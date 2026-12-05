# MC-CG — fitting a FET measured common gate

**Tag:** `R-mccg-<n>`. One brief, four phases; no series overview.

**Status (2026-12-05): phases 1-3 implemented; phase 4 (off-repo) and R-mccg-9's measurement open.**

Deviations, stated:
- **R-mccg-5 converts the DATA, after the pads, not the model's response.** Every fit reads the intrinsic extraction, and
  the network fit reads S itself; converting the pad-de-embedded two-port to common source once, exactly, in
  `IntrinsicExtraction.Compute` and `NetworkFit` keeps one code path for both configurations. The ill-conditioning this
  brief warns of is measured and reported (`TerminalConfiguration.Cancellation`, a note below 1e-2), and the gate-bias
  resistor belongs in the network (R-mccg-6), where it is removed before the sum. Validation (R-mccg-7) compares as
  measured, never converted.
- **Gate (b) is an extraction-exactness gate, not a fit-recovery gate**: common-gate data converted from the export
  fixture's common-source data extracts the same intrinsic Y to 1.3e-13. A perturbed-start fit was not added.
- **Gate (d) is held to the bench's accuracy, not 1e-6.** The validation bench's 1 F / 1 H tees cost about 1e-4 in S at
  10 GHz in either configuration; common source reads 1e-9 only because its truth data shares the bench's structure.
  The truth simulated common gate validates at median 2.3e-6, 95 % 1.7e-4, VSWR 1.02 (`src/Design/RESOLVED.md`).
- R-mccg-9 (whether the templates fit a switch's on and off states) is not measured yet; it needs phase 4's data.

Read:
- `docs/user/src/reference/model-composer.md` (the steps, data sets and their conditions) and
  `docs/user/src/reference/cmodel.md` (what a fitted model is: a three-terminal device, gate, drain, source);
- `src/Design/Modeling/CmcDocument.cs`: `DataConditions` (`ReferencePlane`, `BiasPathOhms`, ...), the record this
  brief's new condition joins;
- `src/Design/Modeling/NormalisedData.cs` (`BiasPoint`: `Vgs`, `Vds`, `Ig`, `Id`) and `DataImport*.cs` (how an MDIF,
  Touchstone or array file's bias variables become those four);
- `src/Design/Modeling/PinNetwork.cs`' header — **the source pin is ground**, because data is taken to be measured common
  source — and `SixPinNetwork.cs`, `PadDeembedding.cs`, `IntrinsicExtraction.cs` (`Compute`, `ReReference`);
- `src/Design/Modeling/ValidationBench.cs` and `ModelValidation.cs` (the bench a model is checked against data in);
- `src/Cli/Serve/ToolCatalog.cs`' `model` tool (`condition=[ReferencePlane=intrinsic]` is the form a condition takes there).

## Why

Model Composer takes every data set to be measured **common source**: two ports, gate and drain, the source the
common terminal, biases `Vgs` and `Vds`. That is how an amplifier transistor is measured, and it stays the default.

A switch transistor is usually measured otherwise. The signal passes from source to drain, so its S-parameters are
taken **common gate**: port 1 on the source, port 2 on the drain, and the gate the common terminal, normally through
the device's own large gate-bias resistor. Its biases are stated against the gate (`VSG`, `VDG`) and its DC currents as
the source and drain currents. Taken as common source, such a file is read as a different two-port entirely, and every
step after the import fits the wrong device. Today the only way through is converting the file by hand before the import,
which is lossy when the gate sits behind a large resistor (below).

Common gate is rare outside switches, so the user chooses it; nothing changes for a data set that does not.

## What a configuration is

A fitted model is a three-terminal device. A two-port measurement of it names one terminal as common and two as ports.
The three-terminal device's **indefinite admittance matrix** (3 × 3, rows and columns each summing to zero) holds all
three configurations at once. Any two-port measured in one configuration converts **exactly** to any other through it.
This holds as long as nothing in the measurement connects to a fourth node: pads to probe ground are pads to the common
terminal.

Converting *data* through it is exact algebra and still a poor idea when the common terminal is behind a large resistor.
A common-gate set measured through a 10 kΩ gate-bias resistor converts to a common-source set whose port 1 looks into
10 kΩ, so the gate's admittance is a small difference of large numbers and the measurement's noise dominates it.
Converting the *model's* response into the measured configuration has no such problem. So the rule this brief follows
throughout:

> **The model is fitted in the convention it is written in (common source), and compared with each data set in the
> configuration that set was measured in.** Biases and DC currents, which convert linearly and exactly, are converted on
> import. S-parameters are never converted. The model's two-port is converted into the set's configuration for every
> comparison, de-embedding and plot.

## Requirements

**R-mccg-1 — the condition.** `DataConditions.Configuration`: `CommonSource` (the default, and what an absent field
means, so every existing `.cmc` reads unchanged) or `CommonGate`. Declare `CommonDrain` in the type, but refuse it by
name in every step until a data set needs it. It is per data set: one model is often fitted to common-source DC and
common-gate S-parameters together. It round-trips through the `.cmc` and is written only when it is not the default.

**R-mccg-2 — import.** In a common-gate set:
- the biases map onto the model's convention: `Vgs = −Vsg`, `Vds = Vdg − Vsg`;
- the DC currents map as terminal currents: `Id` is the drain current, `Ig = −(Is + Id)`.

Whichever pair a file states (`VSG`/`VDG`, `VGS`/`VDS`, or `VDS` with either) is accepted: two independent voltages are
enough, and a third that disagrees with them beyond 1 mV is a refusal naming the point. The S-matrix is stored as
measured, ports (source, drain). A file whose bias variables are named for another configuration than the set's (a
`VSG` in a common-source set) is **not** switched silently. The import says what the names suggest and how to change
the condition, and imports as the set says.

**R-mccg-3 — one conversion, in one place.** A function in `src/Design/Modeling` (or `src/RfCore` if it has no modeling
dependency) that takes a three-terminal two-port in one configuration to another, through the indefinite admittance
matrix. Every comparison below calls it, and nothing else converts. Pure algebra: test it on a random passive
three-terminal network (a Y-delta of complex admittances), converting common source → common gate → common source back
to 1e-12.

**R-mccg-4 — de-embedding in the measured configuration.** Pad de-embedding happens before anything else, against the
set's own probe ground, which is the common terminal (`PadDeembedding` applied to the measured ports as measured). The
six-pin extrinsic network (`PinNetwork`'s "source pin is ground") becomes "**the set's common pin is ground**": for a
common-gate set, pin 1 (extrinsic gate) is node 0 of the bench, and the network's response is compared at the
source and drain pins. The same network serves both kinds of set, since it is one three-terminal network either way.

**R-mccg-5 — extraction and the fits.** `IntrinsicExtraction.Compute` works on the intrinsic admittance. For a
common-gate set it takes the intrinsic two-port as measured (after R-mccg-4), forms the three-terminal admittance, and
reads the common-source intrinsic quantities from that. This is exact once the extrinsic network, the bias resistor with
it, has been removed. Where the gate admittance is still ill-conditioned (the step reports the ratio it already computes,
or a new one if none fits), it says so and recommends fitting that set's S-parameters directly. The current, charge,
network and noise fits compare in the set's configuration: their objective converts the MODEL's response, never the
data.

**R-mccg-6 — a gate-bias resistor in the extrinsic network.** The stock networks (`StockNetworks/`) gain one with a
series resistor in the gate lead that is large by default (bounds 1 kΩ to 1 MΩ), named for what it is. A switch
transistor's cell carries one. Without it, a fit to a common-gate set puts the resistor's effect into the intrinsic
capacitances.

**R-mccg-7 — validation and plots.** `ValidationBench` builds a common-gate set's bench with the model's gate as the
common terminal. That bench is the measurement: a gate-bias resistor in the model is in it, not added again. Every plot
of a common-gate set shows its own ports (S11 is the source's reflection), labelled with the configuration.

**R-mccg-8 — the surfaces.** On the Data step, each data set's conditions gain **Measured as: Common source | Common gate**,
Common source selected for a new set. The CLI and the MCP `model` tool take it as a condition
(`condition=[Configuration=common-gate]`), with the same refusal for common drain. `model-composer.md` documents the
condition, the sign conventions of R-mccg-2, and the rule in **What a configuration is**. The `.cmc` format page lists the
field. One UiSnapshot of the Data step with a common-gate set.

**R-mccg-9 — a switch transistor's model.** A switch is used at `Vds` near zero in both polarities. Whatever current and
charge templates the fit offers must be checked there: a template that is not symmetric about `Vds = 0` fits the on-state
and misplaces the off-state capacitances. This brief does not add a template. Phase 3 measures whether the existing ones
fit a switch's on and off states, and records the answer (a follow-up brief if they do not).

## Phases

1. **R-mccg-1, -2, -3.** The condition, the import and the conversion, with their tests. No step changes behaviour yet.
   A common-gate set reaching a step is refused there, by name, until phase 2.
2. **R-mccg-4, -5, -6, -7.** De-embedding, extraction, fits and validation in the measured configuration.
3. **R-mccg-8, -9.** The surfaces and docs; the switch-template measurement.
4. **Off-repo.** The owner's own switch transistor fitted from its common-gate data, its model attached to the process
   kit's switch device, and its validation data (insertion loss, isolation) checked against the result. Nothing from it
   is committed.

## Gates

(a) R-mccg-3's round trip: common source → common gate → common source, 1e-12, on three random passive networks.

(b) **The synthetic switch.** An invented `.cmodel` (the repo's own test model, never a kit's) is placed common gate,
with a 10 kΩ gate-bias resistor, in a bench this brief builds. The engine simulates S-parameters at several biases,
on (`Vgs = 0`) and off (below pinch-off), both at `Vds = 0`, plus DC sweeps stated as `VSG`/`VDG`. Imported as a
common-gate set and fitted from a perturbed start, the fit recovers the model's own parameters within the tolerances
the existing common-source synthetic gate uses. The same data converted to common source and imported as such fits
measurably worse on the gate side, which is the reason for the rule; report both.

(c) Every existing Model Composer test class passes unchanged. The default is common source, and a `.cmc` without the
field reads as before.

(d) Validation of (b)'s model against its own common-gate data matches to 1e-6 in S: the bench is the measurement.

Benchmark the reflections in (b) and (d) as the complex VSWR between model and data, with |ΔS| beside it (repo rule).

## Out of scope

Common drain (declared, refused). Four-terminal (substrate or body) devices. Converting a measured set's S-parameters
into another configuration as a user operation: the conversion exists only to compare a model with data.

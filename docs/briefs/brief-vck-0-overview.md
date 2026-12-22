# Brief series VCK and S2L — VACASK as a circuit solver, and the snp2le plugin

**Goal.** A schematic drawn in circuitRF runs on the user's VACASK as well as on circuitRF's own engines, chosen on the
analysis cards circuitRF already has — including shooting-based periodic steady state, its small-signal and noise
companions, and transient noise — and exports as a VACASK deck that runs on its own. An S-parameter block converts to a
lumped-element cell that drops into its place, through the snp2le plugin, and is converted automatically when a VACASK
run needs it.

**Design note:** [`docs/design/vacask-and-snp2le.md`](../design/vacask-and-snp2le.md). Read it first; its section
numbers are cited below as "note §n". Its §10 records the owner's decisions.

## Why a series

1. **There is one external circuit solver, and it covers transient only.** A bench cannot be cross-checked on a second
   engine in DC, S-parameters or harmonic balance, and nothing in circuitRF runs a periodic steady state by shooting,
   which hard-switching circuits and oscillators need.
2. **A bench cannot be handed to VACASK.** It would have to be drawn again in another tool.
3. **The analysis cards cannot grow a solver choice without clutter.** The transient card shows a greyed ngspice choice
   even on a machine that has none.
4. **An S-parameter block cannot become lumped elements.** A file can be fitted for ngspice inside a run, but not turned
   into a cell a designer can read, keep and simulate anywhere.
5. **A plugin cannot be reached from a schematic instance** and cannot replace one.

## What already exists and is reused

| Need | Existing piece |
|---|---|
| Solver discovery, recipes, Settings row, install consent, uninstall | `SolverDiscovery`, `SolverInstaller`, `src/Design/Em3d/Install/recipes/`, the Circuit group of Settings ▸ Solvers |
| Bench → external deck, exact or refused, with names mapped | `SpiceDeckWriter`, `SpiceElementTable`, `SpiceDeviceTable`, `SpiceNames` (`src/Core/Netlist/Spice`) |
| Running a solver process and reading its rawfile | `NgspiceRunner` (`src/Engine/Transient`), `RawFileReader` (`src/RfCore`) |
| The solver choice on a card, live with discovery | `TranBodyViewModel`, `NgspiceAvailability` |
| HB small-signal and noise keys | `SSStart`/`SSStop`, `Noise=yes`, `NoiseIn`/`NoiseOut`/`NoiseSideband` |
| Plugins: Python, shared environment, panel, views, placement, headless form | `plugins.md`, `src/Design/Plugins`, `src/Cli/Plugin*.cs` |
| Drawing a netlist as a schematic | `NetlistSchematic.Build` |
| An S-parameter file's activity and noise | `SnpModel.ActivityFor`, `sparameter-noise.md` |
| Remote circuit runs | `host=<host>`, `remote action=check` |

## The briefs

### VCK — the solver (circuitRF repository)

| Brief | Builds | Gate |
|---|---|---|
| **VCK-1** Discovery and install | `SolverTool.Vacask`; recipes for Linux x64, Windows x64, Windows arm64 (emulated); the macOS source-build recipe, both architectures, VACASK and its compiler from pinned sources (note §2.1.1); `ByHand` for Linux arm64; the Settings row with Install, Uninstall, path; the C-library floor check; `solver install vacask` | Install, discover, uninstall on Linux x64, Windows and macOS arm64 (a real build on the development Mac); a cancelled build leaves nothing behind |
| **VCK-2** The VACASK deck | The dialect-neutral element table with ngspice and VACASK writers (note §2.5); `load` of VACASK's models and of circuitRF's `.va` sources; `Noise=off` → `noisy=0`; `netlist -o x.sim`, `--dialect`, `--analysis`; Generate Netlist writes the VACASK and ngspice decks beside the `.cnl` (note §2.8) | Golden decks, one per table row; every refused row refused by name; the ngspice decks byte-identical to today's |
| **VCK-3** The Solver row and the runner | `Solver=vacask` on DC, S-parameters and transient; the row's visibility rule (note V-4); `VacaskRunner`; rawfiles into the native cubes (V-7); provenance | The three against VACASK on Linux x64 (note §8), VSWR and |ΔS| for S; a card on a machine with no external solver shows no row |
| **VCK-4** Native AC analysis | `type=ac`, `AcMag`/`AcPhase` on sources, the card, `circuitrf ac`, the preset plot; the ngspice and VACASK routes (note §3) | An RLC network's AC against its closed form, and against both external solvers |
| **VCK-5** Harmonic balance and shooting | `Method=hb|shooting` on HB under VACASK, shooting on Oscillator (VACASK's only free-running method); FFT of the shooting period onto the HB spectra; `TStab`; refusals (note §2.7) | Diode multiplier, native against `hb` and `pss`, ±0.01 dB; a switched mixer at high harmonic count against shooting |
| **VCK-6** Periodic small-signal and noise | `SSStart`/`SSStop` → `hbac`/`pac`; `Noise=yes` → `hbnoise`/`pnoise`; S-parameter noise; oscillator phase noise from `pnoise` far from the carrier, completed close in by circuitRF (note §2.7); transient noise — all v1 | Mixer conversion gain and NF, native HB against VACASK `hbac`/`hbnoise`; a passive two-port's noise parameters against `noise`; an oscillator's phase noise against `pnoise` |
| **VCK-7** Auto Convert Touchstone | `SnpAs=snp2le|fit|refuse` on the analysis, which is what a run reads; the Settings checkbox chooses only what a new card writes; the cached headless conversion; notes on the result (note V-6, §5) | A bench with an SnP runs on VACASK with the plugin, refuses without it, converts once |
| **VCK-8** Docs | User docs only: Settings ▸ Solvers (install, the macOS build, Auto Convert Touchstone), the Solver and Method rows on each card, the VACASK export, the remote-host route (note §2.9). No example workspace | Docs regenerated |

### S2L — the snp2le plugin

| Brief | Where | Builds | Gate |
|---|---|---|---|
| **S2L-1** Instance context and the command | circuitRF | `contexts` with `instance`; `hello.context` carrying the instance; Convert to Lumped Element… on SnP instances, disabled with the install tooltip while no plugin provides it (note §4.4, S-3) | The item's three states (no plugin, plugin, refused instance) in a UiSnapshot |
| **S2L-2** Replace-in-place placement | circuitRF | `placed.replaces`; the symbol derived from the replaced instance; pins re-bound by order; provenance in the `.ccell`; `check`'s stale warning; Convert Again; Revert to S-Parameters (note §4.4, §4.7) | Same nets on every pin before and after; one undo restores the schematic byte for byte |
| **S2L-3** Components the cell needs | circuitRF | `CCCS` and `CCVS`; `Noise=off` on `R` in every engine and both deck writers (note §4.5) | Golden references for the two sources; a `Noise=off` resistor contributes nothing to native noise |
| **S2L-4** The plugin | its own repository, `circuitrf-snp2le`, no snp2le code in it | Manifest, `requirements.txt` pinning snp2le; panel, views, progress, Stop; snp2le's result → `.cnl`; Place Result as Cell; Check for Updates through the new `requirements` host call (circuitRF side in this brief); the headless convert for VCK-7 | A universal and a structure model placed and simulated natively within snp2le's reported error; noise of the generator against kT(I − S·Sᴴ) |
| **S2L-5** Structure templates | `templates/` in the plugin's repository | One drawing per structure exists, with every optional element (VAR rows named after snp2le's element names, extracted back to the same circuit). This brief: choosing it, wiring across or deleting what a fit lacks, the Pin numbering (`inductor-ct`'s tap), filling the VARs, falling back to the drawn netlist past a template's segments or stages; the hand-redrawn sheets replace the first drawings as they arrive (note §4.6) | Each template placed, its values filled, its S against the plugin's drawn netlist to 1e-9 |
| **S2L-6** Upstream | snp2le | The requests in note §6 (snp2le issue #56), as a fork and pull request where the author agrees | The plugin reads `--format json` in place of the core's internals |

**The briefs' files:** `brief-vck-1-discovery-and-install.md`, `brief-vck-2-vacask-deck.md`,
`brief-vck-3-solver-row-and-runner.md`, `brief-vck-4-native-ac.md`, `brief-vck-5-hb-and-shooting.md`,
`brief-vck-6-periodic-small-signal-and-noise.md`, `brief-vck-7-auto-convert-touchstone.md`, `brief-vck-8-docs.md`,
`brief-s2l-1-instance-context.md`, `brief-s2l-2-replace-in-place.md`, `brief-s2l-3-cccs-and-noiseless-r.md`,
`brief-s2l-4-plugin.md`, `brief-s2l-5-templates.md`, `brief-s2l-6-upstream.md`.

**Order.** VCK-1 → VCK-2 → VCK-3 first: a solver with DC, S-parameters and transient is usable on its own. S2L-3 and
S2L-1/2 can run beside them. S2L-4 needs S2L-1…3. VCK-7 needs VCK-3 and S2L-4. VCK-4, -5, -6 follow in that order;
VCK-8 closes the series.

## Guardrails for every brief

- No VACASK or snp2le code in circuitRF, and nothing in circuitRF imports snp2le. VACASK is a process; snp2le is the
  plugin's.
- A refusal names the element or option and says what would make the run possible. Nothing falls back silently: not to
  the native solver, not from `snp2le` to `fit`.
- Every existing bench, deck and result is unchanged unless it names the new solver or key.
- Tests that need VACASK are skipped with a reason where it is not installed; none is tagged as a benchmark unless it
  measures over ~5 s.

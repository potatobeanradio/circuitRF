---
title: VACASK
slug: reference/vacask.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > VACASK
lede: A second circuit solver for DC, AC, S-parameters, transient, harmonic balance and oscillators - installing it, choosing it on an analysis, S-parameter blocks on it, exporting its deck, and running it on another computer.
keywords: VACASK, solver, second solver, shooting, periodic steady state, pss, transient noise, ngspice, SPICE, deck, export netlist, sim, SnpAs, snp2le, AC analysis, TStab, OpenVAF
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#install">Installing it</a></li>
<li><a href="#choose">Choosing it on an analysis</a></li>
<li><a href="#analyses">What each solver runs</a></li>
<li><a href="#touchstone">S-parameter blocks</a></li>
<li><a href="#results">What a result says</a></li>
<li><a href="#refused">What is refused</a></li>
<li><a href="#export">Exporting the deck</a></li>
<li><a href="#remote">On another computer</a></li>
</ol>
</nav>

[VACASK](https://codeberg.org/arpadbuermen/VACASK) is an open-source analog circuit simulator, a separate program. Use it to check a
circuitRF result with independent mathematics, for a **shooting** solution of a sharply switching circuit, or for device **noise in a
transient**. circuitRF writes the bench as a VACASK netlist, runs it, and reads the answer into the same cubes, plots and measurements
as its own engine's.

## Installing it {#install}

**Settings ▸ Solvers ▸ Circuit ▸ Install VACASK…**, or `circuitrf solver install vacask --yes`.

| Computer | What happens |
|---|---|
| Windows x64 | VACASK's own package. Nothing else is needed. |
| Windows arm64 | The same x64 package, which Windows runs under emulation. |
| Linux x64 | VACASK's own package. Needs glibc 2.39 or newer and the KLU, OpenBLAS and OpenMP libraries; a missing one is named with the command that installs it. |
| macOS | Built from source on your computer: about 2 minutes on an Apple M4, 1.2 GB while it builds, 0.04 GB after. |
| Linux arm64 | No package. Build VACASK yourself and name it in **Path**. |

**On macOS** the build needs Apple's command-line tools, Homebrew and a few of its packages, and Rust. The row lists each one missing, with
its command and a **Copy** button: paste it into a terminal, then press **Install VACASK…** again. circuitRF never runs Homebrew.

**Uninstall VACASK…** removes the copy circuitRF installed. Homebrew's packages stay; remove them with `brew uninstall` if nothing else uses them.

**A copy of your own:** name the `vacask` program in **Path**. Left blank, circuitRF looks at `CIRCUITRF_VACASK`, the copy it installed, `PATH`,
then the usual folders. Verilog-A models also need VACASK's compiler, `openvaf-r`, beside it; the row says whether it was found.

## Choosing it on an analysis {#choose}

{{ui: vacask-hb-card}}

| Control | Key | |
|---|---|---|
| **Solver** | `Solver=vacask` | Shown once VACASK is found, or when the analysis already names it. **circuitRF** is `Solver=native`. A new analysis starts on the **Preferred circuit solver** of [Settings ▸ Solvers](settings.html#em3d) |
| **Method** (harmonic balance) | `Method=hb` or `shooting` | `hb` is VACASK's harmonic balance. `shooting` finds one period in the time domain: better for switching waveforms. Tones must be multiples of one fundamental |
| **TStab** | `TStab=20n` | How long shooting runs before it looks for the period. Blank is 10 periods; an oscillator's is 100 periods of `Fguess` |
| **Touchstone**, under **More** | `SnpAs` | [Below](#touchstone) |

```
analysis HB1 type=hb Tone=2 GHz MaxHarm=7 Solver=vacask Method=shooting
```

If VACASK is not found, the run stops and says so. It never falls back to circuitRF's engine.

## What each solver runs {#analyses}

| Analysis | circuitRF | ngspice | VACASK |
|---|---|---|---|
| DC | yes | yes | yes |
| [AC](simulations.html#ac) | yes | yes | yes |
| S-parameters, and their noise | yes | yes | yes |
| [Transient](transient.html) | yes | yes | yes |
| Device noise in a transient | | | yes: `Noise=yes`, `NoiseFMax`, `NoiseSeed` |
| Harmonic balance | yes | | yes |
| Shooting | | | yes |
| S-parameters under drive | yes | | yes, with `Method=hb` |
| Noise in harmonic balance | yes | | |
| Oscillator | yes | | yes, by shooting |
| Oscillator phase noise | yes | | |
| Loadpull, pursuit, envelope, DPD, TRL, fields | yes | | |

A parametric sweep runs any of them, one process of the external solver per point.

A bipolar transistor whose base resistance falls with current (`Irb`) has the same operating point on ngspice, but its AC and S-parameters differ from
circuitRF's by a few tenths of a percent: ngspice leaves that change out of the small-signal model.

## S-parameter blocks {#touchstone}

{{ui: vacask-ac-card}}

VACASK has no S-parameter element, and ngspice has one everywhere but in a transient. **Touchstone** says what stands for each SnP block, and for an EM cell:

| Choice | `SnpAs` | |
|---|---|---|
| **file** | `file` | ngspice reads the Touchstone file itself. The default for DC, S-parameters and AC on ngspice, and offered nowhere else |
| **snp2le** | `snp2le` | The default otherwise. The file converted to lumped elements by the [snp2le plugin](snp2le.html). The schematic keeps its SnP. With noise on, the model makes the file's thermal noise |
| **fit** | `fit` | circuitRF's own rational fit. It makes no noise, and a noise run warns |
| **refuse** | `refuse` | The run stops and names each block |

### When ngspice reads the file {#ngspice-file}

circuitRF gives ngspice your file, unchanged. Between two rows ngspice interpolates in a straight line. At DC it uses the first row. The block makes no
noise, and a noise run warns.

ngspice 47 misreads some files without saying so. The run goes ahead, and a **red** message in Messages says its result is wrong:

| In the file | What ngspice does |
|---|---|
| Frequencies in GHz, MHz or kHz | Reads them as Hz, so every frequency gets the last row. Save the file in Hz |
| Touchstone 2 with `[Two-Port Data Order] 12_21` | Swaps S12 and S21 |
| Three or more ports with a whole row on one line | Reads wrong numbers |

Or choose **snp2le** or **fit**, which circuitRF reads the file for.

### Conversion {#conversion}

**A file is converted once.** The conversion is kept in the workspace, in `results/touchstone-cache`, and used again by every later run, sweep point and
session. A changed file is converted again, as is one whose noise is switched on or off, or a new snp2le version.

**Auto Convert Touchstone**, under VACASK in Settings ▸ Solvers, decides what a **new** analysis that converts starts with: ticked, `snp2le`; not ticked, `refuse`.
Saved analyses do not change. It is greyed until the snp2le plugin is installed. A run without the plugin says how to get it.

A transient with `SpiceFit=yes` and no `SnpAs` uses `fit`.

An active file, one that is de-embedded, or one whose reference pin is not ground is refused by name.

## What a result says {#results}

A result from VACASK is not always exactly your schematic, so it says where they differ, in Messages and in the result:

- the VACASK version, and the path of the netlist it ran (in the workspace's `results` folder);
- each S-parameter block converted, with the model's order, its RMS error against the file, its largest singular value and whether it makes noise;
- each other part written as circuitRF's fit (`SpiceFit=yes`).

## What is refused {#refused}

Every part is translated exactly, or refused by name before anything runs. `circuitrf check` lists the same refusals. On VACASK these are refused:

- FET laws, system blocks, tuners, and a port with a complex or frequency-dependent impedance;
- a `Z_Port` whose impedance is not a resistance plus an inductance, unless `SnpAs=fit` asks for circuitRF's fit of it, which makes no noise;
- a lossy line, filter or bend, unless `SpiceFit=yes` asks for circuitRF's fit of it (transient only);
- a placed SPICE file, a coupled line, and `SpiceLines=rlgc`;
- a pulse with a zero rise or fall, and `IC` on an inductor.
- a tone that is not on the harmonic-balance or shooting grid, and with shooting a waveform source that does not repeat in the period;
- in an exported deck that holds both a transient and a harmonic balance, a tone with `Delay`, `Ramp` or `Damping`: write the two one at a time.

## Exporting the deck {#export}

**Simulate ▸ Generate Netlist** writes the `.cnl`, and beside it a deck for each external solver the bench names: `<name>.vacask.sim`,
`<name>.ngspice.cir`. S-parameter blocks are converted and their models written beside the deck, so it runs on its own.

From a terminal, for any bench, whichever solver its analyses name:

```
circuitrf netlist bench.csch -o bench.sim
vacask bench.sim
```

[`netlist`](cli.html#netlist-deck) has the options.

**File ▸ Import ▸ Netlist…** reads a VACASK deck back into a cell: see [Importing a whole netlist](spice-import.html#netlist).

## On another computer {#remote}

A run [sent to a host](remote-runs.html) with `Solver=vacask` uses the host's VACASK. On a Linux x64 host with circuitRF, in the account that runs it:

```
circuitrf solver install vacask --yes
```

`circuitrf solver list --host you@lab-box` shows whether it is found. A host without it refuses before anything is sent.

A conversion is made on the host, and the snp2le plugin can only be allowed there in circuitRF's window. On a host with no display, set **Touchstone**
to `fit`, or [convert the block to a cell](snp2le.html) first.

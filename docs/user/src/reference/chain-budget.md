---
title: RF Chain Budget
slug: reference/chain-budget.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > RF Chain Budget
lede: A receive chain stage by stage, each stage a System block with its own parameters - gain, noise figure, intercepts, compression, sensitivity and dynamic range in closed form, an N-way array included - and one action that writes the chain as test benches whose simulations put a number beside every one of them.
keywords: chain budget, link budget, cascade, EIRP, free-space path loss, atmospheric attenuation, Shannon capacity, data rate, fractional bandwidth, energy per bit, DC power, PAE, back-off, frequency-scalable, frequency sweep, stage count, NF allowance, n258, receiver, Friis, noise figure, cascaded IP3, IIP3, OIP3, P1dB, sensitivity, MDS, noise floor, SFDR, SNR, phased array, array gain, array factor, beam steering, taper, combiner, combining tree, active combiner, Wilkinson, phase shifter, limiter, splitter, superhet, dual conversion, second IF, image rejection, levels, blocker, IM3, canceller, cancellation depth, EVM, constellation, demodulation, .cchain
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#what">What it is</a></li>
<li><a href="#opening">Opening it</a></li>
<li><a href="#inputs">The system inputs</a></li>
<li><a href="#stages">The stages, and the parts a stage can be</a></li>
<li><a href="#scaling">Values that follow the frequency</a></li>
<li><a href="#cascade">What the cascade computes</a></li>
<li><a href="#array">Arrays: N elements into a combiner</a></li>
<li><a href="#variants">The combiner's four variants</a></li>
<li><a href="#link">A link in front of the chain</a></li>
<li><a href="#readouts">SNR, rate, DC power and the NF allowance</a></li>
<li><a href="#sweeps">Sweeps</a></li>
<li><a href="#transfer">Transfer to Schematic</a></li>
<li><a href="#conversions">More than one conversion</a></li>
<li><a href="#steering">Steering the beam in simulation</a></li>
<li><a href="#levels">Levels at every node</a></li>
<li><a href="#canceller">The canceller</a></li>
<li><a href="#demo">The modulated-signal demo</a></li>
<li><a href="#agreement">How closely the simulation agrees</a></li>
<li><a href="#format">The .cchain file</a></li>
<li><a href="#cli">From the command line</a></li>
</ol>
</nav>

## What it is {#what}

A **chain budget** is the spreadsheet every receiver starts as: an ordered list of stages, each with a gain, a noise
figure and an intercept, and the cascade worked out stage by stage. The RF Chain Budget is that table, with two
differences that matter here:

- **Every stage is a part circuitRF already has.** An amplifier stage is the System [Amplifier](system-components.html#amp)
  with the Amplifier's own `Gain`, `NF`, `IP3` and `IP3Ref`; a filter stage is the [Filter](system-components.html#filter)
  with its own `Response`, `Form`, band and `IL`. The budget reads each part's numbers the way the part's model behaves.
- **One action turns the chain into a simulation.** **Transfer to Schematic** writes the chain as test benches of
  those same parts, with the analyses that check the budget already set up and the budget's numbers written beside the
  simulated ones. The cascade is closed-form arithmetic; the check is circuitRF's own S-parameter, harmonic-balance and
  envelope analyses.

## Opening it {#opening}

- **Tools ▸ RF Chain Budget** opens a new chain: an LNA, a filter and a second amplifier.
- A `.cchain` in the workspace tree opens on a double-click.
- **File ▸ New ▸ Examples ▸ Systems and Radio Links ▸ RF Chain Budget** has a 2.45 GHz superhet, a four-element steered array, a front end
  with a canceller, a dual-conversion receiver and a 26 GHz link, each already transferred.

{{ui: chain-budget}}

The window has three parts, and every edit recomputes all of them at once:

- **The chain**, input on the left, drawn two ways that share one selection:
  - **Blocks**: one idealised block per stage, drawn with its System block's own symbol, with its own gain, NF and
    intercept under it and the cascade at its output (Σ) under that. An array is drawn compactly: the branch's stages
    once, each marked "× N", into one combiner block drawn as its variant — a direct combiner one N:1 symbol, a tree its
    levels of 2:1 (a deep one as "× levels"), an amplifier after each when it is active. A filter's block shows its
    band form. Drag a block left or right to move its stage: a line shows where it will land. **Delete**
    removes the selected block's stage. Right-click for **Insert Block** ▸ a part, which inserts a stage of that part
    where you clicked (the left half of a block before it, the right half after it), **Copy**, which puts the whole
    lineup on the clipboard as a picture to paste into a slide or a document, and **Remove Block**, which removes the
    block you clicked.
  - **Schematic**: the schematic Transfer would write, drawn as every circuitRF schematic is, without the bench's
    sources, analyses and isolators: each stage is its own parts (a composed stage its composition, a tree its levels
    of Combiners), and in an array every element's branch is drawn into the combiner. Above each stage are four lines:
    its own gain and NF, its own intercept and compression point, and the cascade's gain, NF, IIP3 and SNR at its output.
    Scroll to zoom, drag with the middle button to pan. **Z** and a drag zoom to a box, and **F**, the Fit button or
    a double-click fits. Right-click ▸ **Copy** copies it as the schematic editor copies: a picture for a slide or a
    document, and parts and wires to paste into a schematic.

  Clicking a block, or a part in the schematic, selects its stage, and the selected stage is drawn selected in both.
  A click off every block or part, or Escape outside a text box, clears the selection.
- **The stages**, one row each: the name, the part, and the part's parameters. Selecting a stage in either view
  scrolls its row to the top of the list.
- **The cascade, the levels and the canceller**, [Data Display](data-display.html) tabs: the cascade table, one
  row per stage; the [levels at every node](#levels), the budget's lines with the transferred benches' simulated
  points once they have run; the [Link](#link) tab, with the link's and the receiver's inputs and numbers; a tab for
  each [sweep](#sweeps) the chain asks for; and, for a chain with a canceller, [its depth](#canceller) against its
  errors. The chain's totals are below them.

Drag the gap between two of the three parts to give one more height.

**Undo** and **Redo** (the toolbar, or Ctrl+Z and Ctrl+Shift+Z, ⌘ on a Mac) step through every edit: an input, a stage's
name, part or parameter, and every stage added, removed or moved. A value typed into a box is one step. Undoing back
to the chain as it was opened or last saved leaves it unchanged, with nothing to save.

A value the budget cannot use is never taken. While you type one, its box is outlined in red, the reason is under the
chain's totals, and everything else keeps showing the last chain that worked; leave the box (or press Enter) with the
value still refused and it goes back to the last one that worked. A choice from a list that the budget refuses, such
as a tree combiner whose N is not a power of 2, is not made, and the reason is shown.

## The system inputs {#inputs}

| Input | Meaning |
|---|---|
| Frequency | The input (RF) frequency, in the frequency unit set in Settings ▸ General ▸ Units (GHz when that is Automatic). After a mixer the chain is at the difference frequency. |
| Bandwidth | The noise bandwidth B the noise floor, the MDS and the SNR are read in. |
| Input power | The signal at the input. In an array, at **each element**. |
| Source temperature | The noise temperature of what drives the input, an antenna's for instance. 290 K is T0. |
| Required SNR | What the demodulator needs: sensitivity is the MDS plus this. |
| Blockers | Carriers at the input besides the signal: an offset from the frequency (MHz when bare) and a level, dBm, each pair separated by `;` (`150 MHz, -40; 20 MHz, -50`). See [Levels](#levels). |

**Transfer to Schematic**'s drop-down has **include a modulated-signal demo**, which adds the [demo bench](#demo) to
what it writes.

## The stages, and the parts a stage can be {#stages}

A stage has a name (its instance name on the schematic), a part, and that part's parameters. Nine parts are System
blocks — the splitter and the array combiner are the library's [Combiner](system-components.html#combiner), an
active combiner that block with an Amplifier after each — and the library has no phase shifter, limiter or canceller,
so three more are **composed** of parts it does have. Transfer places exactly that composition. One more is **data**:
an [S-parameter data](#snp) stage is a Touchstone file.

| Part | What it is | Budget |
|---|---|---|
| Amplifier (`Amp`) | The System Amplifier. Any gain, negative included: a block with a gain, an NF and an intercept is one. `GainPerStage` makes it ⌈`Gain`/`GainPerStage`⌉ amplifier stages, for its [DC power](#readouts). `Model` picks its [compression law](system-components.html#amp): IP3 (blank), `Rapp` or `Saleh` at `Psat`, or `Table` from `File`. | G = `Gain` (a table's first-row gain); NF = `NF` (blank: noiseless). IP3: IIP3 from `IP3` and `IP3Ref`, IP1dB = IIP3 − 8.96 dB. Rapp, Saleh, Table: the law's own IP1dB, and its small-signal IIP3 where it has a third-order term (Rapp at p = 1, Saleh); not defined otherwise, which a note says and the cascade's intercept leaves out |
| Mixer | The System Mixer, down-converting to \|f − `Flo`\|. `Flo` is the LO the bench drives it with, at `Plo`. `Spurs` names a [spur table](#spurs). | G = `ConvGain`, NF = `NF` single-sideband (a DSB figure + 3.01 dB), IIP3 = `IIP3`, IP1dB = IIP3 − 8.96 dB |
| Attenuator (`Atten`) | A matched pad. | G = −`Loss`, NF = `Loss` |
| Filter | The synthesised Filter, in its passband. | G = −`IL`, NF = `IL`; a Chebyshev's ripple is not in the budget |
| Switch | A closed SPST switch. | G = −`IL`, NF = `IL` |
| Isolator (`Circulator`) | A circulator with its third port terminated. | G = −`IL`, NF = `IL` |
| Directional coupler (`Coupler`) | Its through arm, the coupled and isolated ports terminated. | G = 10·log10(1 − 10^(−`Coupling`/10)) − `IL`, NF = −G |
| Phase shifter (composed) | An Amplifier of gain −`IL` with `NF` and `IIP3`, and a TLIN of electrical length `Phase`. | G = −`IL`, NF = `NF` (blank: `IL`), IIP3 = `IIP3` (blank: linear) |
| Limiter (composed) | An Amplifier of gain −`IL`, NF = `IL`, whose intercept puts its input 1 dB compression point at `P1dB`. | G = −`IL`, NF = `IL`, IP1dB = `P1dB` |
| Canceller (composed) | A Directional Coupler whose isolated port takes a reference path that subtracts a copy of an interference from the main path. See [The canceller](#canceller). | G = −(`IL` − 10·log10(1 − c)), NF from the reference path's noise |
| N-way splitter | The [Combiner](system-components.html#combiner) from its common port, one output followed and the others terminated. | G = −(10·log10 N + `IL`), NF = −G |
| S-parameter data (`SnP`) | A Touchstone file on the [SnP](components.html#snp) block, read from port `In` to port `Out`. See [S-parameter data](#snp). | G = \|S(`Out`,`In`)\|² at the stage's frequency; NF from the file's noise data, or its own loss when passive; `NF` and `IIP3` when stated |
| N-way array combiner | The [Combiner](system-components.html#combiner), every input an element's branch: one N:1, or a tree of 2:1s, passive or active. See [Arrays](#array) and [the variants](#variants). | Direct, passive: signal +10·log10 N − `IL`, noise −`IL`, NF = `IL` |

Every part also takes a `Pdc`, its DC power (W, or with its unit: `5 mW`), which only the [power readout](#readouts)
reads; on an Amplifier with `GainPerStage` it is each amplifier stage's. Neither is written onto a bench.

**P1dB follows from the intercept** for every part that compresses, because an ideal Amplifier and Mixer have one
nonlinearity, a tanh limiter, whose 1 dB compression point is IIP3 − 8.9625 dB. An Amplifier with another `Model`
compresses by that law instead. The budget uses the part's own law, so the simulation it is checked against compresses
where the budget says.

### S-parameter data {#snp}

An **S-parameter data** stage puts a measured or simulated part into the chain as its Touchstone file: a filter, an
LNA, a cable, a board. Pick the file with **…** beside **File**; a file inside the workspace is written relative to it,
so the chain and its benches move with the workspace. Choosing the part asks for the file at once.

The file is interpolated to the frequency the stage sees — the chain's, or after a mixer the IF — exactly as the SnP
block interpolates it in a simulation, and renormalised to 50 Ω if it is referenced to another impedance. A file with
more than two ports is read from `In` to `Out`, every other port terminated in 50 Ω.

| Quantity | From the file |
|---|---|
| Gain | \|S(`Out`,`In`)\|², between 50 Ω terminations |
| NF, from noise data | A two-port read 1 → 2 with a noise block: its Fmin, Γopt and Rn at the stage's frequency (linear between rows, as the block takes them), at a 50 Ω source |
| NF, passive, no noise data | Its own thermal noise: F = (1 − \|S(`Out`,`Out`)\|²) / \|S(`Out`,`In`)\|², its loss when matched |
| NF, with gain and no noise data | Unknown: give `NF` |
| IIP3 | `IIP3`; blank, linear |

`NF` stated replaces the file's figure and may not be below it. On the benches a stated `NF` above the file's own, or a
stated `IIP3`, is an ideal Amplifier of 0 dB after the block that carries the extra noise and the intercept, so the
simulation still checks the stage.

The budget does not extrapolate. It refuses the chain, naming the stage, when:

- no file is named, there is no file at the path, or the file is not Touchstone;
- `In` or `Out` is not one of the file's ports, or both are the same port;
- the stage's frequency is outside the file's frequencies, or outside its noise rows when the noise comes from them
  (state `NF` to use the file there);
- the file has gain and no noise data, and `NF` is blank;
- a relative path is given in a chain that has not been saved.

A blocker that reaches the stage outside the file's frequencies is carried at the file's nearest frequency, as the block
holds it in a simulation, and the Notes say so.

## Values that follow the frequency {#scaling}

A stage parameter that is a number may also be written as a value of the frequency, so a stage scales as the carrier
moves and a [frequency sweep](#sweeps) shows it:

| Written as | Example | Read |
|---|---|---|
| A number | `8.5`, `8.5 dB`, `2.35 GHz` | as always |
| An expression | `0.045*f_GHz + 1.29` | in `freq` (Hz) or `f_GHz` (GHz), with the [expression language](expressions.html)'s functions: `log10`, `ceil`, `min`, `max`, `a < b ? x : y`; a unit glued to its number, `freq - 3GHz` |
| A table | `lna_nf.csv` | a CSV file of `freq,value` rows (the frequency in Hz, or with its unit, `26 GHz`; a first line that is not a row is its header), linear between rows |

Each is read at **its own stage's input frequency**: the chain's, and after a mixer the IF. A mixer's `Flo` is read
first, then the frequency moves, so `Flo = freq - 3GHz` keeps the IF at 3 GHz wherever the carrier is, and a filter's
`F1 = freq - 1.5GHz` follows the carrier. The budget, the levels and every bench read the resulting number, the one the
budget used, written in full: an ideal block on a schematic takes a number, not a function of the frequency.

A table is never extrapolated: a frequency outside its rows is a refusal that names the stage and the table's range. So
is an expression that cannot be evaluated there (`log10` of a negative number), or one that is not a real number. An
expression that reads any name but `freq` and `f_GHz` is not a number, and is refused as one. A relative table path
resolves from the workspace, as an SnP stage's file does.

The power-of-a-frequency forms a datasheet curve fit takes are one line each: a saturated power with a knee,
`freq < 30e9 ? 32.5 - 6*log10(f_GHz) : 45.79 - 15*log10(f_GHz)`; a loss rising with frequency, `0.012*f_GHz + 0.4`; an
amplifier stage's gain falling to 0 dB near the technology's limit, `33 - 15*log10(f_GHz)`.

## What the cascade computes {#cascade}

Each row of the cascade is the chain up to and including that stage, referred to the chain's input. With G the
available-power gains, T the noise temperatures and T0 = 290 K:

| Quantity | Formula |
|---|---|
| Gain | G = Π gᵢ |
| Noise (Friis) | Te = Σ Teᵢ / Gᵢ₋₁ with Teᵢ = T0·(Fᵢ − 1); F = 1 + Te/T0; NF = 10·log10 F |
| Each stage's share | (Teᵢ / Gᵢ₋₁) / Te: the same split a noise run's `NFpct` reports |
| Intercept | 1/IIP3 = Σ Gᵢ₋₁ / IIP3ᵢ (in mW); OIP3 = IIP3 + G |
| Compression | 1/IP1dB = Σ Gᵢ₋₁ / IP1dBᵢ; OP1dB = IP1dB + G − 1 dB |
| Output power | Pout = Pin + G |
| Thermal noise floor | 10·log10(k·Ts·B) + 30 dBm, the source's own noise |
| Output noise | 10·log10(k·(Ts + Te)·B·G) + 30 dBm |
| MDS | 10·log10(k·(Ts + Te)·B) + 30 dBm: the input signal at 0 dB SNR |
| Sensitivity | MDS + required SNR |
| SNR | Pin − MDS |
| SFDR | (2/3)·(IIP3 − MDS) |

The intercept sum takes every stage's third-order products in phase, the worst case. For ideal blocks with real gains
that is exactly what happens, and the two-tone simulation agrees to 2×10⁻⁴ dB. It takes each stage's products from the
wanted signal alone: an amplifier right after a mixer, with no filter between them, also sees the mixer's sum product,
and its third-order term mixes that with the IF onto the IF's own IM3, which the budget does not have (0.44 dB of IIP3 in
the dual-conversion example without its roofing filter). The compression sum is an approximation of
the same form: when two stages compress at similar levels the cascade compresses a little later than it predicts (see
[agreement](#agreement)).

**A mixer's noise figure is its single-sideband one**, and an SSB figure is stated with the image sideband terminated at
T0. The budget also takes the image as filtered of every earlier stage's noise, which is what a preselector is for. That
holds when the image filter is right in front of the mixer: a stage between them, an amplifier say, puts its own noise
at the image, which the budget does not have. **To see how much of an image a chain rejects**, give it a blocker at the
image's offset: the [levels](#levels) carry it through each filter's own response and each mixer, and its level at the
output, against the signal's, is the chain's rejection of that image.

## Arrays: N elements into a combiner {#array}

A **Combiner** stage makes the chain an array. Every stage before it is one element's branch, repeated N times; the
stages after it are the one receiver the elements are combined into. Every number is then referred to **one element's**
input, and the input power is per element.

- **Signal** from the N branches arrives in phase and adds in amplitude: the combiner's signal gain is
  +10·log10 N − `IL`.
- **Noise** from the N branches is uncorrelated and adds in power: the combiner's noise gain is −`IL` only. The array's
  noise temperature is therefore one branch's Friis sum, with the combiner's excess loss as a pad, and its NF is one
  element's.
- **SNR** rises by 10·log10 N, the **array gain**: SNR = Pin + 10·log10 N − 10·log10(k·(Ts + Te)·B) − 30. The MDS and
  sensitivity per element fall by the same amount.
- **Intercepts** after the combiner see N times one element's power, so the intercept and compression points referred
  to one element fall by 10·log10 N for the stages after it, and the output-referred ones rise.

`Steer` is the phase step of the arriving wave between adjacent elements. Transfer draws the wave's extra path to
element k as a line of (k − 1)·`Steer` in front of it, and sets element k's phase shifter to `Phase` + (N − k)·`Steer`,
which brings every element to the combiner in phase. Without a phase shifter before the combiner a non-zero `Steer`
misaligns the elements, and the budget says so: its coherent sum assumes they are aligned.

## The combiner's variants {#variants}

A Combiner stage is one of four, chosen by two parameters:

| | `Kind` = Passive | `Kind` = Active |
|---|---|---|
| **`Topology` = Direct** | one N:1 combiner of loss `IL` | the N:1 combiner, then an amplifier of `Gain`, `NF` and `IIP3` |
| **`Topology` = Tree** | log2 N levels of 2:1 combiners, each of loss `IL` | each level's 2:1 combiners each followed by an amplifier |
| **`Topology` = Levels** | one N:1 combiner, any N, with the loss of the ⌈log2 N⌉ levels a tree would take: ⌈log2 N⌉·`IL` | that combiner, then an amplifier |

`Levels` is the tree's budget for any number of elements, which a [receive array swept](#sweeps) over 6 or 11 elements
needs: an ideal N-way sum through ⌈log2 N⌉ lossy levels. It is transferred as one N:1 combiner of that loss, which its
benches check as they check a direct one. A real tree of 6 has unequal paths, which `PathIL` states.

| Parameter | Meaning |
|---|---|
| `N` | The number of elements. A tree combines in pairs, so its N is a power of 2; any other N is refused, with Direct as the remedy. |
| `Topology` | `Direct`, `Tree` or `Levels`. |
| `Kind` | `Passive` or `Active`. |
| `IL` | Each combiner's loss above the ideal split, dB. A tree takes one value for every level, or one per level, the first level (next to the elements) first: `0.3, 0.4`. |
| `PathIL` | Passive only: each element path's own extra loss, N values, dB — an amplitude taper, or an imbalance. Blank: none. |
| `Gain`, `NF`, `IIP3` | Active only: each combiner's amplifier; one value, or one per level. Its 1 dB compression point is its intercept's, IIP3 − 8.96 dB, as every amplifier's here. |
| `Steer` | The arriving wave's phase step between elements (see above). |

**Each variant's budget is the cascade of its own levels**, and every number is referred to one element's input:

- The element paths first. With amplitudes a_k = 10^(−`PathIL`_k/20), N in-phase inputs of power P combine to
  (Σa_k)²·P/N and their uncorrelated noise to (Σa_k²/N)·n²; the weighting itself is a matched passive network at T0,
  adding T0·(N/Σa_k² − 1) of noise. With equal paths all three are N·P, n² and nothing.
- Then each level: a passive n-way level of loss L gains n·(1/L) in signal and 1/L in noise and adds T0·(L − 1) of
  noise; an active level's amplifier follows it with its own gain, noise figure and intercept.
- Signal and noise gains, noise temperatures and intercepts cascade through the levels exactly as they do through a
  chain: Friis with the noise gains, the intercept sum with the signal gains. The amplifiers of one level are in
  parallel, each fed by its own pair, and identical, so together they behave as one amplifier seeing the combined
  power.
- The **array gain** is the signal gain over the noise gain: (Σa_k)²/Σa_k², which is N for equal paths and less with a
  taper.

So a passive tree's loss accumulates level by level, and its noise figure is its whole loss; a direct combiner has one
loss. An active combiner's noise figure is set by its first level, and its intercept by its last, which sees the most
power: in the example's array, the active tree's IIP3 is 7 dB below the direct active combiner's.

The example's array, the same four elements into each variant (`IL` 0.5 dB, the amplifiers 10 dB, NF 2 dB,
IIP3 10 dBm), at the combiner's output and per element:

| Variant | Gain | NF | IIP3 | OIP3 | Array gain |
|---|---|---|---|---|---|
| Direct, passive | 18.52 dB | 1.33 dB | −9.19 dBm | 9.33 dBm | 6.02 dB |
| Tree, passive | 18.02 dB | 1.35 dB | −9.19 dBm | 8.83 dBm | 6.02 dB |
| Direct, active | 28.52 dB | 1.43 dB | −11.88 dBm | 16.64 dBm | 6.02 dB |
| Tree, active | 38.02 dB | 1.45 dB | −18.77 dBm | 19.26 dBm | 6.02 dB |

## A link in front of the chain {#link}

On the **Link** tab, **a transmitter and a path in front of the chain** adds a transmit array and the path to the receiver, with its margins:
the power they deliver to each receive element becomes the chain's input power, and the receive array is the chain's
own [Combiner](#array) (one element with none). The transmitter and the path are not stages, because a stage before the
combiner is one receive element's branch and every number is referred to that element's input. Each input but
`Elements` and `Distance` may be a number, an expression or a table, [read at the carrier](#scaling).

| Transmitter | Meaning |
|---|---|
| `Psat` | Each transmit element's PA saturated output, dBm. |
| `Backoff` | Its output back-off: Pout = `Psat` − `Backoff`. The [TX bench](#tx) shows what a back-off costs in EVM and ACPR. |
| `Loss` | From each PA to its antenna element (a switch, a line), dB. |
| `AntennaGain` | Each transmit element's gain, dBi. |
| `Elements` | Mtx, the transmit elements, all in phase toward the receiver. |
| `PaGain`, `PAE`, `Pdc` | For the DC power: the PA's gain and its power-added efficiency at the back-off, %, or each element's DC power stated. |

The path is the **Propagation** section, in four groups. **Path:**

| Path | Meaning |
|---|---|
| `Distance` | The path: metres, or with `m` or `km` (`200 m`, `0.2 km`). On a satellite path the slant range comes from the orbit instead. |
| `Attenuation` | Extra attenuation along it, dB/km: a number, an expression or a table of the carrier. |
| `RxAntennaGain` | Each receive element's gain, dBi. |
| `Model` | The large-scale model, by its ITU-R recommendation or 3GPP report: any model of the [Propagation Channel](propagation-channel.html#models) (`free`, `logdist`, `multislope`, `tworay`, `38901`, `P1238`, `P1411`, `P526`, `satellite`, `P1812`). Blank is free space. |
| `TxHeight`, `RxHeight` | The antennas' heights, 1.5 m when blank. |

**Large scale** holds the chosen model's own parameters and **Added losses** the losses every model takes (partitions,
clutter, building entry, vegetation, polarization and pointing, gas, rain, clouds, scintillation, the ionosphere), both read
from the same registry as the component's, with the same names; each field shows its default. **Margins:**

| Margins | Meaning |
|---|---|
| `Availability` | The percentage of time (or of locations) the link must work, 99 % when blank. Rain, clouds and scintillation are taken at 100 minus it. |
| `Fading` | The small-scale fading the margin covers: `none` (blank), `rayleigh`, `rician`, `nakagami`. |
| `KFactor`, `m` | Rician K in dB (blank: the model's, where it gives one); Nakagami m (blank: 1). |
| `Sigma` | The shadowing standard deviation in dB; blank: the model's. A model that states its own (`logdist`) shows it under Large scale instead. |
| `Margin` | `composite` (blank): the margin of shadowing and fading together; `sum`: the two margins added, the conservative bound. |
| `TargetBer`, `Modulation` | The uncoded bit error rate the link must reach, and the modulation (blank: the Demo bench's 64-QAM). Without a target, the stated Required SNR is used. |

```
Pout = Psat − Backoff
EIRP = Pout − Loss + AntennaGain + 20·log10(Mtx)           Mtx PAs in phase: Mtx of power, Mtx of directivity
L    = Lfs + (L_model − Lfs) + Σ added losses + Attenuation·d/1000     rain at the availability is in L
Prx  = EIRP − L + RxAntennaGain                             at each receive element
Pin  = min(Prx, IP1dB − RxBackoff)                          the chain's input

M_shadow = σ · Q⁻¹(1 − p)                                   lognormal shadowing at availability p
M_fade   = −10·log10(x),  F(x) = 1 − p                      F the fading power's distribution at mean 1:
           Rayleigh −10·log10(−ln p): 19.98 dB at 99 %, 30.00 dB at 99.9 %; Rician and Nakagami numerically
M_comp   = the same for lognormal-shadowed fading           the default margin
SNR_req  = Eb/N0 at the target BER + 10·log10(bits per symbol)
margin   = Prx − M − (MDS + SNR_req)                        the availability is met when it is 0 or more
```

With `Model=free` and only `Distance` and `Attenuation`, the link is exactly the free-space one: every other term is 0.

The readouts beneath the Blocks view's propagation card and in the summary are the loss, the margins at the availability,
the sensitivity, the **link margin**, whether the availability is met and the distance at which the margin is zero. The
breakdown is one row and one cube per term: `Lfs_dB`, `Excess_dB` (the model over free space), `Atm_dB`, `Gas_dB`,
`Rain_dB`, `Clutter_dB`, `Partitions_dB`, `BuildingEntry_dB`, `Vegetation_dB`, `Polarization_dB`, `Pointing_dB`,
`Ionosphere_dB`, their total `PathLoss_dB`, and `Loss_dB` over all of them; then `Sigma_dB`, `Mshadow_dB`, `Mfade_dB`,
`Mcomp_dB`, `Msum_dB`, `Margins_dB` (the one taken), `SNRreq_dB`, `LinkMargin_dB` and `ZeroMarginDistance_m`. A satellite
path adds `Latency_ms`, `Doppler_Hz` and `DopplerRate_Hzps`. `Rain=drawn` is taken as `fixed` here, at the availability,
and drawn drop by drop on the [Link bench](#link-bench), which checks every one of these margins by Monte Carlo.

**The receiver's ceiling.** A link that delivers more than the receiver takes is held at its input P1dB less
`RxBackoff` (10 dB), as power control or a variable gain would hold it, and the Notes say so. Without a link the input
is not moved, and the Notes say when it is above that ceiling. Which stage sets the compression is in the cascade
table's **P1dB share** column, each stage's share of 1/IP1dB; when the largest share is after the combiner the Notes
name it. That is the common case in an array: the elements' signals reach a mixer after the combiner in phase, N times
one element's power, so a mixer compresses long before any element's LNA does.

**The combiner convention.** A Combiner here is a matched N:1 network: N in-phase element signals come out at N times
one element's power, their noise once. Some analyses count the in-phase sum in voltage instead, 20·log10 N of signal
and 10·log10 N of noise. The SNR, and every readout below, is the same either way; the absolute level after the
combiner differs by 10·log10 N.

EIRP and the path have no circuit to simulate; the benches run the receiver at the power the link delivers, and the
closed forms above are checked against an independent calculation, `testdata/chain/link_reference.py`.

## SNR, rate, DC power and the NF allowance {#readouts}

Every chain, with a link or without, reads as a receiver of data. The **Receiver** row of the Link tab holds the inputs:

| Input | Meaning |
|---|---|
| `FBW` | A fractional bandwidth: B = `FBW` · frequency (0.1 for 10 %), which then replaces the Bandwidth input, for the noise too. Blank: the Bandwidth input. |
| `Streams` | Orthogonal streams (two polarisations, MIMO layers), each with its own hardware: the rate and the DC power both multiply by it, and the energy per bit does not move. |
| `NfAllowance` | The NF allowance's step, dB (1). |
| `RxBackoff` | The receiver's ceiling below its input P1dB, dB (10). |

| Readout | Formula |
|---|---|
| Noise at the input | the MDS, 10·log10(k·(Ts + Te)·B) + 30 − 10·log10(A): kTB and the array's NF |
| NF of the array | 10·log10(F/A), F the per-element noise factor and A the array gain; in linear terms F/A = F_A/M + (F_B − 1)/G_A for equal paths and F_A/A + (F_B − 1)/G_A with a `PathIL` taper: F_A the front end's to the combiner's output, F_B the stages after it, G_A the gain to that output with the array gain; below 0 dB for a large array |
| SNR, margin | Pin − MDS; SNR − required SNR |
| Rate | S · B · log2(1 + 10^(SNR/10)), Shannon's capacity over S streams |
| PA DC power | (Pout − Pout/G) / PAE, at the back-off, unless the transmitter's `Pdc` is stated |
| DC power | S · (Mtx · P_PA + Mrx · Σ P_branch + Σ P_after): the branch's stages once per receive element, the combiner and every stage after it once |
| Energy per bit | DC power / rate |
| NF allowed after a stage | 10·log10(1 + F_k·(10^(X/10) − 1)·Gn_k), X the allowance: the largest NF the rest of the chain may have for the whole to stay within X dB of the NF up to stage k (F_k and Gn_k its cumulative noise factor and noise gain) |

The **NF left** column of the cascade table is the last of these: after the example's LNA, the rest of the chain may
have an NF of 16.7 dB and cost the chain 1 dB. It is what tells how much gain an LNA needs before a noisy mixer.

## Sweeps {#sweeps}

The **Sweeps** row of the Link tab takes up to six sweeps, each one line, as the Blockers are:

| Sweep | Line | Points |
|---|---|---|
| `Frequency` | `20 GHz, 40 GHz, 41` | carriers evenly from the first to the last |
| `TxElements` | `4, 1024, 9` | transmit array sizes spread evenly in ratio, each rounded to a whole element and kept once |
| `RxElements` | `1, 64, 13` | the receive Combiner's N, the same way; 1 is one element with no combiner |
| `Distance` | `50, 5000, 41` | the link's distance, m, spread evenly in ratio; not on a satellite path, whose distance is its slant range |
| `Elevation` | `10, 90, 17` | a satellite path's elevation, deg, evenly, to 90 at most |
| `Availability` | `90, 99.99, 21` | the availability, %, evenly, below 100 |

Each point is the whole chain budgeted again there, every expression and table read at that point's carrier. Each sweep
has its own tab: the link levels (EIRP, the received power at each element, the chain's input, the ceiling and the
noise, the MDS), the SNR and margin, the rate and the DC power, over its own axis, a log one for an array's sizes. A point the budget refuses (a table read
outside its range) is left out, and one note gives how many and why; a carrier where a Filter's passband no longer holds
the stage's frequency is noted, since the budget takes its loss there and not its roll-off.

{{ui: chain-budget-link}}

A sweep is not a bench: transfer the chain at a point (set the frequency, or `Elements`, or `N`) and its benches check
that point. `circuitrf chain -o` writes each sweep as a group of the DataSet, named after it (`Frequency.SNR_dB`).

## Transfer to Schematic {#transfer}

**Transfer to Schematic** saves the chain and writes its test-bench cells beside the `.cchain`, named after it, each
with a Data Display of the same name that Simulate opens on the bench's own result. Every chain gets 1-Tone, 2-Tone,
Envelope and Levels; a chain with blockers a Blockers bench; a chain with a canceller a Canceller bench; an array whose
branch has no mixer Steering (when the branch has a phase shifter) and Combiners; and, when asked, the Demo. A chain
with more than one mixer gets most of them once per [conversion](#conversions):

| Bench | Source | Analyses | Measures |
|---|---|---|---|
| `<chain> 1-Tone` | a P1Tone per element (port 1 … N), a Port at the output | without a mixer, an [S-parameter run](simulations.html#sp-noise) with `Noise=yes`; with one, [harmonic-balance noise](simulations.html#hb-noise) with the LO running. And a harmonic-balance drive sweep at the predicted IP1dB | gain, NF, each stage's cumulative NF from the run's own shares, IP1dB, OP1dB |
| `<chain> 2-Tone` | a PnTone per element, 1 MHz apart, 50 dB below the predicted IIP3 | [multi-tone harmonic balance](simulations.html#two-tone) | gain, IIP3, OIP3, and each stage's gain and OIP3 at its output |
| `<chain> Envelope` | a MOD_Source per element: an NR carrier, its source noisy at the source temperature | [envelope](simulations.html#envelope-noise) with `Noise=yes` and `EvmSplit=yes` | in-channel SNR, the EVM's noise part, output power and output noise |
| `<chain> Steering` | a plane wave: one Port into a Combiner used as a splitter, path k delayed by the wave's extra path; the elements and the combiner, a Port at its output | an S-parameter run with `Noise=yes` in a sweep of `theta_in` (−90° to 90°) within a sweep of `theta_steer` (−30°, 0°, 30°) | the pattern against the arriving angle beside the closed-form array factor; at each beam's peak the gain, the NF and the array gain. See [Steering](#steering) |
| `<chain> Combiners` | the same elements into each of the four [variants](#variants), each fed by its own wave at broadside | one S-parameter run with `Noise=yes` | each variant's gain and NF, beside its budget, intercepts and array gain |
| `<chain> Levels` | a PnTone per element, two tones 1 MHz apart, each at the input power | multi-tone harmonic balance, on the 2-Tone bench's mixing order | the signal and its IM3 at every node. See [Levels](#levels) |
| `<chain> Blockers` | a PnTone per element with every blocker, an isolator after every stage | harmonic balance | every blocker at every node |
| `<chain> Canceller` | the canceller on its own: a wanted signal and an interference from MOD_Sources | envelope runs, swept | the depth against each error, the wanted signal's EVM, SNR and constellation with and without cancellation. See [The canceller](#canceller) |
| `<chain> Demo` | a MOD_Source of NR 64-QAM and one of DBPSK per element; the LO with a phase-noise mask | envelope with `Noise=yes` and `EvmSplit=yes`, the input power swept | the constellation, the EVM against the input power, its noise and distortion parts. See [The demo](#demo) |
| `<chain> TX` | a chain with a [link](#link): one transmit element's PA, an NR 64-QAM carrier from a MOD_Source, through its `Loss` | envelope, swept over the back-off from `Psat` | the output against the budget's Pout − Loss, the EVM and the adjacent-channel ratios. See [The TX bench](#tx) |
| `<chain> Link` | a chain with a [link](#link) and no receive array: the TX bench's PA, a [Propagation Channel](components.html#propagationchannel) with the link's model, availability and fading, the receive chain, a modulated source | an S-parameter run swept over the drops; envelope with `Equalizer=pilot` at two of them | the outage at the budget's margin, the received power at the availability, the margin, the rain; EVM and BER at the median drop and at the outage drop. See [The Link bench](#link-bench) |

The chain's parts are placed as written. Three things are the bench's and not the chain's:

- the **sources, the load and each mixer's LO**, a P1Tone at `Flo` and `Plo`;
- an **isolator in front of each mixer** (a Circulator whose third port is terminated at the ambient). It terminates the
  mixer's image at T0, the termination its SSB noise figure is stated against. A filter in front of a mixer reflects the
  image instead, and the mixer's noise then differs: in the superhet example the harmonic-balance noise figure reads
  0.28 dB higher without the isolator. Delete it to see what your own image termination does;
- in an array, the **arriving wave's path**: a TLIN of (k − 1)·`Steer` in front of element k (on the Steering and
  Combiners benches, the splitter's own path phases instead).

Every bench sets `temp = 16.85`, which puts every part at 290 K, the temperature a noise figure is stated at. Each row
of its MEAS block reads one analysis, so `circuitrf hb … -a SW1` evaluates the compression rows on its own. The envelope
SNR is measured over the NR carrier's occupied bandwidth (the 15 kHz-spacing channel nearest the chain's bandwidth), and
its prediction beside it is computed in that bandwidth.

An array's 1-Tone bench has N + 1 ports. Its gain is |Σₖ S(N+1, k)|², which is the budget's only if every phase shifter
removes its element's steering, and its NF is one element's: F = 1 + (F₁ − 1)·|S(N+1, 1)|²/Σₖ|S(N+1, k)|², where F₁ is
the noise factor from port 1 with the other elements' terminations noiseless — F = 1 + (F₁ − 1)/N for equal paths.

### The TX bench {#tx}

The TX bench is one transmit element: an NR 64-QAM carrier into an Amplifier of `PaGain` whose output intercept is
`Psat` + 10·log10(π²/4) = `Psat` + 3.92 dB — the tanh limiter saturates its fundamental that far below its intercept —
then the transmitter's `Loss` as an Attenuator, into 50 Ω. An envelope run is swept over the back-off `BO` from 10 dB of
overdrive to 16 dB back, and the link's own, with the drive `Pin = Psat − BO − PaGain`. Its display: the output at the
antenna against the budget's `Psat − BO − Loss`, their difference, the EVM and the two adjacent-channel ratios against
the back-off, and a table at the link's back-off.

The budget takes the PA's output as `Psat − Backoff`; the bench shows what that leaves out. The ideal PA is soft, its
1 dB compression point 6 dB below `Psat`, and an NR carrier's peaks reach it: in the example at 8 dB of back-off the
output is 0.92 dB below `Psat` − 8 dB and the EVM 6.3 %, at 12 dB 0.41 dB and 2.9 %. Choose the back-off for the EVM and
ACPR the link needs, from this table. A memoryless PA's EVM and ACPR do not depend on the bandwidth, so the bench's NR
carrier is the 15 kHz-spacing channel nearest the chain's bandwidth, 50 MHz at most; the subcarrier spacing changes
neither the budget nor what a memoryless block does to a carrier's EVM.

### The Link bench {#link-bench}

The budget's received power and margins are closed forms; the Link bench simulates them. It is the TX bench's PA at the
link's `Backoff`, its `Loss`, the path's `Attenuation` as an Attenuator, then a Propagation Channel `CH1` carrying the
link's model with its distance, heights and every parameter of the Propagation section, its availability and its fading
(`Fading`, `KFactor`, `m`), `f0` at the chain's frequency, `TxGain` = `AntennaGain` + 20·log10(`Elements`) and `RxGain`
= `RxAntennaGain`. Then the receive chain as written and a 50 Ω Port. The source is the Demo bench's NR carrier at the
link's `Modulation` (64-QAM when blank), or a single carrier filling the bandwidth on a satellite link and for BPSK or
8PSK. Each drop is one realization of the channel: its shadowing, its fading (frozen, `fD=0`) and, with `Rain=drawn`,
its rain.

**The margins.** An S-parameter run is swept over `drop` from 1 to 100/(1 − p) drops at the availability p (10,000 at
99 %, 100,000 at 99.9 %, at least 1,000 and at most 100,000), about a hundred of them below the margin. Each drop's
received power is the PA's output at the antenna less the attenuation plus the channel's gain, its report's `Gain_dB`.
The display sets beside the budget:

| Row | Budget | Drops |
|---|---|---|
| outage at the margin | 1 − p | the fraction of drops below the budget's received power less its margins, with its exact 95 % interval |
| received power at the availability | received power − margins | the drops' (1 − p) percentile |
| margin | the margins taken | the budget's received power less that percentile |
| rain at the availability (with `Rain`) | the rain margin | the drops' rain at the availability's percentile |

and the drops' received power as a CDF, whole and around the margin. On a Rayleigh link at 99 % the outage at the
20 dB margin reads 1 %, within its interval; on a geostationary link at 99.9 % with `Rain=drawn`, 0.1 % of the drops
rain harder than the budget's rain margin. `Rain=drawn` is the bench's: the budget takes the rain at the availability,
as `Rain=fixed` does, and the drop sweep draws the rain's time percentage for each drop.

**The signal.** An envelope run with `Equalizer=pilot` at two drops picked from that sweep — its median and the drop at
its (1 − p) percentile, ranked by received power — so EVM, counted BER and estimated BER are read where the budget says
the link is typical and where it is about to fail. Beside each EVM, the EVM the budget's SNR gives at that drop's
received power (noise alone, 1/√SNR); the difference is mostly the PA's distortion at its back-off, which the TX bench
shows on its own. The transmit side is solved once and replayed into the second drop.

A chain whose receive side is an array has no Link bench: a Propagation Channel reaches an array through a Phased
Antenna Array end, which a bench does not emit. In the Blocks view, a click on the propagation card opens the Link bench
once Transfer to Schematic has written it.

## More than one conversion {#conversions}

Every bench Transfer writes is checked against what its runs take: a harmonic-balance run at most six tones and 600
mixing products, its noise run one or two tones, and an envelope run two fundamentals, the carrier's and one LO's, with
the LO more than three of the carrier's bandwidths from it. Each LO is a tone of its own, so a chain with two mixers
outgrows them: its 1-Tone bench's noise run would have three tones, and its envelope runs three fundamentals.

Such a chain is checked **once per conversion**. Conversion k runs from the stage after mixer k − 1 (from the input, for
the first) to mixer k (to the output, for the last), so each holds one mixer and the filtering in front of it. Its
benches are named after the IF it ends at, `<chain> IF1 1-Tone`, `<chain> IF2 1-Tone` and so on, and each is the chain
from that point on:

- driven at the IF the conversion before it ends at, at the budget's level there, with every blocker as it arrives
  there;
- from a source whose temperature is the noise the stages before it deliver, (Ts + Te)·Gn, so that its SNR and its
  noise floor at every node are the whole chain's;
- beside its own budget: its gain, NF and intercepts are those of its own stages, and the whole chain's follow from them
  by the same sums, F = F₁ + (F₂ − 1)/G₁ and 1/IIP3 = 1/IIP3₁ + G₁/IIP3₂.

A bench one run can hold is still written for the whole chain, at a lower mixing order when the cap needs it. A
dual-conversion chain's 2-Tone bench is one: four tones (the two, and both LOs) at MaxMixOrder 5, the least that carries
the output's IM3, retain 341 mixing products, where the 7 its IF stages converge at would retain 1,121. Transfer says
so, and the intercepts read 3×10⁻³ dB high ([agreement](#agreement)). A run of the whole chain also sees what a
conversion's bench, fed a clean IF, cannot: the cross-products of the [cascade](#cascade)'s note. The 1-Tone, Levels and Blockers benches go per
conversion together, since the Levels display reads all three node by node. In the window the Levels tab then shows
the budget's lines, and each conversion's display its simulated points.

A bench no run can hold even per conversion is not written, and both Transfer and `circuitrf check` say why (in `check`,
a `chain.bench.left-out` warning). Two causes besides too many tones or products:

- **An LO within three bandwidths of the envelope's carrier.** The Envelope and Demo benches send an NR carrier near the
  chain's bandwidth, 5 MHz for 4.5 MHz. A second IF of 10.7 MHz puts the second LO 10.7 MHz from that carrier at the first
  IF, and the second conversion's Envelope and Demo benches are left out; a second IF of 21.4 MHz runs.
- **Two products on one frequency, one of them read.** A blocker exactly on a mixer's image converts to exactly where
  another tone's product lands, and a harmonic-balance run cannot tell the two apart. Move the blocker a little off the
  image, as the example's second blocker is. Two products the bench reads neither of do not stop it: blockers spaced
  evenly put their differences on one frequency, and the bench runs, a few thousandths of a dB off, and says so. An
  envelope run takes no coincidence at all: an LO at two thirds of the signal puts the IF on a second product too.

## Steering the beam in simulation {#steering}

The Steering bench is the array at the combiner, fed by a plane wave and steered from its own VAR block:

| Variable | Meaning |
|---|---|
| `theta_in` | The arriving wave's angle from broadside, degrees. The bench sweeps it from −90° to 90° in 1° steps. |
| `theta_steer` | The angle the phase shifters steer to, degrees. The bench sweeps −30°, 0° and 30°. |
| `d_over_lambda` | The element spacing in wavelengths, 0.5. |
| `taper` | An amplitude taper, dB: the two edge elements' paths lose `taper` more, the others a share in proportion to their distance from the centre. 0. |
| `psi_in`, `dphi` | 360°·d/λ·sin θ for the wave and for the steer: the phase step between adjacent elements. |

The wave is one Port into a Combiner used as a splitter, whose path k has the phase −(k − 1)·`psi_in`: element k
receives the wave (k − 1) element spacings later. Each element's phase shifter advances it by (k − 1)·`dphi` (its line is
(k − 1)·(360° − `dphi`) long, the same phase at the bench's frequency and never a negative length), and the taper sits on
the combiner's paths. Because the splitter shares the wave's power equally and its own isolation network is noisy at
T0, each element sees an equal share of the signal and its own, uncorrelated, thermal noise, as an element of a real
array does from its own antenna.

Its display plots the **pattern**, the simulated gain over the budget's peak gain at the combiner, against `theta_in`
for each steer angle, and beside it the closed-form array factor:

```
AF(θ_in) = | Σₖ a_k · e^(−j·(k − 1)·(ψ_in − ψ_steer)) | / Σₖ a_k,      ψ = 2π·(d/λ)·sin θ
```

with a_k each path's amplitude weight (its `PathIL` and the `taper`). Each peak sits at its steer angle, and there the
table reads the gain, the NF from the wave's port and the **array gain**, 10·log10 N less what the NF says it costs over
one element's own: 6.02 dB for four equal elements, at every steer angle, with the NF unmoved. With a taper the main
lobe widens and the sidelobes fall, and both the pattern and the closed form lose the taper's coherent loss at the
peak. Change `d_over_lambda` to 1 and the grating lobes appear at ±90°.

Edit a sweep's values, or delete the sweeps and set `theta_in` and `theta_steer` by hand: everything is an ordinary
variable.

## Levels at every node {#levels}

The **Levels** tab and the Levels display follow the chain node by node: node 0 is the input and node k the output of
stage k. At every node:

| Quantity | Budget |
|---|---|
| Signal | Pin + G, per tone of two at the input power |
| Noise floor | 10·log10(k·(Ts + Te)·B·Gn) + 30 dBm, the noise in the bandwidth |
| NF | the cumulative noise figure |
| IM3 | 3·P − 2·OIP3, each third-order product of the two tones, absolute |
| Each blocker | its input level plus every stage's gain at its own frequency: a filter's own response there (the model the Filter block simulates with, its IL included), an S-parameter data stage's file there, a mixer moving it to \|f − Flo\| |
| A canceller's interference | from the canceller's input, where it is stated, and its residual after it |
| Margin to compression | OP1dB − the larger of the signal and the blockers; before anything compresses, the whole chain's IP1dB less the input's |
| SNR | the signal over the noise floor |

The simulated points come from three benches: the **Levels** bench (two tones each at the input power: the signal and
the IM3), the **Blockers** bench (the blockers alone, an isolator after every stage so that each node's voltage is the
wave going forward, not a reflection standing on a filter's stopband) and the **1-Tone** bench (each stage's
cumulative NF, from the noise run's own shares, and the noise floor that NF gives at the node through the budget's
noise gain). In the window they appear once those benches have been simulated beside the `.cchain`; in the display
they are its points, the budget its lines. The displays plot against a variable `nodeix` that each bench sweeps
around a trivial DC solve, which is how one number per node becomes one curve.

## Mixer spurs {#spurs}

A Mixer stage's `Spurs` names a spur table: the m×RF ± n×LO products the mixer makes, each at a level relative to the
wanted 1×1 product. The file is plain text, `#` starting a comment:

```
# a spur table
Prf = -10 dBm      # the RF drive the levels were measured at
Plo = 7 dBm        # the LO drive
m, n, dBc          # an optional header
2, 2, -62
1, 2, -45
3, 0, -55
0, 1, -30
```

`m` and `n` are whole numbers from 0, not both 0, and not 1, 1 (the wanted product, the 0 dBc the others are stated
against). Each row is two products, the sum m·fRF + n·fLO and the difference |m·fRF − n·fLO|, or one when m or n is 0.
The budget reads every product at the mixer's own RF drive P_RF, the signal reaching it:

| Quantity | Budget |
|---|---|
| Frequency | \|m·fRF ± n·fLO\|, fRF the stage's input frequency |
| Level, dBc | the table's, plus (\|m\| − 1)·(P_RF − `Prf`): an m-th order product grows m dB per dB of RF drive, the wanted one 1 |
| At the mixer, dBm | the wanted product's level there plus the dBc |
| At the output, dBm | carried through every later stage at its own frequency, as a [blocker](#levels) is: a filter's own response there, a later mixer moving it |
| In the IF band | within half the bandwidth of the wanted product: no later filter can take it out, and a note names it |
| In later passbands | every later Filter's passband holds it |

The LO drive is taken as the table's; a stage whose `Plo` differs by more than 0.5 dB gets a note. The **Spurs** tab
shows the list as a table and the **spur chart** of the first mixer with a table: every product's output frequency
against the RF frequency, over the stage's RF ± half its IF (five bandwidths at least), with the wanted 1×1 and the
IF band's two edges marked; a product line crossing the band is a spur in band at that RF. In the `chain` verb's
result the list is the `Spur_*` cubes over a labelled `spur` axis, and each mixer's chart the group `<stage>_spurs`.

The spur table is the budget's alone: it is not written onto the Mixer's line, and no simulation makes these products.

## The canceller {#canceller}

A **Canceller** stage subtracts a weighted copy of an interference from the main path: a reference path from the
interference's own source, through an amplitude setting, a phase setting and a delay, into a directional coupler's
isolated port, the main path being the coupler's through arm.

| Parameter | Meaning |
|---|---|
| `Coupling` | The coupler's coupling, dB. The main path loses 10·log10(1 − c) of it. |
| `IL` | The coupler's excess loss, dB. |
| `Pint` | The interference at the canceller's main input, dBm. |
| `Bint` | The interference's bandwidth. |
| `Pref` | The reference input: the interference at its source, dBm. The path's gain follows from it. |
| `NFref` | The reference path's noise figure, dB. Blank: passive, at T0. |
| `AmpErr`, `PhaseErr`, `DelayErr` | The cancellation path's amplitude error (dB), phase error (degrees, an advance) and delay mismatch (the reference path later, seconds: `0.1 ns`). |

**On the wanted signal** it is the through arm, a loss L_t = 10^(`IL`/10)/(1 − c), and the noise the reference path
injects. That path needs a gain G_ref with G_ref·P_ref·c = P_int·(1 − c); its output is at T0·F_ref·G_ref, coupled by
c/(1 − c) against the through arm, so

```
F = L_t + (F_ref·G_ref − 1)·c/(1 − c)
```

A passive path (F_ref·G_ref = 1) adds nothing to the coupler's loss.

**On the interference** the residual is the fraction R the subtraction leaves. With an amplitude ratio
a = 10^(`AmpErr`/20), a phase error φ and a delay mismatch τ, a carrier of bandwidth B and flat spectrum, centred ν from
where the phase was set, leaves the band's average of |1 − a·e^(j(φ − 2πfτ))|²:

```
R = 1 + a² − 2a·cos(φ − 2πντ)·sinc(πBτ),      sinc x = sin x / x,      depth = −10·log10 R
```

33.5 dB at 0.1 dB and 1°; with 1 ns of delay mismatch alone, 40.8 dB over 5 MHz, 28.8 dB over 20 MHz and 22.8 dB over
40 MHz. The window's **Canceller** tab draws the depth against the phase error for five amplitude errors, and against the
bandwidth for four delay mismatches. The levels carry the interference and its residual node by node.

**The Canceller bench** studies it with real signals. Two MOD_Sources, which the [Signal
Designer](signal-designer.html) edits: the wanted signal, an NR 64-QAM carrier and a QPSK one, and the interference,
three NR carriers of 10, 5 and 20 MHz, the first two under the wanted ones. The interference is split: one share leaks
into the main path through a line of 1 ns, the other is the reference path — an Amp for the amplitude, one path of a
2-way Combiner for a flat phase, a line for the delay — into the coupler's isolated port. Its VAR block sets the errors,
`amp_err`, `phase_err` and `delay_err`, and two switches, `canc_on` (the reference path) and `sig_on` (the wanted
signal). Its envelope runs:

- the interference alone, uncancelled: the reference each depth is measured from;
- the depth against each error, swept, the others at their nominal values, at every interference carrier: beside it the
  closed form above at that carrier's bandwidth and offset, so the 20 MHz carrier shows how a delay mismatch costs a
  wider signal more;
- the wanted carriers with and without cancellation, their noise on: EVM, SNR, and each constellation both ways.

Open either source in the Signal Designer to change its modulation (LTE, NR, DBPSK, FSK, CSS and the rest it offers) or
its bandwidth; the bench measures whatever it sends.

## The modulated-signal demo {#demo}

**include a modulated-signal demo**, in Transfer to Schematic's drop-down (or `--demo`, or `"Demo": true` in the
`.cchain`), adds `<chain> Demo`: the chain
demodulated end to end. Each element is fed an NR 64-QAM carrier and, from a second source beside it, a DBPSK carrier
at twice the bandwidth's offset, joined by a 2-way Combiner, each at the input power and noisy at the source
temperature. Each mixer's LO carries a phase-noise mask, which an envelope run plays as a random phase. An envelope run
with `Noise=yes` and `EvmSplit=yes` is swept over the input power in seven steps, from 5 dB of SNR to 5 dB past the
input P1dB. Its display:

- the 64-QAM constellation at the output, received points over the ideal ones, at the middle and the highest power;
- the EVM against the input power, 64-QAM and DBPSK, and beside it the budget's from its SNR, EVM ≈ 1/√SNR, which holds
  where noise dominates;
- the EVM's split into its noise and distortion parts: noise at low power, the LO's phase noise as a floor under the
  noise part, distortion past compression;
- the SNR in the carrier's channel, simulated and the budget's.

## How closely the simulation agrees {#agreement}

Measured on the example's superhet and array, the budget against the simulation of the benches it writes:

| Quantity | Superhet | 4-element array | Why it differs at all |
|---|---|---|---|
| Gain | −1.1×10⁻⁴ dB | −1.1×10⁻⁴ dB | The small-signal drive, 40 dB below IP1dB. An S-parameter bench reads 3×10⁻¹⁰ dB |
| NF, and each stage's | +6.6×10⁻⁵ dB at most | +1.0×10⁻⁴ dB at most | The harmonic-balance noise run's 1 kHz offset from the IF, and its drive |
| IIP3 | +1.8×10⁻⁴ dB | +1.9×10⁻⁴ dB | tanh's fifth-order term, 50 dB below the intercept |
| OIP3, and each stage's gain and OIP3 | 2.6×10⁻⁴ dB at most | 2.6×10⁻⁴ dB at most | as above |
| IP1dB | +0.048 dB | +0.062 dB | The cascaded-P1dB formula is an approximation: the chain compresses a little later |
| SNR | −0.13 dB | −0.27 dB | One noise record's statistics, about ±0.12 dB from seed to seed |

The same array at RF, with no mixer, runs its noise through the S-parameter analysis instead and reads 3×10⁻¹⁰ dB in
gain and 10⁻¹¹ dB in NF. The envelope
SNR is a measurement of one noise record: four seeds of the array read 29.17 to 29.42 dB against 29.37 dB predicted.

The superhet's Levels bench puts the signal on the budget to 2×10⁻⁵ dB at every node and the IM3 to 8×10⁻⁵ dB; its
Blockers bench reads each blocker 0.001 to 0.003 dB below the budget, the blocker's own slight compression at −40 and
−50 dBm into the LNA. The front end's 1-Tone bench reads the canceller's noise, its through arm and the reference path's
coupled noise, on the formula to 10⁻⁶ dB.

The Canceller bench's depth, at each of the three interference carriers and every swept error, is the closed form's to
within 0.64 % of the depth, 0.09 dB at 49.7 dB deep and under 0.12 dB everywhere shallower than 45 dB. With cancellation
the 64-QAM carrier's EVM falls from 840 % to 3.1 % and the QPSK one's from 1036 % to 8.6 %.

The superhet's Demo bench reads the SNR 0.04 dB over the budget at its lowest power, where noise dominates, and the
EVM's noise part 55.4 % against the budget's 1/√SNR of 56.2 %. Higher up, the noise part stops at about 1 % (40 dB of
SNR), for the DBPSK carrier too: that is the LO's phase noise, which the budget does not model. Its mask integrates to
−38.5 dBc over the channel, 1.18 % of EVM, and with the mask removed the SNR follows the budget to 64 dB. The
distortion part is 0.39 % until compression, nearly all of it the NR source's own 0.35 %, and 15.4 % at 5 dB past the
input P1dB.

The dual-conversion receiver's benches, each conversion's against its own budget:

| Quantity | To IF1 | From IF1 | Why it differs at all |
|---|---|---|---|
| Gain | −1.1×10⁻⁴ dB | −1.1×10⁻⁴ dB | the small-signal drive, as above |
| NF, and each stage's | +3.1×10⁻⁵ dB | +9.9×10⁻⁵ dB | as above |
| IP1dB | +0.033 dB | +0.044 dB | the cascaded-P1dB formula |
| Signal and IM3 at every node | 1.1×10⁻⁵ and 2.5×10⁻⁵ dB | 1.3×10⁻⁵ and 3.4×10⁻⁴ dB | |
| Each blocker at every node | 0.0013 to 0.0025 dB under | 8×10⁻⁵ dB; the input +0.0018 dB | the blockers' compression; the second conversion's input has no isolator in front of its roofing filter |
| SNR, envelope | −0.45 dB | +0.016 dB | the first conversion ends at MIX1's output, 7.5 dB over a noise factor of 1.41, so the load's own noise, which the budget leaves out, is 1/7.9 of what reaches it: 0.52 dB |

The two conversions' simulated gains added, and their noise factors cascaded by Friis, are the whole chain's budget to
−2.2×10⁻⁴ dB and +8×10⁻⁵ dB.
The whole chain's 2-Tone bench, four tones at MaxMixOrder 5, reads IIP3 and OIP3 3×10⁻³ dB high and every stage's OIP3
within 5×10⁻³ dB. Each conversion's Demo reads its SNR at the lowest power on its budget, once the load's noise is
counted (−0.48 dB to MIX1's output, +0.08 dB to the end).

The 26 GHz link's receiver, run at the −59.41 dBm its link delivers to each element, reads −1.1×10⁻⁴ dB in gain and
+2.8×10⁻⁴ dB in NF on its 1-Tone bench, +9×10⁻⁴ dB in IIP3 on its 2-Tone bench, and its eight-element Steering and
Combiners benches 10⁻¹⁴ dB. Its Levels bench drives two tones each at that power, 24 dB under the receiver's input
P1dB, and reads the mixer's output 0.013 dB under the budget, its IM3 0.030 dB: the tones' own slight compression.
Its Envelope bench reads the SNR in the 50 MHz NR carrier's channel 0.02 dB under the budget's 43.15 dB. Its link has
no circuit: EIRP, the path and every readout agree with an independent calculation (`testdata/chain/link_reference.py`)
to 10⁻⁹ at five points. Its TX bench reads the output at 10 dB of overdrive 0.44 dB under `Psat`, and at the 8 dB
back-off 0.92 dB under the budget's `Psat − Backoff − Loss`, at 6.3 % EVM and −30.3 dBc ACPR.

The array's Steering bench puts its pattern on the closed-form array factor to 3×10⁻⁹ dB within 3 dB of each peak and
to 10⁻⁶ dB down to −60 dB, and its gain, NF and array gain at each peak on the budget to 10⁻¹⁴ dB. The Combiners bench
reads each variant's gain and NF to 10⁻¹⁴ dB; each variant's intercepts and compression point, transferred on its own,
read as the table above does.

## The .cchain file {#format}

A `.cchain` is JSON. The system inputs are numbers whose names carry their unit; a stage's parameters are text, exactly
as the part's netlist line carries them.

```json
{
  "FormatVersion": 1,
  "FrequencyHz": 2450000000,
  "BandwidthHz": 4500000,
  "InputPowerDbm": -70,
  "TemperatureK": 290,
  "RequiredSnrDb": 10,
  "Stages": [
    { "Name": "LNA", "Part": "Amp", "Parameters": { "Gain": "16", "NF": "1", "IP3": "15", "IP3Ref": "Output" } },
    { "Name": "RFBPF", "Part": "Filter", "Parameters": { "Response": "Butterworth", "F1": "2.35 GHz", "F2": "2.55 GHz", "IL": "1.5" } },
    { "Name": "MIX", "Part": "Mixer", "Parameters": { "ConvGain": "-7", "NF": "7", "IIP3": "10", "Plo": "7", "Flo": "2.1 GHz" } }
  ]
}
```

| Key | Meaning |
|---|---|
| `FormatVersion` | 1, or 2 for a chain that uses a value of the frequency, a budget-only parameter, a `Levels` combiner, a link, a sweep or a readout input. A file from a newer circuitRF is refused, not read in part. |
| `FrequencyHz`, `BandwidthHz`, `InputPowerDbm`, `TemperatureK`, `RequiredSnrDb` | The [system inputs](#inputs). Absent: 2.45 GHz, 1 MHz, −70 dBm, 290 K, 10 dB. |
| `Stages` | In signal order. `Name` follows the instance-name rule (a letter, then letters, digits and `_`). |
| `Part` | `Amp`, `Mixer`, `Atten`, `Filter`, `Switch`, `Circulator`, `Coupler`, `PhaseShifter`, `Limiter`, `Canceller`, `Splitter`, `SnP` or `Combiner`. |
| `Parameters` | The part's parameters by their own names. An absent one takes the part's default (a System block's own placement default); one the part does not list is carried onto the schematic unchanged and not read by the budget. |
| `Blockers` | Optional: `[{"OffsetHz": 150000000, "LevelDbm": -40}, …]`, each an offset from `FrequencyHz` and a level at the input. |
| `Demo` | Optional: `true` to write the [demo bench](#demo) too. |
| `FractionalBandwidth`, `Streams`, `NfAllowanceDb`, `RxBackoffDb` | Optional: the [readouts' inputs](#readouts). Absent: the stated bandwidth, 1, 1 dB, 10 dB. |
| `Link` | Optional: `{"Tx": {"Psat": "…", …}, "Path": {"Distance": "200 m", …}}`, the [link](#link)'s inputs by name, as a stage's parameters are. |
| `Sweeps` | Optional: `[{"Of": "Frequency", "From": 20e9, "To": 40e9, "Points": 41}, …]`, `Of` one of `Frequency`, `TxElements`, `RxElements`. See [Sweeps](#sweeps). |

A chain has at most one Combiner. An `SnP` stage's `File` is a path; a relative one resolves from the workspace the
`.cchain` belongs to, or its own folder when it belongs to none, and so does a [table](#scaling)'s.

## From the command line {#cli}

```text
circuitrf chain Superhet.cchain                      the cascade, as the window shows it
circuitrf chain Superhet.cchain -o budget.npy        the budget as a DataSet: per-stage cubes over a stage axis
circuitrf chain "26 GHz Link.cchain" -o link.npy     the link's numbers as scalars, each sweep a group of its own
circuitrf chain Superhet.cchain --to-schematic       the benches and their displays, beside the .cchain
circuitrf hb "Superhet 2-Tone/schematic/Superhet 2-Tone.csch"
```

`--to-schematic [dir]` writes into another folder, `--name` names the benches, `--demo` adds the demo bench, and an
existing bench is a refusal unless `--replace` is given. `circuitrf check` reads a `.cchain` through the same budget and reports its refusals. Over the MCP
server the verb is `run analysis=chain`.

<p class="small">See also: <a href="system-components.html">System Components</a> ·
<a href="simulations.html#noise">Simulations ▸ Noise</a> ·
<a href="measurements.html">Measurements</a> ·
<a href="data-display.html">Data Display</a>.</p>

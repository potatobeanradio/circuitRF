---
title: Model Data
slug: reference/model-data.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Model Data
lede: The data a Model Composer model is built from — what it needs, how to sample it in another simulator, and the file formats, each with an example to copy.
keywords: Model Composer, data formats, import, MDIF, .mdf, .mdif, multi-bias, .sat, power sweep, P1dB, P3dB, .mat, .npz, .npy, .ds, binary simulation dataset, CSV, Touchstone, simulated tables, design kit, reference kit, DC I-V, Y-parameters, S-parameters, capacitance table, bias grid, array layout, dry run, MATLAB, NumPy, scipy.io.savemat, numpy.savez
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#needs">What a model needs</a></li>
<li><a href="#ranges">Bias ranges and steps</a></li>
<li><a href="#from-simulator">From another simulator</a></li>
<li><a href="#import-formats">File formats</a></li>
<li><a href="#dry-run">Checking a file before importing it</a></li>
<li><a href="#import-checks">What the import checks</a></li>
<li><a href="#pitfalls">Pitfalls in a fit</a></li>
<li><a href="#checklist">Checklist</a></li>
</ol>
</nav>

The [Model Composer](model-composer.html) builds a model from data that can come from a lab bench or from another
simulator. This page is everything about that data: what a model needs, how to produce it, and how to write it so the
import reads it. It is also served to scripts and agents as `circuitrf reference model-data` (the `reference` tool,
`topic=model-data`, over MCP).

## What a model needs {#needs}

| Data | Needed | What it gives the model |
|---|---|---|
| I–V: DC, or a simulator's DC currents; 4 points or more, varying both Vgs and Vds | **Required** | `Id` and `Ig`. With no gate current in the data, `Ig` is zero |
| S, Y or a capacitance table | Optional | `Qg` and `Qd`. None: the charges are constant capacitances you type, or zero. One bias or more: fitted linear charges — constant capacitances, exact at a single bias — with the `Linear` equation; four biases or more allow ANN or Table charges. Across the I–V plane: nonlinear charges |
| S at Vds = 0 V, pinched off and with the gate forward-biased | Optional | The cold-FET network fit |
| Open and short pad dummies | When measured at the probe tips | Removal of the pads |
| Any set at two or more temperatures | Optional | `T` as an input: the model follows the run's `temp`, and self-heating becomes available |
| Pulsed I–V at two or more chuck temperatures, from a quiescent point that dissipates nothing, plus DC I–V at the same biases | Optional | An extracted Rth. Without this data, type Rth |
| S or Y down to the thermal roll-off of `Re Y22` (typically kHz to MHz) | Optional | A fitted τth |
| Pulsed I–V from two or more quiescent drain voltages | Optional | Drain lag |
| Pulsed I–V from two or more quiescent gate voltages | Optional | Gate lag |
| A double pulse | Optional | The clearest trap data |
| Pulsed I–V from one quiescent point | Optional | One trap level, with a warning |
| Pulsed S | Optional | A trap-dependent `Qd` |
| No pulsed data; DC I–V and multi-bias S | Optional | Threshold-shift traps: time constants typed, strengths typed or fitted from the multi-bias S |
| Power sweeps, two-tone sweeps, loadpull | Optional | Validation only |

Trained trap states need pulsed I–V. Without it a model can still have traps: the states shift the threshold of the
trap-free current, with strengths fitted from the difference between the DC and RF conductances in the multi-bias S, or
typed. **DC/RF dispersion** is the simpler alternative, with one linear time constant and no fast capture.

## Bias ranges and steps {#ranges}

| | Measured | Simulated |
|---|---|---|
| Vgs | From about 1 V below pinch-off to forward gate conduction | Wider costs nothing: from 2 V below pinch-off to well into forward conduction |
| Vds | From 0 V to the peak drain swing (about 2.5 × the supply for class AB, more for switching classes), staying inside the safe operating area | The same range, within the source model's valid range |
| High-power corner | Pulsed I–V, where DC would overheat the device | DC, with self-heating off |
| I–V step | 0.1 V in Vgs (0.05 V near threshold); 0.25–0.5 V in Vds below the knee, 1–2 V above it | A uniform 0.05–0.1 V grid |
| S biases | 100 or more: every 0.25–0.5 V in Vgs and 1–2 V in Vds, plus the two cold points | The same bias grid as the I–V |
| Frequencies | 20–50, from 0.1–0.5 GHz to at least three times the operating frequency | One low frequency (1 GHz, say) for an intrinsic table; a span when the data includes parasitics |

The model is continued linearly beyond its data, so cover the whole swing the circuit will make. The charges are
read between a tenth and a half of the top frequency. The default ANNs want a few hundred points or more, and a fit
reports when its data is thin for its network.

## From another simulator {#from-simulator}

A transistor that already has a model in another simulator's design kit can be sampled there and fitted here. This
section is what to run on that side; [AN-04](../app-notes/an04-model-from-a-reference-kit.html) is the same flow
worked through, with the negative network drawn out. One bench per run: the transistor at the size to be modelled, the
bias, and the ports, nothing else.

| Run | Analysis | Sweep | What to write |
|---|---|---|---|
| I–V | DC | Vgs inside Vds, inside temperature when there are several | Vgs, Vds and the gate and drain currents at every point; optionally the core's own voltages (`vgsi`, `vdsi`), which the composer checks against its own |
| Small-signal | S-parameters at every bias of the DC sweep | One low frequency for the charges (a few hundred MHz to 1 GHz) at the intrinsic plane; a span (0.5–40 GHz, say) at the device plane | Y (or S) of the two-port: gate port 1, drain port 2, source grounded |
| Capacitances (optional) | The core's operating-point capacitances, where the simulator reports them | The same bias grid | `cgs`, `cgd`, `cds` and optionally `cm`, or the matrix `C` |
| Temperature | Both sweeps at two or more temperatures | Spanning the junction temperatures the circuit reaches: the ambient plus the heating | A `T` grid axis, or one value per point |
| Pulsed I–V (optional) | Transient: hold the quiescent bias until the trap and thermal states settle, step to the pulse bias, sample the currents at the sample delay | One run per quiescent point | A CSV per quiescent point, stating `Quiescent`, `PulseWidth` and `SampleDelay` |
| Large signal (validation) | Harmonic balance: a power sweep at the operating bias, a two-tone sweep, a loadpull | Drive up into compression | A power or two-tone sweep as a [CSV](#format-large-signal); a loadpull as `.spl`, `.lpcwave`, `.satwave`, `.sat` or `.cst` |

**Settings on that side.** Each of these, missed, gives a model that is right at the operating point and wrong
elsewhere:

- **Self-heating off** (Rth = 0, or the model's thermal switch off) for every fitting run. The composer fits
  isothermal currents at each run's temperature and adds the heating itself; data that already holds it is heated
  twice. Note the kit's Rth and Cth: they are typed on the Thermal step.
- **Traps and dispersion off**, unless they are to be modelled from pulsed transients or as DC/RF dispersion. A DC sweep
  with traps on and a small-signal analysis with them frozen describe two different devices.
- **Stay inside the model's valid range.** A model that clamps its inputs outside it samples as flat data, which the
  fit then reproduces.
- **Sample wide.** From 2 V below pinch-off to well into forward gate conduction, and from 0 V to beyond the peak drain
  swing ([steps](#ranges)). The model is continued linearly past its data.
- **Note the base size.** The sampled device's finger count and unit gate width are `N0` and `W0`
  (`model new --fingers --unit-width`); every instance scales from them.

**The plane.** The composer fits the core inside the extrinsic network. Sample on one side of that network or the
other, and say which with `ReferencePlane`:

| Plane | On that side | Here |
|---|---|---|
| `intrinsic` (preferred) | Record the core's internal node voltages, if the kit exposes them; or put the kit's extrinsic network, every value negated and read from the core outwards, between each port and the device | No network is fitted: the points lie exactly on the swept grid, and the kit's network values are typed and locked |
| `device` | Sample at the device's terminals, as it is | A six-pin network holding the kit's values, locked; the composer removes it. With the values unknown, it fits them, which needs S over a span and the two cold biases (`Vds = 0`, pinched off and forward-biased) |

The negated network is exact in DC and small-signal analyses only; the large-signal runs use the device as it is. At DC
only its resistances matter: the `−R` cancels the kit's own drop, so the core sees the port's voltage. A value that
depends on temperature is negated at each temperature run.

**The order of work.** Write the files, check each one with [a dry run](#dry-run) until it reads as intended with no
warnings, then build the model:

```
circuitrf model import kit.cmc kit_tables.npz --as SimulatedTables --dry-run
circuitrf model new kit.cmc --kind active --network gan-two-shell --fingers 4 --unit-width "125 um"
circuitrf model import kit.cmc kit_tables.npz --as SimulatedTables --condition ReferencePlane=intrinsic
circuitrf model fit kit.cmc --step all
circuitrf model validate kit.cmc
circuitrf model export kit.cmc -o kit.cmodel
```

Over MCP these are the `model` tool's nouns, with `dryRun=true` on `import`.

## File formats {#import-formats}

Each kind of data has the formats it is usually written in. The examples below are short but complete: each can be
copied, extended with more rows or arrays, and imported as shown. The
[example workspace](model-composer.html#example)'s `synthetic-gan` folder holds full-size files in the first two formats.

| Data | Format | Kinds |
|---|---|---|
| I–V from a source-measure unit, a pulsed I–V system or a simulator's DC sweep | [CSV or TSV](#format-csv), one row per bias | `DcIv`, `PulsedIv` |
| S-parameters from a network analyser, or a simulator's S at each bias | [A folder of Touchstone files](#format-touchstone), one per bias | `SParams`, `PulsedSParams` |
| Many biases in one text file: S-parameter blocks, DC sweep blocks, or both | [MDIF](#format-mdif) (`.mdf`, `.mdif`) | `SParams`, `PulsedSParams` from its network blocks; `DcIv`, `PulsedIv` from its DC blocks |
| A simulator's tables: currents with Y, S or capacitances, over a bias grid | [Named arrays](#format-arrays): `.mat`, `.npz`, a [binary simulation dataset](#format-ds) (`.ds`) or circuitRF's `.npy` | `SimulatedTables` (also `DcIv`) |
| Power sweeps and two-tone sweeps | [CSV](#format-large-signal) | `LargeSignal` |
| Loadpull | `.spl`, `.lpcwave`, `.satwave`, `.sat` or `.cst`; a file of one load (a `.satwave`, a [`.sat` power sweep](#format-sat), or a `.cst` with one block) is also a power sweep, its source and load, frequency and bias read from the file | `LargeSignal` |

Currents are positive **into** the terminal, in every format. Gate is port 1 and drain port 2, with the source
grounded.

### I–V as CSV {#format-csv}

One row per bias point, in any order. Any common delimiter works (comma, tab, semicolon, spaces), and lines starting
`#`, `!` or `%` are skipped. Columns are found by their header names; the map says which is which and what unit its
numbers are in. This is the start of `synthetic-gan/dc/dc_25C.csv`, with the rows at Vgs = 0 V:

```
Vgs,Vds,Ig,Id
0,0,0,0
0,0.5,-1.97642744E-12,0.01990036447
0,1,-1.997927465E-12,0.03276733857
0,2,-1.999158983E-12,0.03755021927
0,5,-1.999400699E-12,0.03934713576
0,10,-1.999692969E-12,0.04289384235
```

```
circuitrf model import fet.cmc dc_25C.csv --as DcIv --map Vgs=vgs:V --map Vds=vds:V --map Ig=ig:A --map Id=id:A --condition AmbientC=25 --condition ReferencePlane=device
```

The same data written by an instrument with its units in the header and a different delimiter reads with a different
map. A cell that carries its own unit (`12 mA`) uses it, whatever the column's unit:

```
# Vgs (V)	Vds (V)	Ig (mA)	Id (mA)
Vgs	Vds	Ig	Id
0	0.5	-1.98e-9	19.90
0	1	-2.00e-9	32.77
```

with `--map Vgs=vgs:V --map Vds=vds:V --map Ig=ig:mA --map Id=id:mA`. A `T` column (°C) gives each row its own
temperature; without one, `AmbientC` gives the whole file one. The intrinsic voltages a simulator reports can come in
`vgsi` and `vdsi` columns. **Pulsed I–V** is the same table, one file per quiescent point: `pulsed_q20_25C.csv` beside
`pulsed_q0_25C.csv`, each imported with its own `Quiescent`, `PulseWidth` and `SampleDelay`.

### S-parameters as Touchstone files {#format-touchstone}

One `.s2p` per bias point, all in one folder and all on the same frequencies, in RI, MA or DB. The bias is read from
each file's name by a pattern. This is part of `synthetic-gan/s_25C`:

```
s_25C/
  Vgs-0.4_Vds0.5_Id12.969913.s2p
  Vgs-0.4_Vds1_Id17.993038.s2p
  Vgs-0.4_Vds10_Id21.844400.s2p
  Vgs-0.8_Vds0.5_Id4.648155.s2p
  …
```

```
circuitrf model import fet.cmc s_25C --as SParams --pattern "Vgs{vgs}_Vds{vds}_Id{id:mA}" --condition AmbientC=25 --condition ReferencePlane=device
```

The fields are `{vgs}`, `{vds}`, `{T}`, `{id}` and `{ig}`, each with an optional unit (`{id:mA}`); the currents and
`{T}` are optional. When the bias is in the
comment lines instead, the pattern reads those (`--pattern-source comment`); a space in the pattern matches any run of
spaces:

```
! Vgs = -0.4 V   Vds = 10 V   Id = 21.84 mA
# Hz S RI R 50
500000000 0.98989 -0.12987 -1.02909 0.10819 0.00118 0.01397 0.02200 -0.01676
1000000000 0.96024 -0.25528 -1.00438 0.21265 0.00466 0.02741 0.01889 -0.03307
```

with `--pattern "Vgs = {vgs} V Vds = {vds} V Id = {id:mA} mA" --pattern-source comment`. The cold-FET points are files
like any other, at `Vds = 0`.

### Many biases in one MDIF file {#format-mdif}

An MDIF file holds every bias in one text file. `VAR` lines set the bias for the blocks after them; a block opens with
`BEGIN <kind>` and closes with `END` (any case; a new `VAR` line or the end of the file also closes one). A `%` line
names the columns, each with an optional type, `(real)`, `(int)` or `(string)`; a string is text, never a number.
Comment lines start with `!`. A network block (`ACDATA`) carries a Touchstone option line, and its columns are the
frequency and the two parts of each S element in the option line's form (`MA`, `RI` or `DB`):

```
!S2P data
VAR VGS = -0.4
VAR VDS = 3
!IDS= 12.3 mA; IGS= -0.001 mA
BEGIN ACDATA
# GHZ S MA R 50
% F n11x n11y n21x n21y n12x n12y n22x n22y
1	0.981	-12.5	4.10	168.2	0.012	81.0	0.612	-6.4
2	0.962	-24.8	3.95	156.9	0.023	72.4	0.598	-12.1
END
```

A DC block holds swept voltages and currents, one row each, with the stepped bias in its `VAR` line:

```
VAR vd(real)=3
Begin dciv
%vg(real) id(real) ig(real)
-1.0	1.2E-06	-3.4E-08
-0.5	2.1E-02	-1.0E-08
End
```

```
circuitrf model import fet.cmc fet.mdf --as SParams --condition ReferencePlane=device
circuitrf model import fet.cmc fet_iv.mdf --as DcIv --condition AmbientC=25
```

Each network block is one bias point and each DC row is one. A quantity is read from the row's column first, then
the block's variables, then a `name = value unit` its comments state — so a measured current written in a comment is
kept. Without a map, `vgs` is found as `VGS`/`VG`, `vds` as `VDS`/`VD`, `id` as `ID`/`IDS` and `ig` as `IG`/`IGS`
(any case) — and a diode's `VA`, `VC` and `IA` as `vgs`, `vds` and `id`; in a set measured
[common gate](model-composer.html#common-gate), `VSG`, `VDG` and `IS`/`ISG`, with `IDG` as the drain current — and the
import says which it took; `--map VGATE=vgs` names any other. Voltages and currents in columns
and variables are in volts and amps unless the map gives a unit (`--map vg=vgs:mV`); a comment's value carries its own.
A block named after the device rather than its kind is network data when its columns say so: a frequency, then one
complex column per S element, each two numbers, real then imaginary
(`% freq(real) S[1,1](complex) S[1,2](complex) S[2,1](complex) S[2,2](complex)`). With no option line its
frequency is in hertz and its reference 50 Ω, and the import's notes say how it was read.
A set reads the blocks of its kind; every other block, and every block that is neither network data nor DC data
(`DCIV`, `DCDATA`, `DC`), is listed in the import's notes as not read. A network block reads to exactly the
matrices the same numbers give in a Touchstone file. The Data Display opens an MDIF file too: `S` over the biases,
and each DC column in the group `DC`.

### Simulated tables as named arrays {#format-arrays}

A simulator's tables are a few arrays over a bias grid. Write them as a MATLAB `.mat` (version 5, 7 or 7.3, from
MATLAB, `scipy.io.savemat` or h5py) or as a NumPy `.npz` (`numpy.savez`). The names are yours: the map says which
array is which quantity. A simulator that saves its results as a
[binary simulation dataset](#format-ds) (`.ds`) needs no conversion: the file imports as it is.

| Quantity | Holds | Unit | Shape |
|---|---|---|---|
| `vgs`, `vds` | The bias | V | One value per point, or one per grid axis |
| `id`, `ig` | The currents, positive into the terminal | A | One value per point |
| `T` | The temperature | °C | One value per point, one per grid axis, or a single value |
| `vgsi`, `vdsi` | The core's own voltages, when the simulator reports them; checked against the composer's | V | One value per point |
| `freq` | The frequencies of Y or S | Hz | One per frequency |
| `Y` or `S` | The two-port table | S, or none | `[points…, freq, 2, 2]` |
| `Y11` … `Y22`, or `S11` … `S22` | The same table as four arrays, all four together | S, or none | `[points…, freq]` |
| `C` | The capacitance matrix, `Cij = ∂Qi/∂vj` (so `C12 = −Cgd`) | F | `[points…, 2, 2]` |
| `cgs`, `cgd`, `cds`, and optionally `cm` | The circuit set, instead of `C` | F | One value per point |

"Points…" is either one axis with a value per point, or the grid's own axes. A single-bias table has no point axis, and
a table at one frequency needs no frequency axis (state `FrequencyHz` instead of mapping `freq`).

**An example.** A Vgs × Vds grid of 41 × 17 points at one temperature, with Y at 1 GHz, written from Python:

```python
import numpy as np
vgs = np.linspace(-4, 1, 41)                     # (41,)  V
vds = np.linspace(0, 40, 17)                     # (17,)  V
# id, ig: (41, 17) in A, one value per vgs × vds; freq: (1,) in Hz; Y: (41, 17, 1, 2, 2) complex, in S
np.savez("tables.npz", vgs=vgs, vds=vds, id=id, ig=ig, freq=freq, Y=Y)
# or, the same arrays as a .mat:
import scipy.io as sio
sio.savemat("tables.mat", {"vgs": vgs, "vds": vds, "id": id, "ig": ig, "freq": freq, "Y": Y})
```

or from MATLAB, which keeps the 2 × 2 matrix first:

```
% Y(i, j, f, g, d): (2, 2, 1, 41, 17) complex
save('tables.mat', 'vgs', 'vds', 'id', 'ig', 'freq', 'Y')
```

The importer lists what the file holds before anything is mapped — the right side of its window, and the arrays
named in a refusal — so the file can be checked against the table above:

```
freq   1
id     41 × 17
ig     41 × 17
vds    17
vgs    41
Y      41 × 17 × 1 × 2 × 2   complex
```

```
circuitrf model import fet.cmc tables.npz --as SimulatedTables --condition ReferencePlane=intrinsic --condition AmbientC=25
```

With no `--map`, the map is taken from the array names, and printed: `map from the array names: vgs=vgs, vds=vds,
ig=ig, id=id, freq=freq, Y=Y.` The importer's window fills its map field the same way. Any of the usual spellings are recognised — `Vg`,
`VGS`, `v_gs` and `Vgate` for `vgs`, `Ids` and `I_D` for `id`, `f` and `frequency` for `freq`, `Temp` for `T` — and a
unit suffix gives the array its unit: `Ids_mA`, `freq_GHz`, `T_K`. Two arrays that both look like one quantity are left
for you to map. A map written out says the same thing explicitly:

```
--map vgs=vgs --map vds=vds --map id=id --map ig=ig --map freq=freq --map Y=Y
```

**Units.** Arrays are read in SI (°C for `T`) unless the map gives a unit: `--map f=freq:GHz`, `--map Ids=id:mA`,
`--map Tj=T:K` (kelvin is converted to °C). The window's map takes the same `name=quantity:unit`.

**More than one temperature.** Add `T` as a third grid axis, and give every per-point array that axis too. With
`T = [25, 85, 125]`, `id` is `(41, 17, 3)` and `Y` is `(41, 17, 3, 1, 2, 2)`. One value per point works as well:
`vgs`, `vds`, `T`, `id` and `ig` all of length 41 × 17 × 3 = 2,091, and `Y` shaped `(2091, 1, 2, 2)`.

**Capacitances.** A table of the core's capacitances is read at `ReferencePlane=intrinsic` only. On its own it feeds
the charges at every point, with nothing to fit the network, `Gm`, `Gds`, dispersion or τth to. Beside Y or S, Y feeds
the charges and the table is checked against it: `max |ΔC| 0.02 % between its capacitance table and Im Y/ω`.

**The layout is worked out from the shapes.** The order of the axes need not match the table above; the importer reads
whichever order fits:

- The grid's axes in any order: `id` written `(17, 41)`, vds first, reads the same as `(41, 17)`.
- The table's axes in any order, with `i` before `j`: MATLAB's `Y(i, j, f, g, d)`, the 2 × 2 first, reads as written.
- Per-point arrays flattened, with Vgs varying slowest, then Vds, then T, as `numpy.ravel` and `meshgrid(…,
  indexing="ij")` give them; or two-dimensional bias arrays from a `meshgrid`, whichever way round.
- A frequency array written once per point, `(697, 1)` or `(41, 17, 1)`, reduced to its distinct values.
- Axes of length 1 ignored: `(41, 1)` is 41 values.

When the reading is not the documented layout, the import says how it read each array. The MATLAB file above gives
`'Y' (2 × 2 × 41 × 17) read as [i, j, vgs, vds]`: the shape without its length-1 frequency axis, then what each axis
was read as. When two axes have the same length (a 17 × 17 grid, or
two frequencies) more than one order fits; the import reads the most likely one and adds `another order of its axes fits
too — check the plots`. When no order fits, it refuses, listing every mapped array's shape and the shapes it needed.

**Not read.** A cell array, text or an object in a `.mat` is listed with the reason and otherwise ignored, so labels and
settings can stay in the file. A struct's fields are mapped as `s.field`. A plain `.npy` from `numpy.save` holds one
unnamed array and is refused; save the arrays together with `numpy.savez`. A `.npy` that circuitRF wrote, with its
own named arrays, is read like a `.mat`. Touchstone files and a CSV, which most simulators can also write, work too.

### Simulated tables as a binary simulation dataset {#format-ds}

A binary simulation dataset (`.ds`) holds one block per analysis, each a nested sweep. The importer reads it as named
arrays, like a `.mat`, and names each one `Group.Variable`: the group is the analysis's name (`DC1`, `SP1`), and
every swept variable is an array of its values (`SP1.Vgs`) beside every result over the block's grid. A complete
family of elements `S[1,1]` … `S[2,2]` reads as one array `SP1.S` with the two port axes last, so it maps as `S`; a
family written as `S11` … `S22` maps element by element. Text variables, such as port names, are listed with the
reason and ignored. A DC sweep and an S-parameter sweep at the same biases, Vgs inside Vds, list as

```
DC1.VD.i   17 × 41
DC1.Vds    17
DC1.VG.i   17 × 41
DC1.Vgs    41
SP1.freq   1
SP1.S      17 × 41 × 1 × 2 × 2   complex
SP1.Vds    17
SP1.Vgs    41
```

Both blocks sweep the same Vgs and Vds, so their arrays combine into one data set: the bias from either block, the
currents from `DC1` and S from `SP1`. With `Vgs` and `Vds` in both blocks, and the currents named after their
sources, the names alone do not give the map; write it out:

```
circuitrf model import fet.cmc sweep.ds --as SimulatedTables --map DC1.Vgs=vgs --map DC1.Vds=vds --map -DC1.VD.i=id --map -DC1.VG.i=ig --map SP1.freq=freq --map SP1.S=S --condition ReferencePlane=intrinsic --condition AmbientC=25
```

**A leading `-` reads an array negated.** A voltage source's current is usually recorded flowing into the source,
which is out of the device, so the bias sources' currents (`VD.i`, `VG.i`) come out with the wrong sign. `-DC1.VD.i=id`
reads the drain current as positive into the drain. Mapped without the `-`, the import flags it and names the
spelling: `To read it negated, map it as -DC1.VD.i=id.` The window's map takes the same spelling.

**Only a full grid is read.** Every outer point must sweep the same inner values. A sweep whose inner points change
from one outer point to the next is refused, naming the variable. That includes transient runs with different time
points: the Data Display puts those on one axis, but a fit needs the values the file stores.

### Large-signal sweeps as CSV {#format-large-signal}

One row per input power. The quantities are `pin`, `pout`, `im3` and `im5` in dBm, `gain` in dB, `pae` and `de` in %,
and the DC currents `id` and `ig` in any unit; `pin` is required. The conditions say what was measured: the
measurement, the frequency, the bias and the terminations.

```
Pin,Pout,Gain,PAE,Id
-5,9.21,14.21,1.8,0.0482
0,14.18,14.18,5.6,0.0511
5,19.02,14.02,16.4,0.0613
10,23.31,13.31,36.9,0.0905
15,25.88,10.88,52.7,0.1287
```

```
circuitrf model import fet.cmc psweep.csv --as LargeSignal --map Pin=pin:dBm --map Pout=pout:dBm --map Gain=gain:dB --map PAE=pae:% --map Id=id:A --condition LargeSignal.Measurement=PowerSweep --condition LargeSignal.FrequencyHz=2e9 --condition LargeSignal.Vgs=-0.6 --condition LargeSignal.Vds=6 --condition LargeSignal.LoadZ=18,12
```

A two-tone sweep is the same with `--condition LargeSignal.Measurement=TwoTone`, `LargeSignal.SpacingHz` and the
`im3`/`im5` columns.

### A power sweep at one load, as a `.sat` file {#format-sat}

A `.sat` file is one load's drive sweep. Its `!` header states the frequency, the reference impedances, the source
and load terminations at the fundamental and at each harmonic (`F0`, `F1`, …, with the frequency each one is at),
and the reference plane. A `! TITLES:` line names the columns:

```
! Frequency: 10 GHz
! Char.Impedances = Source: 50 + 0j Ohm   Load: 50 + 0j Ohm
! Load Frequencies = F0: 10 GHz   F1: 20 GHz
! Load Impedances (Polar) = F0: 0.500<40.0(deg)  F1: 0.600<-170.0(deg)
! Source Frequencies = F0: 10 GHz   F1: 20 GHz
! Source Impedances (Polar) = F0: 0.650<60.0(deg)  F1: 0.700<-100.0(deg)
! Reference Plane = DUT
! TITLES:  V1[V]  V2[V]  I1[uA]  I2[mA]  Pin[dBm]  Pout[dBm]  Gain[dB]  PAEff[%]  Psource[dBm]  OutEff[%]
  -0.40  3.50  -0.85  4.6  -15.0  -3.0  12.0  2.6  -33.0  2.8
```

```
circuitrf model import fet.cmc sweep.sat --as LargeSignal --condition LargeSignal.Measurement=PowerSweep
```

`Pin` is the drive at the device's plane and is the sweep's input power (`Psource`, the generator's setting, is not);
`Gain` is `Pout − Pin`. `V1`/`I1` are the gate bias and current and `V2`/`I2` the drain's. The terminations above the
fundamental are the ones the validation simulates, source and load both, so a harmonic load that is not 50 Ω is
reproduced. The reference plane is kept with the data. A folder of `.sat` files is a set of loads.

Pout at compression is read from the sweep's **peak** gain, not its first: a class-AB bias expands before it
compresses. P1dB and P3dB are interpolated between the two drives either side, and a sweep that never compresses
that far has none — it is never extrapolated.

**Terminations at the probe tips.** When a sweep's terminations are stated at the probe tips, with a short feed line
between each probe and the device, set the set's `ReferencePlane` to `probe` and give the document `Pads` of kind
`TwoPorts`: a 2-port Touchstone file per side, port 1 at the probe. Validation then puts the model between the two pads
and reads the output power at the load. Only `TwoPorts` pads go into a large-signal bench; with other pads the item
says they were not used. The pads stale no fit unless a set the fits read is measured before them.

**Bias by quiescent current.** `--condition LargeSignal.IdQuiescent=0.03` states the drain current with no drive, in
amps. Validation then biases the model at the gate voltage that draws that current at the stated `Vds`, and reports
that voltage beside the stated one. Use it when the sweep comes from a different wafer than the DC and S data: the same
quiescent current then sits at a different gate voltage.

**A sweep at the device's optimum load.** `--condition LargeSignal.Optimum=MaxPower` (or `MaxEfficiency`) says the
sweep's load is the measured device's maximum-power (or maximum-efficiency) load at its bias and frequency. The Model
Validation Report then load-pulls the model around that load at the same conditions, finds the model's own optimum, and
reports the two loads side by side with the VSWR between them.

## Checking a file before importing it {#dry-run}

`model import --dry-run` reads the sources exactly as an import would and writes nothing: no data set is added, no
cache is touched, and the `.cmc` need not exist yet. It prints what the first file holds, the map it used (given, or
taken from the array names), what the import would read, how it read any array not in the documented layout, every
warning the import would add, and how many points the data checks flag (a current plateau, an oscillating point). A file
that would be refused is refused the same way, with the same sentence. A text source shows its first lines instead of
its arrays.

```
$ circuitrf model import kit.cmc kit_tables.mat --as SimulatedTables --dry-run
map from the array names: Vg=vgs, Vd=vds, Ids_mA=id:mA, freq_GHz=freq:GHz, Y=Y.
arrays in kit_tables.mat: freq_GHz (1 × 1), Ids_mA (41 × 17), Vd (1 × 17), Vg (1 × 41), Y (2 × 2 × 1 × 41 × 17, complex).
not read: labels — it is a cell array; only numeric arrays and structs of them are read.
kit_tables: SimulatedTables, 697 point(s), Vgs -4 to 1 V, Vds 0 to 40 V, 1 to 1 GHz in 1 frequencies.
kit_tables: 'Y' (2 × 2 × 41 × 17) read as [i, j, vgs, vds].
nothing written (dry run).
```

Over MCP, `model noun=import dryRun=true`; `--json` gives the same lines as items. Exit 0 when it would import, 1 when it
would be refused.

## What the import checks {#import-checks}

Some mistakes still give a file that imports. The import reads the data as written and adds one warning for each of
these, in the window's warnings and on the `model import` output:

| Warning | Likely cause |
|---|---|
| `Id < 0 at … points with Vds > 0` | The drain current was recorded flowing out of the terminal |
| `\|S12\| > \|S21\| at … conducting biases` | The ports are swapped, or the table is transposed: gate must be port 1 |
| `the frequencies run 1 to 10 Hz` | The frequency array is in GHz: give it its unit, `freq:GHz` |
| `Id reaches … A` | The currents are in mA: `id:mA` |
| `T runs 298 to 398 °C` | The temperatures are in kelvin: `T:K` |
| `\|S11\| never exceeds …` | A Y table was mapped as S |
| `C12 > 0 at … points` | The circuit set (`cgd`) was written as the matrix `C` |

If your tool writes the right data in a layout none of these read, send a sample: the importer is extended to read
what tools actually write.

## Pitfalls in a fit {#pitfalls}

Each of these gives a model that exports and simulates, and is wrong somewhere the fit's own error does not show. Check
for them before trusting a fit, and before publishing a model in a process kit.

**The extrinsic network**

- **S data with no cold points (Vds = 0) cannot place Rs, Rd and Ls.** The network fit then leaves them at their lower
  bound, usually zero, and gives the drain pad capacitance `Cpd` the device's whole pinched-off output capacitance.
  After `model deembed`, look for network values sitting on a bound; `model explain` lists them.
- **A negative intrinsic Cgs, Cgd or Cds means the extrinsic network is wrong.** No device has one, and the charge
  fit should not be asked to follow it: fix the network, then refit the currents and the charges.
  - The network fit holds all three at or above zero at every measured bias except where the channel conducts as a
    resistor (gds above gm, as at Vds near 0 with the channel on). No capacitance is measured there: the channel is a
    distributed RC line, and a few pH moves Cds by hundreds of fF (about ΔL·gds²). A negative one there is no
    evidence against the network.
  - What it cannot fix it reports: "the de-embedded Cds is negative at n of the m bias(es) where the channel is not
    a resistor".
  - `model deembed` checks any network, fitted or typed, by the same rule: per data set, which of Cgs, Cgd and Cds is
    negative, and the worst bias of each. Run it after every network change, and before the current and charge fits.
  - The charge fit holds the model's Cgs, Cgd and Cds at or above zero at the measured biases and on a grid between
    them, and says so in its report. Where the channel conducts as a resistor, its `Qd` holds the measured Cds between
    zero and the largest Cds measured where the channel does not conduct.
- **A negative transconductance delay means a series inductance is too large, most often `Ld`.** The delay is
  τ = −Cm/Gm of the de-embedded intrinsic Y, with Cm = C21 − C12. No device answers before it is driven, so in
  saturation it is zero or positive. A network that asks the de-embedded capacitances to be flat in frequency can
  cancel the core's real delay with extra inductance and still fit S well. The network fit reports where the delay
  is negative at the saturated biases, and with `NonNegativeDelay` holds it at or above zero there. Compare the fit
  with and without it.
  Near the knee the delay reads slightly negative through any network; that is no evidence against it.
- **A pinch-off core with no Cds moves the device's Cds into `Cpd`.** Every FET has one. `PinchOffCds`, on by default,
  lets the cold core carry it; with it off, compare `Cpd` with what the drain pad and the fingers' interconnect can
  hold.
  - A network the fit could only keep physical by moving a value onto a bound, such as Ls at its maximum or Cpd at
    zero, is no answer either: the data does not fix the network, so supply the values (below).

  Two signatures of a negative Cds:
  - Near zero when pinched off and several fF negative when the channel conducts, with the most negative point near
    the peak of gm: a missing source inductance, about −Ls·gm·gds.
  - Hundreds of fF to pF negative at Vds = 0 with the channel on: a missing series inductance, about −ΔL·gds².
- **Read Ls from the input resistance.** With the gate's own resistance, Re(Zin) ≈ Rg + Rs + gm·Ls/Cgs, so it rises
  with the drain current by about ωT·Ls. Measured Re(Zin) that stays flat from pinch-off to full current says Ls is a
  few pH at most; a network with tens of pH there makes the model's input resistance climb with bias and its S11 resonate
  at the top of the band. A free fit without cold points can move Ls the wrong way: set it from this, lock it, and fit
  the rest.
- **Bound the pad capacitances from a de-embedding scan.** A network fit can trade the pads against the inductances:
  pads too large, with Ls and Lg too large to make up for them, fit the low band and leave an S11 error that grows with
  frequency and with drain current. Run `model deembed` over a small grid of `Cpg` and `Cpd`, with Ls at a few pH: the
  largest values that leave no negative Cgs or Cds are the ceilings. Give the network fit those as the pads' upper
  bounds, free the inductances and Rg, and fit again.
- **A network change moves every step after it.** The current and charge fits read the data at the intrinsic plane, so
  refit both, and export, after any change to the network. Validate the model against the document it was exported
  from: the report's Charge and C–V sections de-embed with the document's network, and say so when the model's is
  another.
- **A network with every value locked keeps its fit when data is added.** It reads nothing from the data, so adding a
  family's other temperatures or sizes leaves it current. With one value free, the added data stales it and it must be
  fitted again.
- **Test the network with the raw data.** Compare Im(Y22 + Y12)/ω before de-embedding with the intrinsic Cds:
  - When the raw value is flat over bias but the intrinsic one falls as gm rises, the network put that change there.
  - A right network gives an intrinsic Cds that is positive and flat over frequency across the charges' band.
  - The intrinsic gm at RF should be at least the DC gm with Rs removed; an intrinsic gm equal to the extrinsic DC gm
    means Rs is zero.
- **Without cold points, take Rs and Rd from elsewhere and lock them**: DC end resistance, a TLM, or the same
  values as a measured size. Give Ls a lower bound above zero.
  - When the same device was measured at lower frequency with Vds = 0 points, fit the network in that document, then
    copy its values into the high-frequency document with every variable locked. Run `model deembed` on the
    high-frequency one to confirm its Cgs, Cgd and Cds stay positive.
- **A fit that keeps the capacitances positive only by putting a value on a bound** is not a network either. Ls at its
  maximum, Cpd at zero or Rs at tens of ohms mean the data cannot place the network. Exclude no data to get around it:
  supply the values.
- **Excluding points** (a data set's `Exclusions` in the `.cmc`, by point id) leaves them out of every fit, the
  network's included. Use it for data that is bad, not for data that disagrees with a network. A bias where the channel
  conducts as a resistor needs no exclusion: the network fit and `model deembed` already leave it out of the
  capacitance check.

**The charges**

- **S measured on a few Vds lines leaves the network free between them.** The charge fit holds the capacitances to
  an interpolant of the data at grid points between the measured biases. Even so, read the C–V plots against Vds in
  the report, `Cm` included: a curve that swings between two measured voltages is the fit, not the device. Measuring S
  at five or more drain voltages removes the question.
- **A low C21 or C22 error is not proof of a good Qd.** When the measured C21 and C22 are not the two derivatives
  of one charge, a network can match both on the measured lines by swinging between them. The honest measure is the
  report's Charge section, the model against the line integral of the data.
- **An ANN charge depends on its seed.** Fit with two or three seeds (`model fit --step charge --seed n`) and keep
  the one the report's Charge and C–V sections favour, not the one with the lowest training error.

**The currents at RF**

- **An isothermal model fitted to self-heated DC has a negative output conductance at high power.** The DC output
  curves fall with Vds where the device heats; the model copies the slope, and at the bottom of the band its |S22|
  comes out above 1 at those biases while the measured one stays inside the chart. The RF data also shows gm below
  the DC gm at low current and above it at high current. Fit the RF current (`Steps.Current.Settings.Dispersion`,
  with `Extrapolation` `Tangent`): `IdRF` follows the S data's own gm and gds. Then check that the report's power
  sweeps and PA classes still converge. A self-heating model (the Thermal step) is the other cure, and needs pulsed
  I–V or a known Rth.
- **`IdRF` can absorb a network error.** Fitted to S data reaching far above the band the network was fitted in, it
  lowers the RF transconductance to stand in for a missing inductance or resistance: the S error falls, and the
  small-signal gain of the measured power sweeps falls by a decibel or two below the data. Where a power sweep was
  measured, trust it over the S fit, and fit `IdRF` only when the sweeps agree.
- **Read the PA classes' efficiency after fitting `IdRF`.** The drain's average current under drive is `IdDC`'s and its
  RF current `IdRF`'s; where the swing leaves the data's domain the two extrapolate apart, and a drain efficiency near
  zero, negative or above 100 % at a positive gain is that, not a design.
- **A fitted gm can dip below zero at the top of a gate sweep** where the measured gm only falls toward zero. The
  current fit says so: "Id's gm is negative at the top of n of the data's m drain-voltage lines". Under `Local`
  extrapolation the drain current keeps falling beyond the data and can reverse, which gives a DC solve a second
  operating point. It shows as a few DC points far off at forward gate bias, and S far off at every size, while every
  other point agrees. Set `Extrapolation` to `Tangent`, which continues a drain current with a negative gm flat. The
  same holds for gds: at the Vds = 0 edge, a negative fitted gds continued below zero makes the channel deliver power,
  and where self-heating bends the curves down at high Vds it reverses the current further out. Tangent continues
  both flat.
- **The S and DC measurements can disagree in threshold** by tens of millivolts, which near pinch-off is a factor of
  two in current. Validation biases each S point at the drain current its file recorded (`SBiasAt` `Current`, the
  default) and reports how far it moved Vgs. A move of more than a few tens of millivolts is the data, not the model.

**Families of sizes**

- **A rule chosen by cost alone can scale the wrong way.** `model scale` and the network fit over several sizes pick
  each value's rule by how well it fits the measured sizes. A resistance that sits on its lower bound at the base has
  no say in the cost, and its rule can come out one no geometry explains: a drain resistance `perFinger` grows with
  the finger count and can give a large device half its measured linear current. State the resistances' rules —
  `Rs` and `Rd` `perPeripheryInverse`, `Rg` `perWidthPerFingerInverse` — in `Network.Fit.StatedRules`, and let the
  fit choose only the pad capacitances and the inductances. A family whose DC misses grow with the finger count at a
  fixed width has a resistance rule wrong.
- **Hold the delay positive on one size before a family.** `NonNegativeDelay` across a family asks one scaled
  network to keep the delay positive at every size. Where it cannot, the hold outweighs the data and every size's S
  error grows. Fit the family without it, and read the negative-delay lines in the report as a measure of the
  network, not as a failure to force away.
- **Narrow fingers carry more current per drawn width than wide ones.** At one bias, divide each size's measured
  current by N·W: when it falls as W grows (by several per cent from the narrowest finger to the widest), the fingers
  conduct beyond their drawn width. State `BasePeriphery.WidthOffset` (ΔW); the current fit of a document with
  several sizes reports the ΔW its sizes follow. Read it at moderate power: the largest sizes' self-heating lowers
  their current too, and an offset read at full power comes out too large.
- **One charge core scaled by periphery has to suit every size.** A charge fitted at the base size alone and scaled
  carries any error in the network's size rules into every other size: check the S validation size by size, not only at
  the base. When fitting the charges on all sizes at once improves the small sizes and worsens the large ones, the
  charges are not the problem: a network rule is. Input capacitance too large at the small sizes and too small at the
  large ones points at the gate pad's rule. Compare each value's rule with the values that one-size fits give across the
  family.
- **The largest sizes heat most.** At the same power per millimetre a larger device runs hotter, so an isothermal
  model fitted at a small base size over-predicts the largest sizes' current at high drain voltage. Choose a base
  size in the middle of the family, or give the model self-heating.

**Switches and common-gate data**

- **A knee that will not fit, or a dip between measured lines, can come from a few noisy gate currents.** In a
  common-gate file the gate current is −(Is + Id), the small difference of two large measured currents. At a few
  milliamps two instruments can disagree by 1–3 %. Behind a gate-bias resistor of kilohms, tens of microamps of that
  disagreement read as a gate current move the point's intrinsic Vgs by tenths of a volt to over a volt. One such point
  can sit beside the knee with the current of a pinched-off bias. Without `ConductanceFloor` the network dips to reach it
  (a negative gm between two gate lines, which can give harmonic balance two answers at one drive). With the floor it
  pulls the knee of the whole line down to it instead, because relative weighting makes a 5 mA point outweigh several
  75 mA ones. The import leaves a gate current under 5 % of the larger current unstated (re-referenced as 0 A). Check
  for points it missed: in the data file, multiply −(Is + Id) by the gate path's resistance at every point where the
  gate is reverse-biased. A product of more than a few tens of millivolts is the instruments, not the gate. Exclude those
  points by id (`Exclusions`).
- **When a constraint pulls a fit away from a whole line, look for a point that contradicts it.** A point with lower
  current than another at both a higher gate voltage and a higher drain voltage, at low power, is one no physical device
  has; a monotone model must miss one of the two. Find it before blaming the constraint or the network.
- **Probe the fitted current between the measured lines.** A fit can match every 0.1 V gate line and still dip in a
  band 50 mV wide between two of them; small-signal S does not see it. Evaluate the model's Id on a grid four or more
  times finer than the data's, at a few drain voltages near zero, and look for gm below zero. `ConductanceFloor`, on by
  default, holds gm and gds at or above zero between the lines; on consistent data it costs little in accuracy.
- **A DC line at `Vds` = 0 can be off at two or three points while every other line fits.** A trained current whose
  gds is negative just under `Vds` = 0, where the forward-gate points reach, gives the circuit a second DC solution
  there, tens of milliamps from a line measured at microamps. The training error does not show it, and which start of
  the training lands in it depends on the seed. Keep `ConductanceFloor` on; with it off, the current step reports where
  the trained gm or gds is negative.
- **Check the model's gate current where the gate conducts forward.** A switch's gate data is mostly nanoamps of
  pinch-off leakage, and a gate fit weighted relative to the current follows that and can leave a diode that never
  conducts. The symptom is a reverse drain-voltage line whose current keeps rising where the measured one levels off:
  the gate junction clamps the device there through the gate-bias resistor. With `Symmetry: Exchange` the `Diode`
  template is weighted against at least 5 % of the largest gate current for this reason; with any other gate model,
  raise `IgFloor`.
- **An off switch that isolates too well at high drive: compare the gate's DC current in the power sweep.** A
  power-sweep file that records the gate's DC current shows it rise by orders of magnitude where the isolation
  collapses. That current, through the gate-bias resistor, moves the gate toward pinch-off. To tell a gate problem
  from a channel problem, simulate the sweep with the gate's DC held, through an RF choke, at the bias minus that
  current times the resistor. A model that then matches has the right channel and the wrong gate current. Common-gate
  DC data cannot resolve the gate current that flows while the channel conducts at a high drain voltage, so a model
  fitted to it can still under-predict the rectified current at the highest drive.
- **Validate a switch in the fixture its data were taken in.** Data measured through a gate-bias resistor is graded
  against the model with that resistor in place: the fit document's own export keeps it. A model exported for designers
  with the resistor removed, so they can bias the gate through their own, reads DC errors as large as the whole current
  range against the same data. Report on the first; ship the second.
- **Read the DC item's worst line, not only its overall RMS.** One line far off on a set with a wide current range moves
  the set's RMS very little: a whole drain-voltage line 50 mA out on a 400 mA set still reads about 2 %. Validation
  reports each set's worst line beside its RMS and grades both against the same tolerance.

- **A largest S11 or S22 VSWR is decided by the reflections nearest the edge of the chart.** At a pinched-off or cold
  bias, |S| is near 0.99, and the VSWR between two such reflections is the ratio of their small resistances. A
  slight difference in loss then reads as a VSWR of several. Validation reports measured reflections above 0.95
  apart from the graded largest, and a model reflection above 1 (an active model) as an unbounded VSWR. Judge a fit
  by the graded figures, and look at a model reflection above 1 at once.

**Noise**

- **NFmin alone does not validate a noise model.** A lossless network at the input changes Rn and Γopt but leaves
  NFmin as it was, so a model can match NFmin closely with Rn tens of per cent off and Γopt somewhere else. Grade all
  three (the report's Noise section does). A comparison that shows only NFmin has not tested Rn or Γopt, and a noise
  temperature fitted to NFmin alone comes out far too high, with an Rn several times the measured one.
- **Bias each noise file at its measured drain current** (its line's `Id=` token), not at its gate voltage. The model's
  threshold differs from the noise sample's by tens of millivolts, which near pinch-off is a large change of current and
  of noise.
- **Check the data's noise correlation before adding noise terms.** From each row, Gcor = (Fmin − 1)/(2·Rn) − Gopt, with
  Gopt the real part of Yopt, and 4·Rn·Gopt·T0/Tmin = 2·Gopt/(Gopt + Gcor). A device whose noise is a gate source and a
  drain source, with any uncorrelated noise added, keeps this at or below 2. Measured data above 2 has a negative Gcor,
  and then:
  - noise added in series with the gate, or across the drain, cannot bring a low Rn up without raising NFmin and moving
    Γopt first: uncorrelated noise only pulls Gcor toward zero;
  - noise in the source lead, which both the input and the output loop pass through, does give a negative Gcor. Model it
    as the source access resistance running hotter than the device (a `Vnoise` in series with Rs, its density
    √(4k·ΔT·Rs)), and fit ΔT to Rn with NFmin and Γopt watched.
- **A narrow hump in a measured Rn, with Gcor dipping at the same frequencies, is often the extraction's own.** Rn and
  Gcor trade against each other in a tuner extraction with NFmin unchanged. No white noise source follows it; fit the
  trend across the band, not the hump.

**Traps**

- **The states that move the charges need not be the ones that move the current.** Trapping changes Cgs, Cgd and Cds as
  well as Id, but the two can follow the bias with different dynamics. Test them apart: step the gate or the drain, then
  follow Id and the small-signal capacitances over time in the same run. If they settle at different rates, give the
  charges states of their own (`Custom` allows four in all). One shared state fits the pulsed I–V and then gives the wrong
  capacitances under drive.
- **One time constant per state is a guess until it is measured.** Capture and emission can differ by orders of
  magnitude, and the rate can depend on how far the state is from its settled value. Step by several sizes, both
  ways, and fit one rate law to all of them:
  - an exponential recovery whose time constant does not change with the step's size is a plain lag;
  - a fast change that stops short, followed by a slow one, is filling with a threshold: quick while the gap is larger
    than a certain voltage, slow below it.
- **Under RF drive a trap settles near the swing's extreme, not at the bias.** With capture faster than emission, a drain
  state rises toward the peak of the drain voltage and a gate state falls toward the lowest gate voltage. Pulsed I–V
  taken from the quiescent bias alone does not hold the current the device has at high drive. Take planes whose
  gate and drain settings reach past the largest swing expected. A trained state outside its levels is an extrapolation.
- **Find out what each trap does before choosing the form of the law.** Compare transfer curves pulsed from different
  settings. A sideways shift is a change of threshold. A loss that grows in proportion to the current is a change of
  source or access resistance. Two traps of one device need not act the same way, and a threshold shift (`Shift`
  coupling) cannot stand in for a resistance.
- **Do not carry one device's trap law to another.** Rates, thresholds and which quantity a trap acts on
  can all differ. Measure each device; carry over the form of the law only when its misfit says so.
- **Fit a trap's rate from sensible starting values and read the threshold it returns.** With few steps the fit has false
  minima. A threshold larger than any step in the data means the step never crossed it, and the rate is not measured.
- **Vary the two states together.** Two traps' effects do not have to add up. Pulse from a grid of gate and drain settings,
  not from one line of each.

**Temperature and self-heating**

- **Test whether a quantity follows the channel or the ambient.** Self-heating raises the channel's temperature. The
  capacitances of the regions away from it, and the strength of the trapping, can follow the device's surroundings
  instead. An ordinary temperature series moves both together and cannot tell them apart. Where the thermal node can be
  driven, hold it at one temperature while the ambient is another, in all four combinations of a cold and a hot value,
  and compare.
  - In a `.cmodel`, the input `T` is the ambient plus the rise, and `Tamb` is the ambient alone. Give each constituent the one its
    data follows, or both; the Charge step's **Temperature** sets it for ANN charges ([Temperature, self-heating, traps](cmodel.html#optional)).
  - The symptom of getting it wrong: the model matches at every temperature with the channel held at the ambient, and
    misses once the device heats itself, by more as it dissipates more.
- **Fit the current isothermally and add the heating afterwards.** Data that heated itself, fitted as if it had not, puts
  the thermal droop into gds, where it does not belong at RF.

**Closed-form laws instead of a network**

- **A network's current can be right and its slopes wrong.** Its error in Id is spread evenly, while gm and especially
  gds are differences of nearby currents. Compare gm and gds, not only Id, with small-signal data or closely spaced
  lines. An output conductance several times off shows in S22, and in the gain at low drive.
- **A law with the device's shape, whose parameters vary smoothly, can beat a larger network.** Write Id as an overdrive
  that turns on softly, times a saturation function of Vds over a knee voltage, times a slope. Then let each of
  its parameters depend on temperature, Vds and the trap states through one small hidden layer. The parameters do not
  depend on Vgs, so the current cannot ripple between gate lines. An [Equation constituent](cmodel.html#equation) of the `.cmodel`
  holds the result.
- **Fit such a law to the slopes too.** Put gm and gds in the residual beside Id, each weighted by its own size. Data for
  the current alone leaves them free.
- **Look at the capacitances before choosing a charge law.** Plot Cgd against the gate–drain voltage and Cgs against Vgs.
  If all the drain voltages fall on one curve, one sigmoid or one softplus of that voltage integrates to a charge in closed
  form. Trap states usually move its position, not its shape.
- **Tell a state's effect from the voltage's with pulsed data.** At a DC bias each trap state equals its voltage, so a
  capacitance plotted from CW data against Vds may follow either. Hold the state and pulse the voltage: what still moves
  follows the voltage, and what stands still follows the state.
- **A drain charge with a term in proportion to the current is a delay.** When Cm follows gm at every bias, the current
  arrives late by a fixed time. Give it as **Id transit time** in the
  Charge step, which takes it out of the data before it fits `Qd` and exports it as `Core.TransitTime`.
- **A delay that shrinks as the channel opens has a resistance after it.** If the delay of gm, and the `−τ·gds` in Cds, fall
  as `1 − R·gds`, fit one τ and one R to every bias together and give R as **Resistance after it**. Cds then comes out
  smooth; without R it seems to collapse where the channel conducts as a resistor.
- **Write the law so that nothing in it can overflow.** `ln(1+exp(z))` is infinite once z passes about 700; the same
  function as `max(z,0)+ln(1+exp(-abs(z)))` is safe at any z. A saturation such as `x/(1+x^m)^(1/m)` needs the same care, through
  the logarithm of x. An overflow makes the current jump: the fit stops early at a different answer for each seed, and
  harmonic balance may not finish.
- **Limit the shape parameters.** Where no data hold them, a turn-on's softness goes to zero and a knee's exponent grows
  without end. Add a small residual that keeps each within a sensible range, over the whole box of biases, states and
  temperatures.
- **Run the least-squares fit from several seeds**, and judge them on data the fit did not see. Stopping early is easy to
  mistake for a law that cannot fit.

**Using another simulator's model as the data source**

- **Measure the pieces apart.** A model can be put in conditions a device cannot: the thermal node held, a trap frozen by
  a step faster than its capture, one temperature changed without the other. Fit the current, the charges, the trap rates
  and the thermal network each to the condition that shows only that piece.
- **Read a pulsed current at the edge.** Fit the slow drift just after the step and extend it back to the step. A single
  sample taken late already has the trap moving in it.
- **Check what a thermal node's voltage means**: the rise above the ambient, or the temperature itself. Hold it at two
  values, and see that the current changes as the same change of ambient would lead you to expect.
- **Drop failed sweeps, and count the points that came back.** A sweep that stopped early leaves a short or empty table,
  which a fit accepts without a word.

**Finding which piece is wrong at high drive**

A power sweep that misses can be the current, a charge, a trap or the heating, and refitting everything seldom finds
which. Take them one at a time:

1. Set the quiescent bias, and compare S there. If it misses, the sweep cannot be right.
2. Drive only the gate, with the drain held at RF, then only the drain with the gate held. Compare the DC, the fundamental
   drain current and the fundamental gate current with the reference's at rising drive. The gate current tests Qg, and the
   drain current tests Id and Qd.
3. Repeat with the channel held at the ambient, then held hotter. An error that appears only when it is hotter is in the
   temperature laws, not the current's shape.
4. Fix each trap state at the value the reference reaches under drive. An error that goes away is in the trap rates.
5. Run the sweep at the coldest and the hottest ambient as well. A good match at one temperature can be two errors that
   cancel.

**Validating large signal**

- **State the PA conditions, or give the report a measured power sweep.** With neither, the report runs the PA
  classes at an eighth of the model's fT, class AB just above threshold. A frequency where the device has little
  gain never compresses, and one far below fT puts high-impedance loads in the disc, where harmonic balance converges
  less often.
- **Mark a sweep taken at the optimum load.** `--condition LargeSignal.Optimum=MaxPower` (or `MaxEfficiency`) makes
  the report find the model's own optimum about it and give the VSWR between the two loads. Without the mark, a
  sweep at the measured optimum is compared only at that load.
- **Bias a sweep from another wafer by its quiescent current** (`LargeSignal.IdQuiescent`), not its gate voltage.
- **A sweep at 50 Ω compares transducer gain.** A sweep's `Pin` is the power available at the device's plane, so its
  gain is Pout − Pin, mismatch included. A small device at a high frequency can be several decibels from 50 Ω at its
  input, and a small-signal gain error there is as much the model's S11 as its gain: read the S section's S11 at that
  bias beside it. A sweep at a matched source separates the two.
- **A sweep measured at the probe tips needs `TwoPorts` pads** and `ReferencePlane` `probe`. A small-signal gain that
  misses by decibels at a mismatched load is almost always the plane.

**Equations written by hand**

- **An `if` makes a model equation several times slower to simulate.** Write the same curve with `min` and `max` where it can be: `log(1+exp(min(x,30)))+max(x-30,0)` in place of
  `if(x>30,x,log(1+exp(min(x,30))))` gives the same answer.
- **Give the gate diode an end.** An exponential left to run gives tens of amperes per millimeter a few tenths of a volt past turn-on, and a hard-driven harmonic balance run fails to converge there. Go over to a straight
  line where the gate's own series resistance would take over, near 0.05 A/mm: `Is*(exp(min(v,V1)/Vn)-1+exp(V1/Vn)*max(v-V1,0)/Vn)`.
- **Plot Cgd against Vds and Cgs against Vgs.** Cgd falls as Vds rises, and Cgs rises as the channel turns on. A model that does the opposite reads low in gain at the operating bias.

## A representative model {#representative}

Sometimes there is no data for the device you will use, and the model at hand is a *representative* one: changed by hand from another, for more gain or a shorter gate, so that its current, capacitance and gain per
millimetre are typical of a class of device. The models in the MMIC examples are of this kind.

- **Use it for** the architecture, the gate width, the size of the die and of its matches, which layout and package effects matter, and comparing one design with another. It is also a good stand-in to build the workspace on.
- **Do not use it for** a tape-out, a yield or a stability margin, harmonic tuning, linearity, or any number you will be held to. Its power density, its charges far from the bias it was made for, its second harmonic behaviour and its
  heating are guesses.
- **Say so** wherever you report a result made on it.
- **Swap in the fitted model when you have it**, then design again. The matches move; the floor plan, the pads and the mount usually stay.

## Checklist {#checklist}

- The I–V covers the circuit's whole Vgs and Vds swing, gate forward conduction included.
- S, Y or capacitances, if there are any, are at one bias or more for fitted linear charges, 4 or more for ANN or Table charges, and a
  hundred or more for nonlinear ones. Without it, the capacitances are typed (a datasheet's will do) or left at zero.
- Currents are positive into the terminal, and every column has its unit.
- Every set states its reference plane and ambient temperature.
- Measured: the compliance limits are stated, so points at the limit are flagged.
- Simulated: self-heating is off, and traps are off unless they are modelled.
- Pulsed sets state their quiescent point (and pre-pulse), pulse width and sample delay.
- N0 and W0 are those of the device the data came from.

---
title: ABL libraries
slug: reference/abl-interchange.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > ABL libraries
lede: An ABL library is one XML file holding a set of cells. circuitRF imports its schematics as cells, and writes a schematic with everything in it to one.
keywords: ABL, import ABL, export ABL, ABL library, xml library, schematic interchange, symbol cell, map parts, convert abl
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#import">Importing</a></li>
<li><a href="#parts">What each part becomes</a></li>
<li><a href="#choose">Choosing what a part becomes</a></li>
<li><a href="#substrates">Microstrip substrates</a></li>
<li><a href="#values">Values, variables and nets</a></li>
<li><a href="#export">Exporting</a></li>
<li><a href="#limits">What is not carried</a></li>
<li><a href="#cli">From the command line</a></li>
</ol>
</nav>

## Importing {#import}

**File ▸ Import ▸ ABL…** lists the cells in the file, each with a check box. Tick the ones you want: the cells they place
come with them. The dialog shows what each part becomes and the report the import will give, and writes nothing until
you press **Import**. Dropping the file on the project tree, or on an open schematic, opens the same dialog.

Each cell becomes a cell folder with its own schematic. An instance of a cell in the same file is an instance of that
cell. A file is known as ABL by its root element, whatever it is called.

The file names the net on every pin, and those names decide what is connected. The drawing is checked against them, and
the report says whether they match. If a wire is drawn in a way that would connect something else, circuitRF joins the
pins with net labels instead.

## What each part becomes {#parts}

Parts of the standard libraries become circuitRF components:

| ABL part | Becomes |
|---|---|
| `R`, `L`, `C` | **R**, **L** (**SRL** when it has a resistance), **C** |
| `SRLC`, `PRLC`, `SRC`, `SRL`, `SLC`, `PRL`, `PRC`, `PLC` | the component of the same name |
| `CAPQ`, `INDQ` | **C**, **L**, without the loss |
| `DC_Block`, `DC_Feed` | a 1 uF **C**, a 1 mH **L** |
| `TF`, `Mutual` | **Transformer**, **Mutual** |
| `Term`, `GROUND` | **Term**, a ground symbol |
| `V_DC`, `I_DC`, `V_1Tone`, `I_1Tone`, `P_1Tone` | **Vdc**, **Idc**, **V_1Tone**, **I_1Tone**, **P1Tone** |
| `I_Probe`, `VCCS`, `VCVS` | **IProbe**, **VCCS**, **VCVS** |
| `TLIN`, `TLIN4`, `TLOC`, `TLSC`, `CLIN` | **TLIN**, open or grounded at its end for a stub, and **CLIN** |
| `MLIN`, `MLOC`, `MLEF`, `MLSC` | **MLIN**, open or grounded at its end for a stub |
| `MCLIN`, `MCFIL` | **MCLIN** |
| `MTEE`, `MTEE_ADS`, `MCROS`, `MCROSO` | **MTEE**, **MCROSS** |
| `MCORN`, `MBEND`, `MBEND2`, `MBEND3`, `MSABND_MDS`, `MCURVE` | **MBEND**, **MMITER**, **MCURVE** |
| `MGAP`, `MTAPER`, `MSTEP`, `MRSTUB`, `VIAGND` | **MGAP**, **MTAPER**, a 1 um **MTAPER**, **MRSTUB**, **VIAGND** |
| `S1P` to `S9P` | **SnP**, with the same file name |
| `LPF_…`, `HPF_…`, `BPF_…`, `BSF_…` in `Butterworth`, `Chebyshev`, `Elliptic` | **Filter** |
| `Attenuator`, `PhaseShiftSML`, `TimeDelay`, `Circulator`, `PwrSplit2`, `Hybrid90`, `Amplifier`, `Amplifier2` | the system block that does the same |
| `S_Param` | an S-parameter analysis with the same frequencies |

A value circuitRF's component has no place for, such as a resistor's temperature coefficient, is left out, and
**Differences** names it.

A part from any other library gets a suggestion when circuitRF has a component of the same name, or one whose values it
states, with the same number of pins. With no suggestion it becomes a **symbol cell** in a `_parts` folder beside the
imported cells: it has the part's pins, nets and values but no model, so a run refuses it until you give it one. Its
symbol is a box, because the file does not say where the pins are.

A part that is deactivated has its **Disable** set to Open, and one that is shorted has it set to Short.

## Choosing what a part becomes {#choose}

Each part in the dialog has a list under **Becomes**. The suggestion is first, then every circuitRF component with that
number of pins. A choice applies to every instance of the part. Values with the same name carry over; **Differences**
lists the ones that do not, and the ones left at circuitRF's default. Pins connect in number order, so check them when
the part has three or more.

Choose **symbol only** to keep a part as a symbol cell.

## Microstrip substrates {#substrates}

If the file's `MSUB` blocks describe something other than the workspace's technology, the import writes a technology into
the `_parts` folder and the schematics with microstrip parts use it. A file with several substrates gets one technology
with a pair of layers for each, and every part names its own pair.

## Values, variables and nets {#values}

Values keep their units and expressions, and a variable block becomes a **VAR**. `log` is base 10 in an ABL file and
natural in circuitRF, so it arrives as `log10`.

A value circuitRF cannot read, such as one taken from a data file, becomes a variable that is not defined, and the
report quotes the text. A run stops and names it until you add it.

## Exporting {#export}

**File ▸ Export ▸ ABL…** writes the active schematic, saved or not, and every cell it places, as one library. Every
component is written:

- `R`, `L`, `C`, `Term`, `GROUND` and a plain S-parameter sweep go out as the standard library's parts. Values written
  with variables or expressions go out as numbers.
- Every other component goes out under circuitRF's own name, such as `MCLIN` or `FET_Statz`, in a library named
  `circuitRF`, with its parameters as they are on the schematic. That includes **VAR**, **MEAS**, **Pin** and the other
  analyses. The program that reads the file has to be told what those names mean to it.
- Microstrip parts, vias, and film and spiral parts also carry what they take from the technology, in parameters that
  start with `Substrate_`.
- A symbol cell an ABL import made goes out as the part it came from.

Importing the file into circuitRF makes the same components again. It has not been checked in another program. If one
does not accept a file, send the file and the message it gave.

## What is not carried {#limits}

- **Layouts, symbols and technology**, in either direction. A cell that has only those is listed and not imported.
- **Analyses** other than an S-parameter sweep, and that sweep's other settings, when importing another program's file.
- **The files a part names**, such as a Touchstone or model file, and the contents of vendor libraries. The export lists
  them. Put the files in the workspace you import into.
- **Tuning, optimization and yield settings, text and drawings**, on export.

## From the command line {#cli}

<pre><code class="cmd"><span class="prompt">$ </span>circuitrf convert library.xml --list-cells
<span class="prompt">$ </span>circuitrf convert library.xml -o ~/designs/Amp --cell matching
<span class="prompt">$ </span>circuitrf import schematic library.xml --into ~/designs/Amp --list
<span class="prompt">$ </span>circuitrf import schematic library.xml --into ~/designs/Amp --map HEMT=FET_Statz --map PAD=symbol
<span class="prompt">$ </span>circuitrf convert ~/designs/Amp/matching -o matching.xml --to abl</code></pre>

`--map` is the dialog's **Becomes**, and `import schematic --list` prints what each part becomes. Without `--cell`, every cell is imported. An export takes a cell folder, a `.csch`, or a workspace, which writes every
schematic in it. `--to abl` is needed, because `.xml` does not name a format. `circuitrf import schematic library.xml
--into <folder>` does the same import. Either import exits 1 when a schematic does not have the nets the file names,
with the cells written.

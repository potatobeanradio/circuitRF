# ABL — format facts and how circuitRF uses them

Companion to `docs/briefs/brief-abl-design-interchange.md`. Code: `src/Design/Interchange/Abl/`. Each fact says how it is
known: **file** (seen in a real version 1.13 file), **part** (the standard part's published behaviour), or **assumed**
(nothing has shown it, and §4 says what would).

## 1. The file

| Fact | Known from |
|---|---|
| `ABLRoot @version` / `Library @name` / `Technology`, `Cells` / `Cell @name` / `Views` / `SchematicView` / `Shapes`, `Instances` | file |
| A pin states its net and no position; its identity is `instTermNumber`, and the order of pins means nothing | file |
| Schematic coordinates are in the user unit of the library's own `TechUnits`; a referenced technology nests another `TechUnits` inside, which is not the one to use | file |
| A wire names its net and draws a polyline | file |
| A value is text with its unit inside it; unset is an empty string; `nsec` and its kin are units | file |
| `log` is base 10; `polar(m, degrees)`, `dbmtow(dBm)` | part |
| A two-pin part is 1 inch long, terminal 1 at its origin and terminal 2 along +x | part, and the sample's wire ends agree for its own part |
| A placement scales, turns counter-clockwise, mirrors, then moves; `mirrorX` negates y, `mirrorY` negates x | assumed |
| A variable block has `isVAR` and one parameter per variable, either named as it or holding `name=value` | assumed |
| A port of a cell is the net of the same name as the terminal | assumed |

**The namespace, the prefix and the version are never read** (D5). `AblFixedStrings` holds what the export writes there.

## 2. Import

- **Scale.** 1 inch is 400 schematic units with y turned over, so a 1-inch part lands pin for pin on a circuitRF two-pin part.
- **The named nets are the circuit (D3), so the build starts from them.** `AblSchematicBuild` makes a `TestBench` from the
  nets and has `NetlistSchematic` draw it where the file puts things, with the file's wires. It does not go through
  `ForeignSchematic`, whose build finds nets from geometry: a part from another library has no pin positions in the
  file, so geometry cannot find them. The result is extracted and compared with the declared nets, and it is drawn again with net
  labels when the wires do not give them.
- **A wrong answer about an orientation cannot change the circuit.** It shows as labels where wires were expected.
- **Grounds.** The net on a `GROUND` part is node 0. Each connected piece of ground wire that has a ground symbol keeps its wire and
  that symbol, under a quiet net of its own.
- **Nets named `N__<n>`** are automatic. They are kept as names and drawn without a label when the wires are enough.
- **What a part becomes** is decided once, in `AblImport`, in this order: a part of library `circuitRF` is the component of that name
  (`AblParts.Own`); what was asked for it (`AblImportOptions.Map`); its row of `AblPartMap.Rows` (`AblPartMap.Decide`); a suggestion
  from its name or its parameters (`AblParts.Recommend`); a symbol cell. Only a suggestion nothing else rivals is made.
- **A value with no counterpart does not stop a part from being native.** It is left out and reported under the part, as a difference.
- **Substrates.** `AblSubstrate` reads each `MSUB`. If the target workspace's technology already gives the parts the same values, nothing is
  written. Otherwise one `.ctech` holds them all, one conductor pair each, and a schematic with microstrip parts refers to it.
- **The technology wins over a value typed on a part** in circuitRF's extraction, so a substrate is carried by a technology and not by
  parameters. A film, spiral or via part does get the file's `Substrate_` values as parameters, which serve until a technology gives others; the import says
  when one does.
- **Symbol cells** go into `<file>_parts/`, one per library part and terminal set, and `.ccell` records the part (`LibraryPart`), which is
  how an export writes it back.
- **An unreadable value is a variable left undefined**, so a run stops and names it. A stand-in number would give a wrong answer quietly.
- **Nothing is half written.** Everything is built in a folder inside the target and moved into place when it is complete.

### The rows

`AblPartMap.Rows` states each part's terminals in the order of circuitRF's pins, what is neutral, and what is derived. Those worth knowing:

| Part | Terminal order | Note |
|---|---|---|
| two-terminal parts | 1, 2 | terminal 1 is the signal or + end |
| `I_DC`, `I_1Tone` | 2, 1 | current flows into the source at terminal 1; circuitRF's drives it out of its first pin |
| `TF` | 1, 3, 2, 4 | port 1 is 1 and 3, port 2 is 2 and 4; V1 = T·V2, which is circuitRF's N |
| `VCCS`, `VCVS` | 3, 4, 1, 2 | the control is circuitRF's second pair |
| `CLIN`, `MCLIN` | 1, 4, 2, 3 | |
| `MCROS`, `MCROSO` | 3, 2, 1, 4 | with W1 and W3 exchanged to match |
| `MTEE`, `MCROS` | | reference planes are at the crossing line's edges, so each arm is half the width it crosses; 2 nm more keeps a zero arm from reading as no arm |
| `MSTEP` | 1, 2 | a 1 um taper: no step component here |
| `Mutual` | none | M = K·sqrt(L1·L2) when only K is stated |
| `SnP` | 1 to n, with n+1 the reference | drawn with a reference pin only when it is not on ground |

`Noise=yes` is the default and is what circuitRF does. `deactivated` is Open and `deactivatedShort` is Short. A `TLOC` or `MLOC` is
the line with its far pin left open, and a `TLSC` or `MLSC` the line with it on ground.

## 3. Export

- **Nets come from `NetExtractor`**, with every part enabled, because a disabled part still has nets in the file.
- **Everything is written.** A row with an `ExportLibrary` is written as that part. Every other component is cell `<circuitRF's name>` of library
  `circuitRF`, placed by its own origin, with its parameters verbatim and its pins numbered in order. The names are data a reading program can map; a
  refusal, or a part left out, would lose them.
- **What the blocks are for that have no place on the sheet:** `VAR` and `MEAS` hold one parameter per line, `CellParameters` a cell's declared
  parameters, and `Analysis` one analysis as the `.csch` states it. An S-parameter analysis that is nothing but frequencies is an `S_Param`.
- **`Substrate_<name>`** on a technology-bound part is what extraction took from the technology.
- **The cells a schematic places go with it**, and so does a Phased Array's `Channel` cell, which is named by a parameter. A cell placed by another, with
  Terms and no Pin, has its Terms written as Pins, because the extraction takes them for its ports.
- **Pin numbers.** A symbol's `PortIndex` starts at 0 or at 1, so pins are matched by their order (`AblParts.Ordered`).
- **Values of the standard parts are written as numbers**, in the unit that shows them shortest and exactly, except where a cell parameter or a swept
  variable decides them: those keep the expression.
- **`sourceName` is `circuitRF`**, and a file with it has the overrides on its own cells read verbatim.
- **Deterministic**: no date, no identifier, fixed number formats.

Second loop (real file → design → ABL), what it does not keep: the technology, library preferences, `AnnotationLocation`, `specialFlagCode`,
`isNetForced` and drawn text. The instances, values, placements, pins, nets and wires come back equal, except that a part with no
`ExportLibrary` comes back under circuitRF's name.

First loop (design → ABL → design), over the shipped examples: every schematic exports, and what comes back differs only where the file names
something it does not hold, which is a model file, a vendor library part, or a test pad's layers.

## 4. Open questions, and the file that answers each

1. Layout, symbol, substrate, material and via-definition elements. One layout with every shape on two layers, and one board with four
   layers. **M2 does not start without them.**
2. The placement order and the sign of the angle: one part that is not symmetric at all eight orientations.
3. Ports, variables passed to a cell, and the form of a variable block: a two-level design.
4. The library names of the sources, the transformer, the ideal line and the microstrip parts: any schematic using them. Each then needs only
   `ExportLibrary` in its row, and for a part with more than two pins where those pins are.
5. What another reader requires: a report from someone who opens an exported file in one.

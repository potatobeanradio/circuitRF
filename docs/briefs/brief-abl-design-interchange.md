# Brief ABL-1 — Import and export ABL design libraries

**Status:** M1 and the schematic half of M3 implemented 2026-12-15 (§10); M2 waits for files (d) and (e) · **Date:** 2026-12-15 · **Tag:** `R-abl-<m><n>` (milestone letter, number)
**Area:** new `src/Design/Interchange/Abl/`; `src/Design/Schematic/Import/` (the build and the map);
`src/Design/Layout/Interchange/StreamLayoutImport.cs`, `InterchangeDetect.cs`; `src/Cli/LayoutConvert.cs`,
`Authoring.cs`, `Serve/ToolCatalog.cs`; File ▸ Import and File ▸ Export.
**Builds on:** Import Schematic (`docs/design/schematic-import.md`), the stream-format layout import and export, the
technology model.

---

## 0. What this adds

circuitRF exchanges artwork (GDSII, OASIS, DXF, Gerber, `.kicad_pcb`, IPC-2581 in) and reads schematics
(`.kicad_sch`, EDIF 2.0.0, binary `.DSN`). No format it handles carries a schematic, its symbols, its layout and its
technology together, and it writes no schematic format at all.

**ABL** is an XML library file that carries all four: one library, its technology, and its cells with their
schematic, symbol and layout views. This brief reads it into circuitRF cells and writes circuitRF cells to it.
**IFF**, an older line-oriented ASCII format that covers a subset of what ABL does, is deferred (D1).

| Milestone | Delivers | Gated on |
|---|---|---|
| **M0** | Format facts from real files; the vocabulary and unknowns settled | sample files (§2) |
| **M1** | ABL schematic import: cells, instances, parameters, nets | nothing; (a) to (c) of §2 widen it |
| **M2** | ABL symbol, layout and technology import | samples (d) and (e) of §2 |
| **M3** | ABL export: the schematic after M1; symbols, layout and technology after M2 | the import it mirrors |

M1 is useful on its own. Each milestone ends in a working state. Stop after any of them.

## 1. Decisions

- **D1 — ABL only. IFF is deferred** (owner, 2026-12-15). It is picked up again, as a brief of its own and import only, if
  someone supplies IFF files. Nothing in this brief is built to anticipate it.
- **D2 — A library imports as cells.** One cell folder per ABL cell, holding whichever of the schematic, symbol and
  layout views the file has. An instance of a cell in the same file becomes a hierarchical instance of that cell.
- **D3 — The file's nets are the truth.** Every instance pin names its net. Connectivity is built from those names.
  Wires are drawing. A drawn wire that would join or split nets differently is reported, and the named nets win.
- **D4 — Native only where the mapping is certain.** A library part becomes a circuitRF component when its cell name,
  pin count and parameter names all match a row of the map. Anything else becomes a symbol cell with no model, as
  Import Schematic does (its D3). Behaviour is never invented.
- **D5 — Match XML by local name.** The reader ignores the namespace URI and prefix. The root element is `ABLRoot`.
  The `version` attribute is reported and never branched on (the rule the board and IPC-2581 readers follow).
- **D6 — Every loss is reported**, once per kind with a count: an element not read, a part not mapped, a parameter
  not carried, a rotation rounded. The same rule holds on export.
- **D7 — One function, every caller.** `AblImport.Import` and `AblExport.Write` in `src/Design` are called by the
  GUI, `convert`, `import schematic` and the agent tools. No view model and no verb holds import or export logic.
- **D8 — Own words, own files.** No text or schema of either format enters the repo. Committed fixtures are small,
  hand-written and hold invented designs. Real files stay local under a git-ignored `testdata/abl-sources/`, read
  through `FixtureFact`.

## 2. M0 — Facts before code

**What is established**, from one version 1.13 file holding a technology and one schematic cell:

```
ABLRoot @version
  Library @name
    Technology
      ReferencedTechnologies / ReferencedTechnology @referencedLibraryName / Technology …   (nested, same shape)
      TechUnits / SchematicUnits, SymbolUnits, LayoutUnits  @userUnits @DBUperUU
      Layers / Layer @number @name @processRole
      ReservedPurposes, Purposes / Purpose @number @name @type
      DisplayProperties / DisplayProperty @layer @purpose @fillType @visible @r @g @b @alpha
      Materials, ViaDefinitions, LineTypes                                                   (empty in this file)
    Cells / Cell @name / Views
      SchematicView @name
        Shapes / Wire @layerNum @purposeNum
          Net @name
          GenPolyline @width / CenterLine @hasArcs / Points       text: "x,y x,y …"
        Instances / Instance @libraryName @cellName @viewName @instanceName
                             @deactivated @deactivatedShort @isGround @isVAR
          Parameters / Parameter @name @value @visible            value text: "10.0 pF", "1.0 GHz", "" when unset
          PlacementTransform @x @y @angle @xScale @yScale @mirrorX @mirrorY
          AnnotationLocation @dx @dy
          InstPins / InstPin @instTermName @instTermNumber @pinName @isNetForced
            Net @name
```

Schematic coordinates are in the schematic's user unit (inches in this file, 160 database units per inch).

**What that file shows that shapes the design:**

- **An instance pin has a net and no coordinate.** A part from a library outside the file has no symbol in it either,
  so the file alone does not say where that part's pins are. §3 R-abl-13 answers this.
- **Pins are listed in no particular order.** In this file a three-pin part lists 2, 3, 1. `instTermNumber` is the
  identity. `pinName` can number the same pin differently (`P__2` is terminal 2 on one pin, `P__1` terminal 3 on the next).
- **The value's unit is inside its text**, with spellings circuitRF does not use (`nsec`).
- **The technology nests.** The effective layer table is the referenced technology's, then the library's own on top.

**What is not established.** None of the following may be coded from a guess. Each needs a sample that shows it:

1. Layout views: the element names for polygons, rectangles, circles, paths, arcs, text, holes, vias, pins and layout
   instances; whether an arc is three points or centre and angle; arrays.
2. Symbol views: graphics and, above all, the pin positions.
3. Substrates: where the stackup is, its order (top down or bottom up), thickness units, and how a layer is bound to it.
4. Materials and via definitions with content.
5. The order of mirror, scale and rotate in `PlacementTransform`, and the sign of `angle`.
6. Schematic labels, ports and variables (`isVAR`), net-name scope between a parent and a child, and buses.
7. What `isNetForced` and `specialFlagCode` mean, and whether a file without them is accepted.
8. Which elements are required on reading. This decides M3.

**R-abl-01 — The sample set.** One small file per question, each with a picture of the same design beside it, kept in
`testdata/abl-sources/`. The set to collect: (a) R, L, C, ground, a termination and an S-parameter analysis; (b) one
asymmetric part placed at all eight orientations; (c) a two-level hierarchy with a port and a variable passed down;
(d) a layout with every primitive on two layers; (e) a board with a four-layer substrate and a via definition; (f) the
same layout at two different units. Nothing in the repo can produce these. **M1 starts without them**, on the tree above: a part
whose pin offsets no sample shows takes R-abl-13's step 3. **M2 does not start without (d) and (e)**, because the
element names it would read are unknown, and a loopback test passes just as well on invented ones.

**R-abl-02 — The facts are written down** in a new `docs/design/abl-interchange.md`: the tree above completed, each
unknown answered with the sample that answers it, in our own words. Anything still unknown is listed there and is a
refusal or a reported skip in the code, never an assumption.

## 3. M1 — Schematic import

**R-abl-10 — `AblReader`** reads with `XmlReader`, building one cell at a time, never the whole document. DTDs are
prohibited and no external entity is resolved. It returns an `AblLibrary` (technology, cells, notes) and touches no
file but its input. Malformed XML is a refusal naming the line.

**R-abl-11 — Each schematic view fills a `ForeignSchematic`**, so the existing build, check and report are used as they
are. `DeclaredNets` is filled from the `InstPin` nets, which makes the connectivity check of `ImportConnectivity`
apply to every import.

**R-abl-12 — Instances of cells in the same file.** `SchematicImportMap` has no row for "a cell this import also
creates". Add `ImportPartKind.LibraryCell`: the instance's `CellRef` is the sibling cell folder, its pins are that
cell's symbol pins, and its parameters are passed as overrides. All cell folders are created before any is filled, so
order in the file does not matter. A cell that instantiates itself imports, and `check` reports the cycle.

**R-abl-13 — Where a pin is.** In this order:
1. The symbol view in the file, when the part's cell is in it (M2; until then, step 3).
2. The map row's pin offsets, for a library part the map knows.
3. Otherwise a generated box symbol (`AutoSymbolGenerator`, its pins in `instTermNumber` order) placed at the
   instance's origin. Each pin gets a net label with the declared name, and each wire of those nets gets one too. The
   drawing is then approximate and the circuit exact. Messages counts the parts drawn this way.

Pin offsets in the map are read off sample (a), never estimated. Where a placed part's wires end somewhere other than
its known offsets, the part falls to step 3 and is reported.

**R-abl-14 — Scale.** 1 inch of source is 400 schematic units, so a source two-pin part 1.0 inch long lands exactly on a
native part's pins (±200), and the common 0.125 inch grid lands on 50. Import Schematic already keeps a 50-unit grid
(`ExactPlacement.SnapToGrid` off, its R-si1-6). Verify the 1.0 inch against sample (a) before fixing the number. Angles that are
not a multiple of 90°, and scales other than 1, are rounded and reported.

**R-abl-15 — The map is data.** Extend `SchematicImportRule` to carry more than one parameter: each row holds the source
cell name, pin count, the circuitRF component, the parameter names pair by pair with the unit an unstated value has,
and the pin offsets with the terminal order. The existing two-pin rows keep their behaviour. First rows, each added only once a
sample shows it: R, L, C and the series and parallel combinations; ground; the termination; DC, tone and power
sources; ideal lines; microstrip line, bend, tee, taper and gap with their substrate; coupled lines; an S-parameter
file block; the transformer. **A part whose parameters do not all have a counterpart is not native**, because a
dropped parameter changes the result silently. A parameter at its empty or default value does not count.

**R-abl-16 — Values.** One function parses `"<expression> <unit>"` to circuitRF's expression and unit. A unit spelling it
does not know, or an expression using a function circuitRF does not have, follows Import Schematic's rule: the value becomes
a variable and the source text is kept as a note. Variable blocks become circuitRF variables.

**R-abl-17 — Terminations and analyses.** A termination becomes a circuitRF termination with its number and impedance; here
the file states which terminals are RF ports, so nobody has to mark them. An S-parameter analysis block becomes an
`sparam` analysis on the TestBench with its sweep. Every other analysis block is reported by name and not imported.

**R-abl-18 — `deactivated` is `DisableState.Open` and `deactivatedShort` is `DisableState.Short`.** Confirm both on a
sample: the two are easily swapped and nothing would look wrong.

## 4. M2 — Symbols, layout, technology

**R-abl-20 — Symbol views** become `.csym` through the path Import Schematic uses for a source drawing. R-abl-13's
step 1 becomes active.

**R-abl-21 — Layout views fill `InterchangeStructure`** and go through `StreamLayoutImport`, which does the rescaling, the layer
mapping and its dialog, and pin inference. It creates its own cell folders today. Split that so a caller can pass the folder each
structure is written into, with GDSII and OASIS output unchanged. Arcs stay arcs where the layout model has them. Net names and
pins stated by the file are kept and win over inferred ones.

**R-abl-22 — Technology.** Units, layers with number, purpose, name and colour, the stackup with its materials, and the
via definitions become a `.ctech`. A layer and purpose pair is one circuitRF layer; `drawing` (−1 in the file) is
datatype 0. `--into-tech`, and the same choice in the dialog, import into an existing technology instead, as the
Gerber and IPC-2581 imports offer. Layers that only draw schematics and symbols are left out of the `.ctech` unless a
layout shape uses one.

**R-abl-23 — Nothing is filled in silently.** A dielectric with no permittivity goes through `SubstrateDefaults` and is reported. A
material known only by name is never looked up.

## 5. M3 — Export

**R-abl-30 — What is written.** One library holding the chosen cell and every cell below it, or every cell of the
workspace. Each has the views it has in circuitRF. Output is deterministic: the same design gives the same bytes.

**R-abl-31 — Layout, technology and symbols** are written from circuitRF's own documents, through the plan and structures the other
writers use. Curves are kept where ABL has an equivalent; otherwise they are flattened at the tolerance the other writers use and
counted. Parametric cells are written as drawn geometry.

**R-abl-32 — Schematic.** The same map as R-abl-15, read in reverse. Nets come from `NetExtractor`, so every `InstPin` names the
net circuitRF simulates. Wires are drawn to the map's pin offsets, with a dog-leg where circuitRF's symbol is shaped differently. A
component with no row is written as a cell of its own, holding its symbol and no schematic, and the export lists it. Until M2 establishes
symbol views, such a part is a refusal naming it. If any part
of a schematic has no row, the summary's first line says the exported circuit is incomplete.

**R-abl-33 — Never a half-written file.** Write beside the target and rename when complete. A cancelled export leaves
nothing.

**R-abl-34 — Loopback is the acceptance test** (owner, 2026-12-15). Two loops, both automated:
1. **Design → ABL → design.** Export a circuitRF design and import the file. The nets, every native parameter value, the layout
   geometry and the stackup are identical, and an S-parameter run of both gives the same result within 1e-6.
2. **Real file → design → ABL.** Import a file circuitRF did not write, export it, and compare the two files: the same
   elements in the same nesting, the same attribute names, and the same values for everything the import carried. Each
   difference is either listed in the test as a known loss or a failure. This loop runs on every file in
   `testdata/abl-sources/` (`FixtureFact`).

Loop 1 alone cannot see a mistake the reader and the writer share, such as swapped mirror axes. Loop 2 can see a wrong
name or a wrong nesting, so a view kind is exported only once a real file holding it has passed loop 2. Neither loop shows that
another ABL reader accepts the file. The export's user page says it is checked by loopback, until someone reports otherwise.

**R-abl-35 — Fixed strings are written as the real files have them**: the root's namespace URI, its source name and the
standard part library names. The owner has exempted these from CLAUDE.md §Commercial Vendor References (2026-12-15).
The namespace URI appears in one source file, `AblFixedStrings.cs`, and in the test fixtures that need it. None of these strings
goes into a message, a menu or a user page. No loopback can show whether another reader needs any of them, because circuitRF's
reader ignores them all (D5).

## 6. Entry points

**R-abl-70 — Recognised by content.** ABL: the root element's local name is `ABLRoot`, whatever the extension, tested beside
`Ipc2581Reader.LooksLikeIpc2581` because both are `.xml`. `InterchangeDetect` and `SchematicFileClassifier` ask the same function.

**R-abl-71 — GUI.** File ▸ Import ▸ ABL… opens one dialog: the cells with their views and a check box each, the target
folder, the technology choice, and the parts table Import Schematic has. File ▸ Export ▸ ABL… asks for the cell or the
workspace, and the file. Dropping an ABL file on the project tree opens the import dialog. Dropping it on an open
schematic offers its schematic cells. Both Import menus and the torn-off File menu change together.

**R-abl-72 — CLI.** `convert lib.xml -o <dir>` imports every cell, schematics included; `--cell` picks one,
`--list-cells` lists them and writes nothing. `convert <cell-or-workspace> -o lib.xml --to abl` exports; `--to` is required,
because `.xml` alone does not name a format. `import schematic lib.xml --into <ws> --cell <name>` works as for the other schematic
formats. `check` and `explain` name the file's format. `cli.md` and the agent tool descriptions change in the same commit.

**R-abl-73 — Docs.** One user page: what ABL carries each way, the table of native parts generated from the map, and
what arrives as a symbol cell. The menus, pages and messages say **ABL** and nothing more about the format.

## 7. Tests

One per claim, run by class:

- the reader on a hand-written file: nets, pin identity with shuffled pin order, nested technology;
- all eight orientations, against positions stated by hand from sample (b);
- an unmapped part: box symbol, and the connectivity check reports `Matched`;
- a part with one extra non-default parameter is not native;
- hierarchy with the child cell after its parent in the file;
- the two disable states;
- layout, units and stackup import, each against hand-stated numbers;
- both R-abl-34 loops, plus byte equality of two exports;
- an S-parameter run of an imported two-port against the same circuit authored in circuitRF, within the 1e-6 tolerance;
- GDSII and OASIS import output unchanged after R-abl-21's split (existing classes).

Every dialog is rendered with `tools/UiSnapshot` and looked at.

## 8. Not included

Simulation results and data sets; design-rule decks; parametric-cell code; encrypted or protected content; analysis
setups other than S-parameters; live two-way links; IFF (D1). Nonlinear device models arrive as symbol cells.

## 9. Open for the owner

- **Samples.** Files (a) to (f) of R-abl-01, above all (d) and (e), which M2 waits for.

## 10. As implemented (2026-12-15)

M1 and the schematic half of M3 are in, with every entry point of §6. Facts and their evidence: `docs/design/abl-interchange.md`. Where
the code departs from the text above:

- **R-abl-11, R-abl-12:** no `ForeignSchematic` and no `ImportPartKind.LibraryCell`. That build finds nets from geometry, and D3 says the
  named nets are the truth, so `AblSchematicBuild` builds from the names and draws with `NetlistSchematic`. The connectivity check is the same one.
- **R-abl-13:** a native part whose wires do not reach its pins stays native and is joined by net labels. Making it a box would lose its model over a drawing.
- **R-abl-15:** the table is `AblPartMap` and not an extension of `SchematicImportRule`, whose rows match on symbol names and reference prefixes.
- **R-abl-15, R-abl-32, changed by the owner after the first version:** a part is native whenever circuitRF has a component for it, and what the component cannot hold is
  reported instead of making it a box. Microstrip, transformers, sources, system blocks and data files have rows. The dialog and `--map` choose what a part becomes,
  with a suggestion first. The export writes every component, under circuitRF's names where there is no standard part, and the cells it places.
- **R-abl-71:** the export dialog is a file name for the active schematic. A whole workspace is exported with `convert`. There is no technology choice until M2 reads one.
- The oriented-part expectations are worked by hand from the assumed placement order, because sample (b) does not exist yet.

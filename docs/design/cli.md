# circuitRF — the command-line interface (`src/Cli`)

**Status:** current · **Covers:** `src/Cli` (built as `src/Cli.Verbs` + the one-line `src/Cli/Program.cs`), and the installed `circuitRF` executable's dispatch (§20) · **Related:** `ui-architecture.md`,
`loadpull.md`, `loadpull_pursuit.md`, `harmonic-balance.md`, `mom-engine.md`

## 1. What it is, and the one constraint that shapes it

`circuitRF.Cli` is the **headless driver**: it reads a `.cnl`, elaborates it, runs one analysis, and
reports. It is simultaneously the project's own **test harness** — a `.cnl` that works headless is a
`.cnl` that works when opened, because the CLI evaluates the TestBench's `measure` lines through the
same `MeasurementEvaluator` the GUI uses rather than re-deriving them.

The constraint that decides everything below is the **UI firewall** (`ui-architecture.md`):

```
src/Cli  ──►  src/Core  ──►  (expressions, design model, elaboration)
   └────►  src/Engine ──►  src/RfCore
                    NO Avalonia anywhere on this path
```

`tests/Firewall.Tests` fails the build if that is violated. So the CLI can drive **anything whose
engine lives in `src/Engine` or `src/RfCore`**, and nothing whose driver lives in `src/Ui`.

`src/Design` joined that path in 2026-08: it holds the design-layer artifacts an EM problem is built
from — the layout model, the technology model, the cell-folder format, the `.cem` and the extractors —
and it is gated by the same firewall test. That is what the `em` verb (§8) runs on.

**There are two front doors to one set of verbs** (§20, AUT-13). `src/Cli`'s sources compile into
the library `CircuitRF.Cli.Verbs`; `src/Cli/CircuitRF.Cli.csproj` is `Program.cs` alone —
`CliEntry.Run(args)` — and is what `dotnet run --project src/Cli`, every test and every script
launches. The INSTALLED `circuitRF` executable is the other door: `src/Ui` references the library and
its `Program.Main` hands a verb to the same `CliEntry.Run` before any of the GUI starts. The arrow
into `src/Ui` does not cross the firewall the wrong way — the wall forbids the CLI referencing a UI
framework, not the GUI referencing the CLI — and `CircuitRF.Cli.Verbs` has its own firewall row.

## 2. The verbs

| Verb | Input | Runs | Writes |
|---|---|---|---|
| `sparam` | `.cnl` or `.csch` | `SParameterEngine` | Touchstone `.sNp` by default; `-o`'s extension picks the format (`.sNp`, or `.npy`/`.mat`/`.txt` for the cubes). With a `WSProbe` in the netlist it also prints one line per probe (`WSProbe GATE idx=1 H0(f_lo)=… ZG(f_lo)=… SM_Y0 min −18.1 dB @ 1.5913 GHz SM_H0 min −19.8 dB @ 1.7337 GHz` — each stability margin's minimum over the sweep and its frequency, in dB), evaluates the bench's `measure` lines, carries `wsprobes: [{label, idx, smY0Min, smY0MinHz, smH0Min, smH0MinHz}]` in `--json` (**linear**, because dB is a display convention and a document carries the number), reports a probe whose margin falls below the analysis line's `MarginThreshold=` (default −15 dB, `MarginThreshold=none` disables) as an Info diagnostic, and — a probe with no port being legal — refuses a Touchstone of a run that has no `S`, naming the cube spellings (`docs/design/stability-wsprobe.md` §3, §9) |
| `dc` | `.cnl` or `.csch` | `NonlinearDcEngine`; `ParametricSweepEngine` when a `parametric_sweep` wraps the DC (MC-30) | node voltages + probe currents + the bench's `measure` lines (named by the declared DC analysis, `DC` when there is none) to stdout; `--json` carries `WireTemp` when the netlist has a wBond. Swept: chain selection as `sparam` does it (consulted only when some sweep bottoms out in a DC, so an unswept bench prints what it always printed), the measurements over the family under the inner DC's name, `-o out.{npy,mat,txt}` through `DataSetExporter`, exit 2 on any non-converged point |
| `hb` | `.cnl` or `.csch` | `HbEngine` (single- or multi-tone) | stdout tables; `-o .mat/.npy/.txt` — with `WireTemp`/`WireTempState` when the netlist has a wBond |
| `lp` | `.cnl` or `.csch` | `LoadpullEngine` + `LoadpullPostProcessor` | stdout grid table; `-o .mat/.npy/.txt/.spl/.lpcwave` (`WireTemp [grid, pin, wire array]` with a wBond) |
| `lpp` | `.cnl` or `.csch` | `LoadpullPursuitEngine` | stdout optima + follow-on grid; `-o` as `hb` (the follow-on carries `WireTemp`); `--out-grid` writes the `.gam` |
| `em` | `.cem` | `EmSetupResolver` + `EmRunService` (kernel chosen by `EmKernelRegistry`) | Touchstone `.sNp` + grouped `.npy` at the path Simulate writes; `-o` moves the Touchstone |
| `fields` | `.cnl` or `.csch` | its `fields` analyses through `CircuitEvaluation` — an EM Field Data block's saved per-port results recombined by the circuit's waves (`FieldCosimulation`); no EM run | stdout notes and scalars; SAR and B1 volumes and records beside a field set; `-o .mat/.npy/.txt` for the cubes, a far field's `F1.farfield.*` and the circuit's `F1.S` among them (under `--json` a pattern stays in that file) — §28 |
| `rail` | `.crail` (or a `.clay` / `.csch` / cell folder with one beside it) | `RailOrder` + `RailDcRun` — the extractor, the solve and the via check `src/Design/RailRf` already holds | stdout tables; `-o .csv/.npy/.mat/.txt` for the numbers and `.svg/.pdf` for the report page — §17 |
| `smith` | `.csmith` | `SmithCascade` + `SmithReadings` + `SmithBand` — the evaluator the Smith Chart window's status strip reads on every edit | stdout reading + the per-node walk; `-o .s1p` for the load Γ and `.svg/.pdf/.png` for the chart — §18 |
| `filter` | a specification on the flags; `--realiser R` picks one realiser | `FilterSynthesisService` — the realisers and the bench the Filter Designer window places; `PCellFilter.Make` for `--pcell` (brief-pcd-12) | stdout the realisers and whether each can build it; with `--realiser`, `-o` a `.cnl` bench (`--to-schematic` a `.csch`); `--pcell <name>` the realisation as a designed cell, for `pcell check`, `render` and `export` (§47). MCP: `create what=filter`, `pcell=` |
| `filter lc` | a specification on the flags (`--elliptic-type auto\|a\|b\|c` for elliptic) | `FilterLadder` and `FilterValues` — the synthesis and the snap the LC Filter Designer window calls | stdout element table (exact and snapped); `-o` a `.cnl` of the ladder. Exit 1 when the family has no ladder, 2 when an argument does not parse |
| `snp` | a Touchstone `.sNp` | `TouchstoneSource` + `SParameterViewerPreset` — the reading and the plots the S-Parameter Viewer shows | stdout file pane; `-o .svg/.pdf/.png` the four plots, `-o .cdd` the Data Display — §33 |
| `opt` | `.cnl` or `.csch` | `OptimizationRun` — the Optimizer window's run — over the `tune`, `goal` and `optimize` lines | stdout result tables; `-o .npy` the best point's full results plus the `opt` history group; `--history .npy`; `--save-preset` the one write to the design — §24 |
| `yield` | `.cnl` or `.csch` | `StatisticalRun` — the Yield panel's run — over the tolerances, the yield-spec goals and the `statistics` line; nouns `mc`, `estimate`, `trial` | stdout yield, goals, statistics and worst-trial tables; writes `<design>.yield.npy` (`-o` moves it); `--save-preset`/`--save-corner` with `--trial` the two writes to the design — §25 |
| `elab` | `.cnl` or `.csch` | elaboration only | the elaborated netlist, for development |

**A run verb takes a SCHEMATIC as well as a netlist, and extracts it in memory** (§14). Any other
document kind is a refusal naming what the path holds — `cli.input.wrong-kind`. It used to be handed
to `CnlReader`, which parsed the JSON as netlist text and reported its first key as a missing cell
name.

Fourteen verbs run no analysis, so none of §3-§6 applies to them and §7's exit codes reduce to 0-or-1:

| Verb | Input | Does | Writes |
|---|---|---|---|
| `convert` | any interchange format; a picture of a layout (§27); a STEP file; a `.c3d` or a cell folder (to STEP); a `.c3d` (to glTF) | one import, one export | the target format; documented in the repo-root `CLAUDE.md`. **A `clay` target is a DIRECTORY**; a STEP source's one target is a new `.c3d`, and a STEP target takes a `.c3d`, a `.clay`, a cell folder or any interchange source; a `.glb` target takes a `.c3d` only, and glTF is never a source — see below |
| `new workspace` | a directory | `WorkspaceCreate.Create` | a `.cws` and, unless `--tech none`, a copied `.ctech` |
| `new cell` | a workspace + a name | `CellCreate.Create` | a cell folder and one empty-but-valid file per `--views` |
| `new view3d` | a cell folder + `--from-layout` [`--name`] | `C3dHierarchy.NewFromLayout` + `CellCreate.WriteThreeDView` | a `.c3d` placing the cell's layout as an instance with View Layout, its 3D setups embedded, each Planar `.cem` with component ports made a 3D setup carrying that list (LCP-6; one note per setup says what came across), and its port labels as ports — Design ▸ New 3D View from Layout (brief-emb-1) |
| `new layout` | a cell folder or `.csch` + `--from-schematic` [`--no-connect`] [`--em-setup`] [`--place U1=x,y[,deg]`]… | `LayoutFromSchematic.Run` (+ `PackagePlacement.Place`) | the cell's `.clay` (and `.wBond`), as Update Layout from Schematic writes it — §49 |
| `new schematic` | a cell folder or `.clay` + `--from-layout` | `SchematicFromLayout.Run` | the cell's `.csch`, as Update Schematic from Layout writes it — §49 |
| `import part` | a component file or folder | `ComponentRead` + `ComponentImport.Import` | a cell folder holding the land patterns and the symbol |
| `import netlist` | a SPICE, ngspice, VACASK, `.cnl` or `define … end` netlist + `--into` | `NetlistImport.Read` + `NetlistImport.Import` (`ImportDefinitions` for a file of definitions only, picked with `--cell`) | a cell folder with a drawn schematic, and `<name>_parts/` beside it |
| `import bump-map` | a table of name, x, y and net + `--into` a cell or a `.clay`; `--on` names the metal, a package's bottom one for its balls | `BumpTable.Read` + `BumpTable.Draw`; `convert <.clay> -o <.csv>` is `BumpTable.Of` + `Write` | bumps in that layout, and the bump type in its technology when it had none |
| `import schematic` | a schematic design file (`.kicad_sch`, EDIF 2.0.0, a binary `.DSN`, or an ABL library, §3) + `--into` | `SchematicImport.Read` + `SchematicImport.Import` | a cell folder with its schematic, and a `<stem>_parts/` folder of symbol cells beside it — §30 |
| `import pdk` | a kit folder + `--into <workspace>` | `PdkWorkspaceImport.Import` | the `.cws` kit reference, and the kit's parametric-cell declaration when it ships one — §34 |
| `import voxels` | a label volume (`.nii[.gz]`, DiscMaterial `.h5`, raw, or a `.node`/`.ele` mesh voxelised) + `--into x.c3d` | `AnatomyImport.PlanVoxels` + `ApplyVoxels` | the volume copied beside the `.c3d` and one `VoxelBody` (sar.md §13) |
| `import surfaces` | closed surfaces (STL, OBJ, PLY) or a folder of them + `--into x.c3d` | `AnatomyImport.PlanSurfaces` + `ApplySurfaces` | each file copied beside the `.c3d` and one `Mesh` per surface, outermost first |
| `check` | a workspace, a cell folder, or one document | the validators that already exist | **nothing** — §10 |
| `explain` | the same, plus `--expr` / `--analysis` / `--ref` / `--cells` / `--layers` / `--extents` / `--nets` / `--footprints` / `--tunables`, and `--setup` and `--object` (one object's resolved appearance) for a `.c3d` | reports what resolution DECIDED | **nothing** — §10 |
| `render` | the same three view documents, a cell folder, a workspace + `--cell`, a `.cdd`, a 3D `.cem`, or a `.c3d` (and its field plots) | draws it with the renderer the GUI draws with | one `.svg` / `.pdf` / `.png` — §13, §13.7 for a data display, §13.8 for a 3D setup, §13.8.1 for a field plot |
| `read` | a result file, or one of circuitRF's own documents | loads it back through the readers the GUI reads through | **nothing** — §11.4 |
| `netlist` | a `.csch`, a cell folder, or a workspace + `--cell` — or any netlist + `--to-schematic` | the extraction the GUI's own Simulate performs, or `NetlistSchematic.Build` / `NetlistImport.Draw` | one `.cnl`, or the text on stdout; a drawn `.csch` — §14, §14.2 |
| `plot` | a result file | builds a one-plot data display and draws it | one `.svg` / `.pdf` / `.png`, and the `.cdd` under `--write-cdd` — §15 |
| `snp` | a Touchstone `.sNp` | reads it through `TouchstoneSource` and composes the S-Parameter Viewer's plots | the file pane on stdout; `-o .svg/.pdf/.png` or `.cdd` — §33 |
| `find` | a directory | enumerates the workspaces, cells, views and analyses under it | **nothing** — §16 |
| `pcell` | `new` a workspace + a name; `check`, `render`, `export` a designed cell's folder; `import` a `.cpcell` + `--into` | `PCellDesign.Create`, `PCellDesignCheck.Run`, `DesignedCellLayout.At` drawn by `render`'s layout path, `PCellPackage.Export` / `Import` — the PCell Designer's own calls | the cell folder; nothing (`check`); one picture (`render`); the `.cpcell`; the imported cell folder — §47 |
| `lvs` | a cell folder, a workspace, a `.clay` or a `.csch` | compares the artwork against the drawing, through `LvsRun.Run` | **nothing** unless `-o` names a report — §19 |
| `recognize` | a `.clay`, a cell folder, a workspace + `--cell`, or a picture (§26.8) | reads the artwork — or the picture — as a circuit, through `ArtworkRecognition` / `ImageRecognition` / `SchematicImageRecognition` | **nothing** unless `-o` (a `.cnl`), `--into` (a schematic), `--parts-out` (the parts table) or `--overlay` (the picture, annotated) — §26 |
| `serve` | `--root <dir>` | a protocol server on stdin/stdout — §11 | whatever the tool it was asked for writes |

**`convert`'s `clay` target is a directory, and a file-shaped path there is a refusal** (R-aut12-4).
An import writes one cell FOLDER per structure plus the technology beside them — which is why `--to
clay` simply stops after the import — so `-o out/board.clay` used to produce a *directory* called
`out/board.clay` with the real `.clay` two levels inside it. Nothing was lost, because the result
document reported the true paths, but a path that names a file and yields a directory of that name is
a surprise nobody is there to notice on a build machine. The `.clay` extension is also how a caller
SAYS clay, so the inference stays and the SHAPE is what is refused, with the directory spelling in the
message. Collapsing to a single file was the alternative and is worse: an import that produced a
hierarchy has no one file to collapse to, so the rule would work for the flat case and discard the
other silently.

**`convert --no-coalesce` keeps a painted pour's individual strokes** (R-rf3-7). A CAM tool may
express a copper pour by PAINTING it with thousands of abutting one-mil scanline strokes rather than
emitting a filled region; the import turns those back into the region they paint, **by default, both here and in the
GUI** — because the region is the shape the renderer, the
mesher, the DRC engine and every writer want, and a layer that arrived as 29,000 strokes is neither
editable copper nor meshable. The flag exists for the one case the default cannot serve: comparing an
import against its CAM source, or chasing an import bug, where the primitives have to arrive exactly
as authored. Either way the import SAYS what it did, per layer, with both counts and the flattening
tolerance — on stderr with the rest of the import's notes, never on stdout, which stays the result
document. The GUI's own switch is Settings ▸ General ▸ Gerber Import; detail and the two counted conditions
that decide it are in `src/Design/RESOLVED.md`.

**`convert --arc-tolerance <len>` is a Gerber source's arc flattening** (designer feedback round 25), the
GUI's Settings ▸ General ▸ Gerber Import value, with the same **1 µm** default. It is how far a chord may stray from
an arc where the import must turn a curve into segments; 0.1 µm, the value before, more than doubled a pour-heavy
ten-layer board for no fabrication benefit. A unit is required (`1um`, `0.5mil`) — a bare number is a refusal
(`convert.args.arc-tolerance`), as every layout length on this CLI is — and the range is 1 nm to 100 µm.

**A label reaching a Gerber target is written by its FONT** (brief-silkscreen-stroke-font.md R-ssf-6). A
stroke-font label — every label's default — becomes D01 strokes through one round aperture of its pen width,
from `StrokeText`, the geometry the canvas draws; it is data in `src/Design`, so it is the same geometry in
every process. A **Sans** label is filled TrueType glyph outlines, as before, and only those depend on the
face a process could load: the "platform default typeface" note is said **only when a Sans label was
converted** in a process without the embedded faces. stderr counts the two separately, and counts any
character the stroke font lacks (drawn as a hollow box) — none is lost without a word.

**`convert <file.hzn> [--design D] -o <cell folder>` writes one 3D design of a Hertzon project as a cell's native 3D view** (HZN-6). The verb is argument parsing and
reporting around `HznConvert.Convert`, the function the Convert to .c3d dialog calls (a source scan holds it). The target is a cell folder, created when absent;
`--design` is required when the project holds several 3D designs (the refusal lists them); an existing `3d/<cell>.c3d` is a refusal unless `--replace`; a material
the workspace technology lacks is reported and written to it only with `--add-materials`, and one of the same name with other properties is a refusal listing both.
The source `.hzn` is never written. A source is a Hertzon project by its `.hzn` extension alone, a damaged one included: by
content, every DXF, GDSII, OASIS or STEP file is "not JSON" too. Detail: `src/Design/RESOLVED.md` §HZN-6; gate
`tests/Ui.Tests/Hzn/HznConvertTests.cs`.

**`convert part.step -o <cell>/3d/<name>.c3d` makes a NEW 3D view from a STEP file** (brief-em3d-68 R-em3d68-7).
`step` is a SOURCE with exactly one legal target, a `.c3d` that does not exist yet; importing into an existing one
is writing its `Step` objects (the format is the contract — `reference topic=c3d` describes every field), so an
existing target is a refusal saying so (a `.step` TARGET is the export, below). The
verb is argument parsing and reporting around `StepImport.Import` — the function the Import STEP dialog calls — and
a comment-stripped scan of `src/Cli` holds that. The dialog's defaults are the verb's: materials by part name,
then by exact colour, else none (a note lists the unmapped parts); a part that is not a closed solid is skipped
and named. What the dialog would ASK is a flag: `--material <part>=<name>` (repeatable; a part is its occurrence
path, product name or object name), `--part <path>` (repeatable; import only these) and `--tech <path>` (the new
document's `TechRef`; otherwise the workspace's default by the usual walk-up). **A product of several solids is one
`Step` object per solid, all gathered in one group named after the file** (brief-em3d-128): `--part <path>#<k>`
selects one solid (a CLI spelling only; the document writes `Part` and `Solid`), `--group <name>` names the group
and `--group ""` makes none — `convert` owns `--group`, which elsewhere narrows a result's cube groups, as `smith`
owns `--at` — and `--list-parts` prints the table, one line per row with its `--part` spelling, colour, match and
name, writing nothing. The JSON result's `stepImport` lists each object with its part, solid, name, material, match
and group. A file's length unit the reader
cannot resolve is a refusal naming it, never a guess — Excellon's rule. A `.step`/`.stp` is recognised by
extension, and anything else by its first line (ISO 10303-21's header) through `DetectSource`, the one classifier
`check` also names a foreign file with. Without the geometry kernel it refuses with the capability's own sentence.

**`convert <x.c3d | x.clay | cell | board…> -o out.step` writes the ELABORATED model as one STEP file**
(brief-em3d-69 R-em3d69-5, D9) — the solids the solver gets, named by their instance paths and coloured by their
materials, in the document's display unit mapped to millimetres (nm, µm, mm) or inches (mil, inch). The verb is argument
parsing and reporting around `StepExport.Export`, the function File ▸ Export ▸ STEP… calls; a comment-stripped scan of
`src/Cli` finds no call into the worker and no STEP text, and the process's file matches the in-process call's byte for
byte but for `FILE_NAME`'s time-stamp. Legal sources: a `.c3d`, a `.clay`, a cell folder (its 3D view, else its layout;
a cell with both is a refusal listing the two and naming `--view 3d|layout`, `render`'s rule) and every interchange
source, imported into a scratch cell first as for every other target — so `convert board.kicad_pcb -o board.step` is
one line. The flags mirror the dialog: `--assembly` (each placed cell a sub-assembly, written once however often it is
placed), `--as-drawn` (every solid whole; the default applies precedence, so the file holds disjoint solids),
`--thicken-sheets`, `--include-airbox` and `--schema ap214|ap242` (AP214 by default). Any of them with another target is
a refusal. Refusals name their remedy: a `.clay` whose stackup cannot place a drawn layer is `Em3dLayoutSolids.From`'s
own sentence, verbatim; a `.clay` with no resolvable technology names `--tech` (never an empty technology — with no
stackup nothing has a height); a model with nothing in it says *nothing to export*; an absent kernel is the
capability's sentence. stdout is the written path, and `--json` records it as an output of kind `step`. A cancelled
export exits 130 and writes nothing: the worker's bytes go to a temporary file renamed into place.

**`convert x.c3d -o x.glb` writes what the 3D view draws as binary glTF** (brief-em3d-111). The verb is
`GltfConvert`: argument checks, the view state headlessly and the report around `GltfExport.Build` (in `src/Render`,
because the scene and its shading normals live there), the function File ▸ Export ▸ glTF… calls. The scene is the one a
freshly opened editor draws — `C3dProblemAssembly.ViewProblem` of the elaboration's solids and sheets, the document's
origin, theme (the workspace's recorded scheme, light) and appearances — and what it shows is the document's: its
`Hidden` objects are left out, and there is no hidden-by-session state headlessly. `--gltf-assembly` and
`--gltf-field <plot>` mirror the dialog; the field is resolved by `render --field`'s own resolution
(`RenderEm3d.Request.FieldSink`), so a plot `render --look realistic` can draw is one `convert` can write, at phase 0,
and a ClipPlane plot is refused (`convert.gltf.field-clip-plane`). The camera is the Look's `Camera` when the document
saves one (framed at `render`'s default 4:3), and none otherwise. **glTF is never a source**: a `.glb`/`.gltf` input is
`convert.gltf.import`, a `.gltf` target is `convert.gltf.binary-only` (D1), and any other source kind is
`convert.gltf.source`. The file matches the dialog's byte for byte with no camera (`GltfExportTests` gate 7); stdout is
the written path, `--json` records it as an output of kind `glb`, and the write goes through a temporary file renamed
into place.

**`convert x.c3d -o x.hzn` writes a 3D view as a Hertzon design, and `--into project.hzn` adds one to an existing project** (HZN-4).
The verb is `HznConvert`: argument checks, the cell-folder lookup (a cell folder means its 3D view) and the report around
`HznExport.FromFile` and `ToNewFile`/`IntoExisting` in `src/Design/Interchange/Hzn`, the functions File ▸ Export ▸ Hertzon Project…
calls (a source scan holds it). `-o` and `--into` are one or the other; `--design-name` names the design (the cell's name by
default) and is the flag a taken name is refused with, since nothing in a project is ever overwritten. Instances are flattened
first as objects named `<instance>/<object>`, a layout instance as built, and the notes say how many; what Hertzon has no word for
is refused as one list, and the file is written through a temporary file renamed into place.

**`oasis` is a sixth stream-and-artwork format, and `--engine native|gdstk` picks a GDSII end's reader or writer**
(brief-oasis-gdstk.md §7d, §10a). Both go through `StreamInterchange.Import`/`Write` in `src/Design`, the two calls the
GUI's File ▸ Import / Export entries make, so `src/Cli` names a `StreamRoute` and branches on nothing else. OASIS is
read and written by the gdstk worker only, so the route of an `oasis` end is fixed; `--engine` applies to a `gdsii`
end (default `native`, D5), and with no `gdsii` end it is refused (`convert.engine.not-gdsii`) rather than ignored. An
`.oas`/`.oasis` path is OASIS, and a file with no telling extension is OASIS when it begins with the
`%SEMI-OASIS\r\n` signature (`StreamInterchange.LooksLikeOasis`, checked in `DetectSource` before the Gerber
classifier). The Export OASIS dialog's options are flags at the dialog's DEFAULTS, never the GUI user's remembered
preference: `--oas-compression 0-9`, `--oas-validation none|crc32|checksum32`, `--oas-standard-properties`; with no
OASIS target they are refused (`convert.oasis.flags-not-oasis`). The dialog's fourth option, shape detection, has no
flag and stays on. Without the worker an OASIS end is refused before anything is read (`convert.oasis.unavailable`, D6).
**The byte gate has no exclusion**: gdstk's OASIS writer writes no timestamp (G0's Q8), so `convert`'s `.oas` equals
`StreamInterchange.Write`'s byte for byte, with the default options and with all three flags set
(`ConvertCliVerbTests.ConvertingAClayToOasis_WritesWhatTheApplicationsOwnExportWrites`). The all-pairs matrix is 35
pairs over six formats — 24 that need no worker, 11 with an `oasis` end under `GdstkTheory` — plus the `--engine gdstk`
rows over every pair with a `gdsii` end.
| `reference` | **nothing at all** | reports what a caller may WRITE: the shipped reference pages, plus four topics generated from the live registries and readers — the component catalogue, the analysis directives, and the `.cdd` and `.ctech` formats | **nothing** — §12 |

**`new` is one verb with a noun, not three** (`brief-automation-3-authoring-verbs.md` R-aut3-13): the
surface has a standing cost, and adding `new schematic` later is a noun rather than a fourth
top-level verb. The three authoring verbs share one rule that decides every default they have —
**whatever the GUI's dialog pre-selects, the verb selects with no flag, and anything the dialog would
have ASKED is a refusal that names the flag answering it.** So `--tech` defaults to the New Workspace
dialog's own pre-selected technology and an unknown id lists the real ones rather than falling back;
`--views` defaults to `schematic`, which is what the GUI's New Cell creates (`3d` is accepted too, and
writes through the same `CellCreate` call the tree's New ▸ 3D View makes); and a source folder
holding several parts is refused with `--cell` / `--variant` / `--list-parts` named, never
resolved by taking the first. They add no import or creation logic of their own: each calls the same
function the GUI's own command calls, which is what
`tests/Ui.Tests/AuthoringCliVerbTests` gates, byte for byte and by scanning the view model's source.

The paths created ARE the result and go to stdout, because a caller's next step is almost always to
read or rewrite one of them — the documents are the interface (`automation-architecture.md` §4), and
there are deliberately no per-primitive edit verbs.

Some flags are pulled out of the argument list before dispatch, so **every** verb takes them and no
verb's own argument loop has to learn about any of them:

| Flag | What it does |
|---|---|
| `--kits <dir>` | makes an externally-supplied device model resolve headlessly, the way opening a workspace does in the GUI. Repeatable. |
| `--trust-kit <dir>` | lets THIS run execute the PCell scripts of the kit whose generator manifest is in `<dir>`, to rebuild the generated cells a layout places — §23. Repeatable. |
| `--python <interp>` | the interpreter a gdsfactory kit runs in for THIS run, ahead of the one its user chose in the application (per user, by module name, never in the workspace) — §34.1. |
| `--workspace <dir \| .cws>` | the workspace a LOOSE schematic (a Known File outside any workspace folder) is run from, as a window's workspace is in the GUI: a cell reference that names nothing is looked for there, last of all (`workspace-and-project-tree.md` §4.5). Ignored for a document inside a workspace. Each instance it decides for is reported — `note:` when the workspace's one cell was used, `warning:` when there were two to choose from — and a path naming no workspace is a refusal. NOT taken for `em`, whose own `--workspace` means the same thing for a `.cem`, nor for `convert`, whose `--workspace` is where imported layers are grafted. |
| `--json` | one JSON document on stdout and nothing else — §3.2 |
| `--only`, `--group` | narrow that document's `result` by cube and group name — §3.2 |
| `--at`, `--range`, `--interp`, `--result` | narrow it by AXIS, or ask for the shape alone — §3.2 |
| `--summary` | report the informational notes as counts rather than in full — §3.2b |

**IPC-2581 is a source of `convert` and never a target** (brief-ipx-4). `--from ipc2581`, a `.cvg` path, or a file
whose root element says so, which `Ipc2581Reader.LooksLikeIpc2581` reads and `DetectSource` asks before the Gerber
classifier. A target of that format is refused (`convert.ipc2581.target`). `--step <name>` names the step, several with
none named is the reader's refusal listing them, and `--list-steps` prints each with its layer and net counts and writes
nothing; both flags on another source are refused (`convert.ipc2581.step-flags`). `--into-tech`, `--crop` and
`--no-coalesce` work as on a board source. The verb holds no sequence of its own: `Ipc2581Import.Import` is the function
File ▸ Import ▸ IPC-2581 calls, a source scan holds that, and the tree it writes is compared byte for byte with the
in-process call. `check` names such a file through `DocumentKinds.Classify` as interchange. A refused or cancelled import
into a folder it created leaves no folder, for every source.

**ABL carries schematics through `convert`, so it never meets the layout readers and writers** (brief ABL-1 R-abl-72).
`src/Cli/AblVerb.cs` answers both directions before the layout flow starts: a source is `AblReader.Read` and
`AblImport.Import` into a folder of cells, a target is `AblExport.Write` from a cell folder, a `.csch` or every cell of a
workspace. A source is found by its root element; a target needs `--to abl`. An ABL source with a layout target is
refused (`convert.abl.target`), and so are the layout and technology flags (`convert.abl.flags`). `--cell` picks one cell
and those it places; `--list-cells` lists them. `--map PART=COMPONENT` (repeatable; `PART=symbol` for no model) is the
dialog's Becomes list, and a part or component nobody has is a refusal. `import schematic` sends an ABL library to the same verb, where `--cell`
picks rather than names, `--list` lists the cells and what each part becomes, and `--port`, `--symbol-cell` and `--codepage` are refused. A schematic
that does not have the nets the file names exits 1 with the cells written, as `import schematic` does.

## 3. The anatomy of a run verb

`hb`, `lp` and `lpp` are the same five steps. A new run verb should be the same five steps.

1. **Read** — `CnlReader.ReadFile` → `(Library, TestBench)`.
2. **Override globals** — each `--set name=expr` REPLACES the variable in `tb.GlobalVariables`, so it
   joins the netlist's own scope and everything derived from it re-derives. An override pushed at the
   engine instead would move one number and leave every expression computed from it stale.
3. **Elaborate** — `new Elaborator(lib).Elaborate(tb)`.
4. **Select the chain** — `SelectTop`, shared by all three (§4).
5. **Dispatch, report, export** — run; print warnings again *after* the run (the engine adds its own
   while assembling and solving, long after elaboration finished); evaluate measurements; print;
   export.

**What `-o` writes: one analysis's cubes in the default group**, `V`, `Pavg`, … with no group. Simulate
writes the same cubes under the analysis's name (`ENV1.V`). The two are not made the same on purpose:
scripts read the CLI's fields by their bare names, and renaming them would break every one. A display
reads both instead: a source it loads takes `DataSet.BindsAnalysisNamesToFlatCubes`, so in a file with no
analysis group of its own, `ENV1.Pavg` resolves as the bare `Pavg` (issue 66). The file holds one
analysis, so the binding is unambiguous, and a file with analysis groups of its own never takes it.

### 3.1 Two channels, and they are not interchangeable

**stdout is the result. stderr is everything else** — progress, per-grid-point and per-query
engine chatter, `[circuitRF]` notes, elaboration and engine warnings, device-worker logs. The split
is what makes `circuitrf lp x.cnl > table.txt` produce a table and still show progress, and it is
why the engines' own `Console.Error` progress lines need no CLI plumbing at all.

**`serve` is exempt, and only `serve`** (R-aut5-2). Its stdout carries the protocol framing, so
nothing else may be written there — ever. The stderr half is unchanged: every engine progress line,
`[circuitRF]` note and worker log still goes there, which is where a client's own logging picks it
up. The guarantee is structural rather than a rule each printer has to remember — `Console.Out` is
replaced with a sink before a single capability runs, and each verb's document is written to a
string (§11.2) — and it is audited rather than assumed, by exercising every exposed capability with
stdout captured and asserting that every byte of it is a protocol frame.

### 3.2 `--json`: the third channel rule, not a per-verb feature

`--json` is available on **every** verb, spelled that way everywhere — not `--format json`, not a
per-verb variant. It changes one thing: **stdout carries a single JSON document and nothing else.**
stderr is untouched, so progress, `[circuitRF]` notes, warnings and refusal sentences all stream
exactly as they did, and a script watching stderr cannot tell whether the flag was passed.

That guarantee is structural rather than a rule each printer has to remember: the moment the flag is
parsed, `Console.Out` is replaced with a null writer and the real stdout is held until the document
is written to it (`src/Cli/JsonRun.cs`). A verb prints its table exactly as before, into a sink.

| | Without `--json` | With `--json` |
|---|---|---|
| stdout | the human table | one JSON document |
| stderr | unchanged | unchanged |
| exit code | §7's per-verb rules | **the same**, and echoed in the document |

**A failed run still emits a document.** The failure is the payload, so a caller never has to tell
"no output" apart from "output I could not parse". `status` is `ok` / `not-converged` / `failed` and
always agrees with `exitCode`, which still follows §7 — including the deliberate difference between
`hb`'s convergence test and `lp`'s.

The shape is one schema across every verb (`RfCore.Export.ResultDocument`):

```
{ "circuitrf": {"version","verb"}, "input": {"path","analysis"},
  "status", "exitCode",
  "outputs":     [ {"kind","path"}, … ],      // every file written — for em, BOTH the .sNp and the .npy
  "diagnostics": [ {"id","severity","message","arguments"}, … ],
  "diagnosticSummary": {"info","warning","error","omitted","full"},   // --summary only, §3.2b
  "result":      { "summary":  …,
                   "shape":    { "groups": { "<group>": { "<cube>": {"kind","unit","elements","axes"} } } },
                   "narrowed": [ {"axis","unit","mode","asked","at","from","to","length","clamped","cubes"}, … ],
                   "groups":   { "<group>": { "<cube>": {"kind","unit","axes","values"} } } } }
```

(`result` also carries `check`, `explain` and `document` for the three verbs that produce one of
those instead of cubes — §10.5 and §11.4.)

- **`input.analysis` is the chain that ACTUALLY ran**, after §4's promotion — not what was requested.
- **`result.groups` mirrors the `DataSet`**; a cube's `kind` decides whether `values` holds numbers
  or `[re, im]` pairs. Numbers are raw, invariant and unrounded: the dB/percent presentation and the
  column widths are terminal concerns and none of them is encoded in the document. NaN and infinity
  are written as JSON's named literals (`"NaN"`), because a loadpull grid genuinely contains NaN
  wherever a point never converged and substituting a zero would turn "no measurement" into one.
- **Every cube carries a `unit`**, and so does every entry in `shape` — see §3.2a.
- **`result.summary`** is `lp`/`lpp`'s one-row-per-grid-point projection — the same one §6.3 prints,
  from the same code (`RfCore.Loadpull.LoadpullResultSummary`), so the table and the document cannot
  disagree. For those two verbs it is the DEFAULT and the cubes are omitted; `--all` adds them.
- **`result.shape` is present on EVERY run and every `read` that produced a `DataSet`**, whether or
  not the values are inline (AUT-9 R-aut9-10). `run sparam` returned its whole result inline while
  `run lpp` returned a written path and nothing else, with nothing in either tool's schema to say
  which a caller would get; the payload rule is still per-verb, but a caller always learns what the
  run produced and can then decide what to ask for. It is O(cubes) rather than O(numbers) — a
  four-port 551-point run's shape is under 2 KB — which is what lets it be unconditional.
- **`--only <cube>,…` and `--group <name>,…`** narrow `result` and nothing else. An unknown name is
  skipped silently, matching `DataSetSubset.SelectGroups`.

#### `--at`, `--range`, `--interp`, `--result` — narrowing by AXIS

`--only` and `--group` narrow by cube NAME, which does nothing at all when the result has one cube.
A 551-point two-port S-parameter run is **173 KB inline** to answer what one entry is at one
frequency. So (AUT-9 R-aut9-9):

| Flag | What it does |
|---|---|
| `--at <axis>=<value>` | one point of an axis, e.g. `--at freq=2GHz`. Nearest grid point. |
| `--interp` | makes every `--at` interpolate between the bracketing points instead |
| `--range <axis>=<lo>:<hi>` | a band of an axis, e.g. `--range freq=1GHz:3GHz` |
| `--result full\|summary` | `summary` returns the shape, units and extents and **no values** |

- **Values carry their own unit**, because a bare `2` could be 2 Hz or 2 GHz and this repo already
  has the run that went out at 2 Hz because a scale was read without its mark. The axis's own unit is
  stripped first and the SI prefix second, so `5mm` is five millimetres on a metre axis and `5m` is
  five metres on the same one. A bare number is taken as already being in the axis's base unit.
- **The axis is located by NAME**, never by position: a sweep prepends one axis per nesting level.
- **A cube that does not HAVE the named axis is left whole** — a `Z0` cube has no frequency axis and
  narrowing by frequency is not a claim about it. An axis **no** cube has is a refusal listing the
  ones that exist (`narrow.axis.unknown`), and it fails the invocation: any file the run wrote is
  still in `outputs` and the shape still comes back, but the caller must not receive the whole
  un-narrowed result under the impression that it answers the question asked.
- **`result.narrowed` says what happened**, per axis: the value asked for, the value returned, and
  whether it was `nearest` or `interpolated`. `--at` keeps the axis at length 1 rather than
  collapsing it, so the point returned is visible in the data as well.
- **`--result`, not `--format`** — `render --format pdf` already exists and means the picture's file
  format. AUT-9 suggested the name `format`; one word meaning two things across two verbs is what a
  caller gets wrong once and forever.

#### 3.2a Every cube says what its numbers are in

The axes have carried a unit since they were written; the values did not. One loadpull-pursuit
result carried `Efficiency` reading 65.84 and `MXE_Eff` reading 0.7087 at the same operating point —
the cube in percent, the scalar as a fraction, with nothing anywhere saying which. Both "format
`MXE_Eff` as a percentage" (0.7%) and "multiply `Efficiency` by 100" (6584%) are one plausible line
of code.

So **`unit` is always present on a cube, and never empty** (AUT-9 R-aut9-3):

- SI symbols as they are written — `Hz`, `V`, `A`, `W`, `Ohm`, `F`, `H`, `S`, `K`, `m`, `s` — and the
  logarithmic units as they are written, `dB` and `dBm`.
- **`%`** for a ratio already scaled to a percentage, **`1`** for one that is not, **`index`** for a
  flag or a count, and **`unknown`** where circuitRF genuinely cannot say — a designer's own
  `measure` expression, most often. `unknown` is an answer; an empty string is not.
- A cube's producer states it (`DataCube.Unit`) where the NAME cannot: `LoadpullPostProcessor.Enrich`
  scales `PAE` from a fraction to a percentage **under its own name**, so two cubes called `PAE` mean
  different things. Where the name IS the answer, `RfCore.Export.ResultUnits`' vocabulary supplies
  it — annotating every cube in the engine would be a large change for a value already determined.
  A stated unit survives the `.npy` and `.mat` round trip.
- **Nothing is rescaled.** The loadpull summary's `columns` and the pursuit's optima each carry the
  unit of the RAW value alongside `consoleScale` and `consoleUnit` — MXE's value is a fraction the
  terminal prints as a percentage, and those used to be one field naming the terminal's unit.

#### 3.2b `--summary`: the notes as counts

`--summary` reports the **`info`** diagnostics as counts by severity instead of in full, and adds
`diagnosticSummary` saying how many were omitted and what returns them. **Warnings and errors are
never collapsed** — a caller that asked for less text did not ask to be told less about what went
wrong — and stderr is untouched either way, so the full account is still on the terminal.

It exists for the Gerber-shaped case (AUT-9 R-aut9-11): those diagnostics are the best-written text
on the whole surface and are not weakened by this; they are simply not the right default payload for
a listing call whose answer is one cell name, which measured **30 KB** over the wire.

**A diagnostic is not emitted twice** (R-aut9-8). A large family here is templated `"{text}"` — the
whole sentence is one substituted value forwarded from a reader or an elaborator — so `message` and
`arguments.text` came out byte-identical on most of them; one Gerber import was ~15 KB of exact
duplication in one response. `arguments.text` is now emitted only when it DIFFERS from `message`.
The rule is by that one NAME rather than "any argument equal to the message", because
`convert.cell.listed` is templated `"{cell}"` and its argument is the ANSWER the caller asked for.

**§7A applies inside the document.** Every diagnostic carries `message` — always
`Diagnostic.Render()`, always English, always culture-invariant — alongside its stable dotted `id`
and its typed `arguments`. **The id is the contract; the message is not.** A caller matching on the
sentence is doing the thing the id exists to make unnecessary, and templates are reworded freely.

### 3.3 An unrecognised option is a refusal, on every verb

`convert`, `new`, `import`, `check`, `explain` and `read` have refused an unknown option since they
were written. The five older run verbs — `sparam`, `dc`, `hb`, `lp`/`lpp`, `em` — dropped one in
silence until 2026-09-05, and **the silence was not the whole cost**: four of the five find their
input by *"the first token that does not start with a dash"*, so the dropped flag's **value** became
the input path. `circuitrf lp x.cnl --maxmix 3` answered `File not found: 3` — a refusal naming
neither the real problem nor the file the caller gave. `dc`, which reads its path positionally,
simply ran without the override and said nothing, which is a run answering a different question than
the one asked.

All five now emit `cli.args.unknown-option` and exit 1. This is the same principle §6.1 already
applies to `--grid` on `lpp`, reaching the case where the option belongs to no verb at all.

**It is also what makes `serve`'s tool catalog gateable.** `ToolCatalog` names a CLI flag for every
argument it advertises, and an argument naming a flag the verb does not read is now a loud refusal on
the first call rather than a swallowed path — which is how
`ServeProtocolAdapterTests.EveryAdvertisedArgument_IsAFlagTheVerbActuallyReads` can be a behavioural
gate rather than a source scan. It found three: `sparam` was advertising `-a` and `--set`, `dc` was
advertising `--set`, `--tol`, `--maxharm` and `--maxmix`, and both loadpull modes were advertising
`--maxmix`.

## 4. Chain selection: dispatch at the SWEEP, never at the inner analysis

`SelectTop(tb, requested, isBase, kindLabel, directiveHint, out why)` picks what runs. The rule it
exists to enforce:

> A `parametric_sweep` wrapping the analysis must be dispatched **at the sweep**. Naming the inner
> analysis runs one point and silently loses the sweep axis.

That failure produces a converged, plausible, complete-looking result for a run the user thinks
swept, so `-a <inner-name>` is **promoted** to its outermost enabled wrapper (with a note on stderr)
rather than being honoured literally. This is not HB-specific — a frequency-swept loadpull is exactly
this shape — which is why one function serves every verb and takes the base-analysis test as an
argument.

Ambiguity is reported, never guessed at silently: more than one runnable chain prints all their names
and runs the first; zero prints whether the netlist declares none or declares one that is disabled.

## 5. Overrides land in the DIRECTIVE, not at the engine

`--maxharm`, `--tol`, `--max-iter`, `--pin`, `--compression`, `--grid`, `--out-grid` all work by
**replacing the analysis directive in the TestBench** (`ApplyHbOverrides`, `ApplyLoadpullOverrides`).
The directive records are `init`-only, so "replacing" means rebuilding the record with every field
copied — verbose, and correct for a reason that is not obvious:

`ParametricSweepEngine` **re-elaborates and re-resolves the inner directive at every sweep point.** An
override handed to a freshly constructed engine would be discarded after the first point of a swept
run, and there would be nothing to see: the sweep would simply run at the directive's own values.

The netlist is the single source both the direct path and the sweep engine read. Put an override
anywhere else and the two paths disagree.

Two path rules follow from where the reader resolves things:

- `--grid` is made **absolute against the working directory** at parse time, because the directive's
  own `Grid=` was already resolved against the `.cnl`'s directory by `CnlReader`. A relative override
  left alone would silently change which directory it is relative to.
- `--out-grid` likewise.

## 6. `lp` and `lpp`

### 6.1 One function, two verbs

Loadpull and pursuit differ only in which directive is dispatched and which overrides apply.
Everything around that — selection, `--set`, measurements, printing, export — is identical, so
`RunLoadpull(args, pursuit:)` is one function. Options that belong to only one of them are
**refused, not ignored**: `--grid` on `lpp` (a pursuit searches for its terminations, it does not read
a grid) and `--out-grid` on `lp` both stop the run with a sentence saying which verb owns them.

### 6.2 `lp` enriches; `lpp` does not

`lp` runs `LoadpullPostProcessor.Enrich` on its result, exactly as `SchematicRunService` does, so a
headless export carries the same derived display metrics (`Pout_dBm`, `Zin`, `IRL_dB`, `AMPM_deg`)
as a GUI run. Without it a `.npy` written here and one written by the GUI would not carry the same
cubes.

A pursuit's follow-on loadpull grid is embedded under the engine's **raw** cube names, matching what
`SchematicRunService` publishes. The console printer therefore reads **both** spellings —
`Pout_dBm`/`Pout`, `Gt_dB`/`Gt`, `Efficiency`/`DE` — and scales the raw fractions to percent. Reading
only one set prints a table of em-dashes for the other, which looks like a run that produced no
figures of merit rather than like a naming mismatch.

### 6.3 What gets printed, and why it is not the cubes

A loadpull's cubes are `[gridPoint × pinStep]`. A 61-point grid driven up in 1 dB steps is a 61 × 30
table **per figure of merit**, and eight of those scroll a terminal without answering the question
anyone runs a loadpull to ask. So the default is **one row per Γ grid point**: where it was, how it
stopped, and its FOMs at the **last converged, non-tickle drive step** — the compression point when
the point compressed, the highest drive it managed otherwise. Reading a fixed drive index instead
would mix compressed and uncompressed points in one column. `--all` still dumps every cube.

A pursuit prints its MXP and MXE optima first, including a **non-converged** one: the engine still
publishes the last termination it looked at, and printing nothing there reads as "the search found
nothing" when what happened is "nothing it tried reached compression".

Swept results are printed **per sweep point**. The grid axis is located by NAME (`gridPoint`), not by
position, because a sweep prepends one axis per nesting level: taking the last axis would read a
two-frequency run as one grid of twice the size with half its rows mislabelled.

### 6.3a Two-tone loadpull

A directive with `ToneSpacing` needs no new flag. `--pin` is per tone, `--set` drives a `ToneSpacing` variable, and
`ApplyLoadpullOverrides` copies the two-tone keys like every other field (the parity test in
`AnalysisClonePropertyParityTests` holds that for any new one). The banner adds "two-tone, Δf = …", and
`LoadpullResultSummary.SummarizeGrid` adds `IM3L`, `IM3U` (dBc) and `OIP3` (dBm) columns only when the cubes exist, so
a single-tone table and its `--json` are unchanged.

### 6.4 `.spl` / `.lpcwave` export

`lp -o out.spl` writes through `RfCore.Loadpull.SplWriter` rather than `DataSetExporter`. These are
the loadpull interchange formats the Data Display reads back, so a headless run can produce a file
the GUI opens as a measured surface. The writers take the **group** holding the loadpull cubes; it is
searched for (`GammaLoad`) rather than assumed, because a swept run leaves the cubes in the sweep's
own group — an unfound group would otherwise surface as "no frequency blocks", which describes the
symptom and not the cause.

## 7. Exit codes

| Code | Meaning |
|---|---|
| 0 | ran, and produced something usable |
| 1 | could not run — bad arguments, missing file, no matching analysis, a refusal, an exception |
| 2 | ran, but did not converge |
| 3 | `opt`: finished, and at least one enabled goal is unmet (§24.3) · `yield estimate`: finished, and the yield is below `--target` (§25.3) |
| 130 | stopped — `em`, `fields`, `render`, `rail`, `smith`, `snp`, `lvs`, `opt`, `yield` and `recognize`, and only when the run was cancelled at a work boundary (§8.4, §28.3, §13.6, §17.5, §18.6, §19.4, §24.3, §25.3, §26.5, §33). All of them write NOTHING on a cancellation |

`2` is deliberately **not** the same test for every verb. `hb` and `dc` fail on any non-converged
solve, and `tran` on a run that stopped before its Stop time (§45). A loadpull grid in which some points do not converge is a normal, useful result — the edge of
a Γ grid routinely will not — so `lp` returns `2` only when **every** grid point failed, and `lpp`
only when neither optimum converged and there is no follow-on grid. A rule that failed the whole run
on one bad point would make the exit code useless in a script.

**`3` exists for one reason** (brief-tuneopt-11 R-to11-3, overview D15; `yield` takes the same table, yield
overview D13). An optimization
that ran to its end without meeting its spec is neither a refusal (1: it could not run) nor a solver
failure (2: nothing converged), and a script must be able to tell all three apart — "the design cannot
meet this" is the answer it asked for, not an error in asking. Reusing 1 or 2 for it would make a CI job
treat a spec miss as a broken invocation, or a broken invocation as a spec miss.

## 7A. The CLI stays English, permanently

**Decided, not assumed.** If the GUI is ever localized, the CLI is not.

Every diagnostic the run services produce goes to two places: the Messages window and this program's
stderr. A localized error on stderr breaks every user's `grep`, every log scraper, and every CI job
that matches on a message — silently, and in a way that only shows up on machines in one country.
So the split is by SURFACE, not by user:

| | Follows the user's locale? |
|---|---|
| GUI display text — status lines, Messages entries, dialogs | yes, when localization lands |
| CLI stdout and stderr | **no, ever** |
| Every file format (`.cnl`, `.clay`, Touchstone, Gerber, DXF, `.kicad_pcb`, …) | no — see `FormatCultureInvarianceTests` |
| The expression language | no — see `expressions.md` §15A |

Mechanically this costs nothing, because of how coded diagnostics are shaped
(`brief-localization-groundwork.md` R-loc-5). A `CircuitRF.Diagnostics.Diagnostic` carries an id,
typed arguments **and an English default template**. The GUI renders it through the one render point
in `src/Ui` — the place a resource lookup would later be inserted. The CLI calls `Render()` and gets
the English template, always, with no lookup and no language setting consulted. Numbers inside a
diagnostic render invariantly for the same reason: `2.5` on stderr must not become `2,5` because of
where the machine is.

This is also why `EmRunResult` carries **both** `Error` (a plain string) and `Diagnostic`. The
redundancy is deliberate: the string is the contract §8 already promises — a refusal stays a refusal,
exit 1 with the run service's own sentence, `Cancelled` exits 130 — and the diagnostic is the
structure the Messages window needs to group, deduplicate and act on it. Neither replaces the other.

## 8. `em`

```
circuitrf em Amp.cem                     # → <workspace>/results/Amp.s2p (+ Amp_em.npy)
circuitrf em Amp.cem -o /tmp/amp.s2p     # explicit Touchstone destination
```

**The verb owns no EM logic.** It resolves two paths, calls `EmSetupResolver.Resolve` and
`EmRunService.Run`, and reports. Which kernel runs, how the geometry is meshed and what is refused all
live in `CircuitRF.Design` and `src/Engine/Mom`, and are the same code the Simulate button drives —
which is what makes "a headless run and a Simulate produce the same file" true by construction rather
than by care.

### 8.1 Both paths resolve by a WALK-UP, and neither is a flag

A `.cem` names a layout; the layout names (or inherits) a technology. Neither reference is stored
absolutely and neither needs an argument:

- **The layout.** `EmSetup.LayoutRef` is relative to the **workspace root** — the nearest ancestor
  `.cws` walking up from the `.cem` — and absolute when it names something outside it. With no
  workspace above it at all, the reference falls back to the `.cem`'s own directory, so a loose `.cem`
  beside its `.clay` works. That fallback is the GUI's own rule, not a headless special case.
- **The technology.** Resolved against **the layout's own parent workspace**, found by walking up from
  the `.clay` (`brief-foreign-documents.md` R-fgn-3) — never against "the current workspace", of which
  there is none here. A `.clay` with a null `TechRef` is the normal case and picks up the `.cws`'s
  `DefaultTechRef`.

The two walks start from different files and can land on different workspaces. That is deliberate: a
`.cem` in one workspace may point at a layout in another, and that layout's layers must be read by
*its* technology.

`--workspace <path.cws>` overrides the first walk, for a `.cem` being run from outside its own tree.
It is never required.

### 8.2 Where the results go, and why `-o` moves only one of them

Without `-o`, the run writes exactly where Simulate writes: `<workspace>/results/`, through
`EmRunService.ResolveSnpPath`. **That path is predictable by design** (R-em-19) so a schematic's SnP
reference stays valid across re-runs — a headless run that minted its own filename would orphan every
one of them, which is why the CLI does not get to choose a default here.

These come out, and they are not redundant:

| File | Holds |
|---|---|
| `<key>.sNp` | S only — the artifact a schematic REFERENCES by path |
| `<key>_em.npy` | the whole `DataSet`, including the diagnostics group (`tline` or `planar`) that makes a wrong answer diagnosable |
| `<key>.fields/` | the per-port field set, when the run keeps one; an EM Field Data block reaches it through the record |
| `<key>.cemr` | how the result was made: the setup, the ports, the sweep, and these files relative to it |

`<key>` is the setup's key, or its Output name (`EmSetup.SnpOutputPathOverride`, the field the EM panel writes), which decides every
file above. **`-o` is not that name**: it is `EmRunTarget.TouchstoneDestination`, a destination on this one run, so the Touchstone moves
and nothing else does, and the record names it by a relative path. A `.sNp` extension typed into `-o` is not doubled.

**One stamp per run** is carried by the record, the `.sNp` (`circuitRF-EM stamp:`), the `.npy` (a `__ResultStamp` cube) and the field
set's manifest, so **a byte comparison of two runs excludes the stamp as well as the write time**: the stamp line of a `.sNp`, and the
same number of bytes in a `.npy`. Files are staged and renamed in the order field set, `.npy`, `.sNp`, record; a run that does not finish
changes none of them.

`explain <file.cemr>` prints the run's settings in the setup's own words and what differs from the setup now; a difference never exits
nonzero. `check <file.cemr>` is an error when a file is missing or from another run; a folder walk skips records, since results are not
kept in history and a clone holds records whose `.npy` is not there. `em --adopt <file.sNp>` writes a record for a result from before
records existed, with `Setup` null, and refuses when no `.npy` matches.

With no workspace above the `.cem`, `results/` is created beside the `.cem` itself. The GUI's own
fallback there is the scratch recovery session, which does not exist headlessly; using the `.cem`'s
directory reuses the fallback its `LayoutRef` already has rather than inventing a third rule.

### 8.2a A 3D setup: `--solver`, and the solver in the path (brief-em3d-7)

```
circuitrf em via.cem                     # Solver3D: Palace → results/via.palace.s2p (+ via.palace_em.npy)
circuitrf em via.cem --solver palace     # this run only; the .cem is not rewritten
```

**The verb is `em`** (owner decision D1): a 3D setup is a `.cem`, and a sibling verb would split one
format's runs in two. `--solver palace|openems` overrides the setup's `Solver3D` in memory for this run
and never writes it back; any other value is refused (`cli.em.unknown-solver`). A 3D setup goes through
the same door — `EmRunService.Run` hands it to `Em3dRunService`, and nothing else calls that — so the
exit codes are this verb's own: a refusal (a missing or unvalidated solver, a 3D problem that cannot be
built, a mesh whose entity check fails) exits 1 with the run service's sentence, a cancellation 130.

**`--device cpu|gpu`** (brief-em3d-136) says where Palace solves, defaulting to `cpu`: headless there is no
preference file, so a build machine states it. It reaches `EmRunService.Run` as an ARGUMENT beside the core cap,
never a `.cem` key, and enters no hash. Any other value is refused (`cli.em.unknown-device`), and `gpu` on a run
that starts no Palace (planar, thermal, openEMS-only, `--component`) is refused rather than ignored
(`cli.em.device-without-palace`). `explain --device` reports the device and the readiness check a run would make.

**`--memory-limit <GB>`** (brief-emi-10 R-emi10-4) lowers the memory ceiling every solver and mesher process of a 3D run
is held to, from this machine's physical memory; it reaches `EmRunService.Run` as an ARGUMENT on `--device`'s terms
(`RunContext.MemoryCeilingBytes`), the GUI filling it from `em_memory_limit_gb`. A value that is not a number, not
positive, or not below physical memory is refused (`cli.em.memory-limit`) with `Em3dMemoryLimit.Refusal`'s sentence,
the one Settings ▸ Solvers shows. A process stopped at the ceiling or below the free-disk floor is a REFUSAL (sources
`memory-ceiling`, `disk-floor`), so it exits 1, not 2: nothing in the solver failed. `--force` lifts the ceiling (owner
decision O2), never the floor. `explain` reports the ceiling and the floor a run would keep, and takes the same flag
(`cli.explain.memory-limit`). The MCP `run` and `explain` tools spell it `memoryLimitGB`.

**`--cores <n>`** is the headless spelling of Settings ▸ Solvers ▸ Cores for this run: it reaches `EmRunService.Run` as the
same argument the GUI fills from `em_max_cores`, so one past this machine's physical cores gets the run's own refusal. Until
it existed a run's memory refusal advised fewer processes and nothing headless could take that advice, since the preference
file belongs to `src/Ui`. The MCP `run` tool spells it `cores`. `solver` reports the count it is chosen against as `result.machine`, and `explain --cores` / `em --dry-run --cores` report the processes a run would start, warning with the run's own refusal. Palace's memory estimate does not follow the count.

**A 3D result carries its solver in its name** (em-3d.md §4.5), so running a second solver on one setup
never overwrites the first: `<key>.palace.sNp`, the `.npy` key `<key>.palace_em`, and a run directory
`results/<key>.palace/` that is **kept** — the `.geo` script, the mesh and its SHA-256, `groups.json`
(named object → Palace attribute), `entities.txt`, `config.json`, both programs' logs and Palace's
`postpro/` — so a run can be repeated by hand. An unchanged script reuses the mesh. `-o` still moves
the Touchstone only. **A planar result's path does not move by one byte.**

**`--solver both` (or `Solver3D: Both`) runs Palace and then openEMS on one generated problem**
(brief-em3d-10), each result landing where it would alone, plus a comparison, `<key>.compare_em.npy`
— `S_palace`, `S_openems`, `dMag_dB`, `dPhase_deg` (wrapped to (−180°, 180°]) and `dVec` = |ΔS|, each
over `[freq, i, j]`, so `circuitrf plot x.compare_em.npy --trace cube=dMag_dB,i=2,j=1` needs no `.cdd`.
Its first `note:` is the summary — the largest S21 and S11 differences and where — followed by what
makes a difference expected on THIS run; the same sentences are in the file, as the labels of the
`compare.Notes` cube. The comparison needs the two frequency vectors equal and refuses otherwise; it
never interpolates. With `-o base` the files are `base.palace.sNp`, `base.openems.sNp` and
`base.compare_em.npy`, and every file written is listed on stdout and in `--json`.
Everything either backend can refuse is refused **before either starts**, naming `--solver palace` or
`--solver openems` when one of them would run. A solver failing mid-run keeps the other's result,
writes no comparison and exits 1; a cancellation keeps a finished Palace result and exits 130.

**`--solver a,b[,c]` compares any set, and `--reference` picks the solver the others are compared
against** (brief-emi-6). The list runs in registry order whatever order it is typed in; the reference
defaults to Palace when it is listed, else the first. `--solver compare` runs the setup's own
`Compare` block (refused on a setup that compares nothing), and `both` stays an alias for
`palace,openems`. A word naming no solver, a solver listed twice, a one-solver list, and a
`--reference` outside the list are each refused before the setup is touched further. A solver that is not
installed, or refuses the setup, is refused before anything runs, naming it and why. Palace against
openEMS writes the comparison file Both always wrote; any other set writes `S_<token>` per solver and
`dMag_dB_<token>`, `dPhase_deg_<token>`, `dVec_<token>` per solver against the reference. The MCP
`run` tool takes the same `solver` and `reference`, and `explain` adds a `compare` block — the
reference, and each solver's runnable or refused state.

**`--solver` on a PLANAR setup is refused** (`cli.em.solver-on-planar`, exit 1, brief-em3d-21): it
chooses between 3D solvers and never makes a setup 3D — that is the `.cem`'s `Solver3D` field. It used
to convert the run silently. **A Palace run prints Palace's own stages on stderr** — `Meshing (Gmsh)`,
`Solving: refinement pass k of N`, `Sweep: sampling · error … → tolerance …`, `Sweep: evaluating
frequencies`, `Reading results` — one row per stage change, and ends with a `note:` summary of what it
cost; **stdout and `--json` are unchanged**. The memory Palace's processes are using is shown by the
panel only (it changes every second, and a terminal row per second is noise). **`--force`** starts a
Palace run whose memory estimate is past 150 % of the machine's, which is otherwise refused before Gmsh
(or, when only the mesh's size shows it, before Palace, keeping the mesh for the forced re-run). It is also
the planar kernel's answer to the panel's Simulate Anyway: a planar run whose memory — the structure plus,
de-embedded, the calibration standards solved beside it — is past this machine's memory, or past
`--memory-limit`, or whose mesh is past the unknown count that memory allows, is refused (exit 1) unless
`--force` is given. `--memory-limit` is the headless spelling of Settings ▸ Solvers, the one memory limit
there is: an EM setup carries none, and no memory limit is ever more than a question.

**A static 3D setup prints a MATRIX, not a point count** (brief-em3d-22). `Problem3D: Electrostatic`
or `Magnetostatic` runs Palace only (openEMS/Both are refused before discovery, and by `check`), writes
`results/<key>.palace_es.npy` (or `_ms`) with cubes `C` + `C_mutual` (farads) or `L` + `L_mutual`
(henries) on axes `Terminal i` × `Terminal j` labelled with the terminal names, and **no `.sNp`**. Stdout
prints the matrix in one engineering unit chosen so the largest entry reads 1–1000 (`Maxwell capacitance
(fF), ground = GND`, then a labelled square), and `--json`'s `data` is the DataSet. Progress on stderr
reads `Solving: pass 1 of 1 (no refinement) · terminal k of N`.

**An eigenmode 3D setup prints a MODE TABLE** (brief-em3d-23). `Problem3D: Eigenmode` runs Palace only
(openEMS/Both are refused before discovery, and by `check`, as is a wave port on either), writes
`results/<key>.palace_eig.npy` with cubes `f` (Hz) and `Q` along `Mode`, plus `Q_ext`/`Q_unloaded` when
the problem has lumped ports and `Participation` [Mode × Domain], and **no `.sNp`**. Stdout prints one row
per mode: its number, f in GHz, Q, Q unloaded (when there are ports) and the region holding most of its
electric energy. A driven setup with wave ports writes its `.sNp` renormalised from each wave port's mode
impedance to its Z0, and the header's port line says so.

### 8.2b A planar setup's mesh for one run: `--mesh Key=Value` (PCM-6)

```
circuitrf em line.cem --mesh BoundaryCells=Band                          # oblique and curved edges meshed as drawn
circuitrf em line.cem --mesh Auto=false --mesh CellsPerWavelength=40     # one rung of a convergence ladder
circuitrf em line.cem --mesh BoundaryCells=Band --dry-run                # the estimate of that mesh
```

`--mesh` sets keys of the `.cem`'s `PlanarMesh` block **for this run only**, `--solver`'s terms: nothing is written back,
the run's notes and `--json` carry `cli.em.mesh-overridden` naming every key set, so a result is never taken for the saved
setup's, and the `.sNp`'s provenance hash already covers what changed. **The keys and values are the file's own** —
`EmSetupPersistence.ApplyPlanarMeshOverrides` writes the block as the file would, sets the keys and reads it back
through the `.cem` reader, so an override means exactly what the same line in the file means and is refused for the same
reasons; `default` clears a key that has one. An unknown key or value is refused (`cli.em.mesh-override`) with every key
and the values it takes, which is how a caller with no other documentation finds them (`reference em-setup` lists them
too). It is refused on a 3D or thermal setup and with `--component`. With `--dry-run` the `check` and `explain` behind the
estimate read the overridden setup. MCP: `run analysis=em mesh=["BoundaryCells=Band"]`.

### 8.3 What goes where, and the three lists

§3.1's split, applied: the summary and the written file paths are **stdout**; progress, the resolved
workspace/layout/technology, and the run's own three lists are **stderr**.

`EmRunResult` separates `Notes` / `Warnings` / `Errors` by what the reader is expected to DO about
each, and the verb prints all three under those labels rather than flattening them:

| Prefix | Means |
|---|---|
| `note:` | the run explaining itself — which kernel ran and why, the mesh's own sentences, RLGC, ports |
| `warning:` | an answer was produced and something in it is NOT what was drawn — a level with artwork dropped, a drawn via discarded, a stale `.sNp` about to be replaced, `cell/separation` past the range it was measured over |
| `error:` | something the user asked for and did not get — a results file that could not be written |

Flattening them into one list is the exact defect the three-list split was introduced to fix, and it
is just as wrong on a terminal as it was in the Messages region.

**Worst first, and the class is DATA** (`brief-em-run-severity-and-check.md` R-emsev-1). Errors, then
warnings, then notes. Grouping alone is half the answer: a run of this shape produces of order
thirty-five lines and a reader works down from the top, which is how three sentences saying a user's
capacitor had been removed from the solve went unread among the core count and the equal-area via
substitution. Which list a line goes on is decided by the `EmFinding.Severity` its PRODUCER attached
— `PlanarExtractor`, `SurfaceMesher`, `PlanarSolve` — never by which list a call site happened to
append to, and never by a `"WARNING: "` prefix in the prose, which nothing downstream can read
without being told the spelling.

### 8.4 Exit codes: a refusal stays a refusal

`EmRunStatus` distinguishes `Refused` / `NoLayout` / `EngineError` / `Cancelled`, and each carries a
written explanation of what is wrong with *this* setup. The verb prints that explanation and exits
non-zero; it never collapses them into "EM failed", because the explanation is the only part a user
can act on.

| Status | Code |
|---|---|
| `Ok` | 0 |
| `Refused`, `NoLayout`, `EngineError` | 1 |
| `Cancelled` | 130 |

**A `.cem` that names a 3D solver (`Solver3D`) is `Refused`** until a 3D backend exists
(brief-em3d-3; briefs 7 and 9 add them), with `em.solver-3d.not-built`: running a planar kernel
instead would write a result for a solver the setup did not ask for. `check` on such a setup builds
the 3D problem (`Em3dGenerator`) in place of the planar preflight, reports `Em3dProblem.Validate()`'s
findings as errors, and names the planar-only fields the setup keeps but does not read, at info.
The layout's stem-paired `.wBond` is part of that problem (brief-em3d-4): its wires' refusals are the
generator's, and a foot overhanging its pad or a metal defined differently by the technology and the
`.wBond` is a warning (`check.em.finding`). An array end more than 25 µm over
its ground plane whose landing is not stated is one too (`check.wbond.landing`, `wbond.md` WB20c), per array.

### 8.5 What the verb does NOT do

- **Create or edit a `.cem`.** It runs one. A setup with no ports, no technology or no signal
  conductor is REFUSED with the sentence the run service already writes.
- **Back-annotate.** Writing an SnP component into a schematic is an editor operation and stays in
  `src/Ui`.

### 8.6 The gate

`tests/Ui.Tests/Em/EmCliVerbTests.cs` builds a real workspace on disk, runs the real `Cli em` process,
and compares the `.sNp` **byte for byte** against what `EmRunService.Run` writes for the same setup —
and asserts the file lands at the same PATH. A tolerance-based comparison would pass just as happily
if the two paths had drifted onto different geometry, a different technology or a different filename,
which are the three failures the project split could plausibly have introduced.

One line is exempt and only one: `EmSnpProvenance` stamps the UTC time the file was written, so two
runs a second apart can never match byte for byte. Everything else does, **including all three
provenance hashes** — geometry, mesh and ports — which is what proves both paths resolved the same
layout, stackup and ports. The `.npy` matches with no exception.

**Any test that launches a verb as a process follows `Engine.Tests`' pattern** (`MatchStampTests`,
which learned it first): a `ReferenceOutputAssembly="false"` project reference on `src/Cli` plus a
`CliDir` assembly-metadata attribute, and the DLL exec'd directly. A nested `dotnet run` starts an
MSBuild inside a `dotnet test` that already holds the build locks and does not finish — silently, with
no CPU and no child process. Drain both of the child's pipes concurrently too: `em` says enough on
stderr to fill that pipe's buffer and deadlock a sequential reader.

### 8.7 A thermal setup (brief-em3d-74)

`circuitrf em x.c3d --setup Hot` runs an embedded thermal setup (`Problem3D: Thermal`) — the same verb, no new one
(overview D2). It goes through the same door, `EmRunService.RunThreeDView`, which hands a thermal setup to
`ThermalRunService.Run` (`src/Design/Thermal`) — the function the GUI's Simulate reaches the same way. What differs
from an EM run:

- **What it writes.** The `DataSet` as `results/<key>.thermal.npy` and the run directory `results/<key>.thermal/`,
  kept: `model.geo`, `model.msh` and `postpro/paraview/thermal/thermal.pvd` (one step per sweep point, Palace's layout
  and encoding). **`-o` moves the `DataSet` only**, as it moves only the Touchstone for EM; the extension is forced to
  `.npy`.
- **What it prints.** Each probe statistic and measure at the sweep's last point on stdout; every cube is in `--json`.
  The energy balance, the solver, its iterations and residual are notes on stderr.
- **What refuses it.** Every error `check` reports for the setup (`C3dThermal`'s one validator), and a missing Gmsh —
  the Palace run's refusal, with the same install offer. `--solver` names an EM solver and is refused on a thermal
  setup. Exit codes as §7.

`explain x.c3d --analysis Hot` reports the size before any mesher runs: the estimated tetrahedra and unknowns, the
solver that count selects (direct below 5,000 unknowns — brief 72's crossover) and the memory.
Gate: `tests/Ui.Tests/ThreeD/ThermalRunTests.cs`.

**A thermal setup driven from a circuit (brief-em3d-79).** A `Currents` entry `{ "FromCircuit": { "Schematic": …,
"Analysis": …, "Instance": … } }` makes `em` run the circuit's HB power sweep first — through `HbCircuitRun`
(`src/Design/Circuit`), the function the `hb` verb calls, with the chain chosen by `ChainSelector`, which moved there
for this — and then the thermal run at every HB point, on the HB's own axes. **`--set var=expr` sets a global of the
CIRCUIT**, before it is elaborated, as `hb` sets it; the thermal setup's own values are the document's. An HB that
cannot run is the refusal, verbatim; exit codes as above. Gate: `tests/Ui.Tests/ThreeD/ThermalCircuitLinkTests.cs`.

### 8.8 How a run ended, and a re-run of a current result (brief-em3d-98)

Every 3D and thermal run leg keeps a **`status.json`** in its run directory (`results/<key>.palace/`, `.openems/`,
`.thermal/`): `State` (`running`, `complete`, `cancelled`, `notConverged`, `failed`), `Started`/`Finished` (UTC), a one-sentence
`Detail`, and the `Pid` that wrote `running`. The run services in `src/Design` write it (`C3dRunStatus`), so `em` and the GUI's
Simulate keep the same record. A leg writes `running` and **removes the previous run's `document.c3d`/`inputs.json`** before the
solver touches the directory, then writes how it ended on every path; its inputs record is kept only when it completed or did
not converge — so a cancelled re-run can never leave the old record reading as current, and a Both run whose openEMS leg is
cancelled still keeps Palace's. `notConverged` is each solver's own signal: openEMS's per-port convergence, Palace's "linear
solver did not converge", the thermal solver's Newton flag.

**`em` never asks before replacing a current result**, as the GUI does. When every leg the run will run already has a
complete, current result (`C3dSolveStatus.AllCurrent`), it prints one stderr line and runs:

```
note: the result for 'EM1' was already current; running again
```

### 8.9 One component's drawn part: `--component` (brief-agent-authoring-overview AA-1)

```
circuitrf em [<workspace dir | .cws | .ctech>] --component "SPIRAL N=3 W=10 um S=8 um Din=100 um" \
             -o L1.s2p [--freq 1GHz:20GHz:1GHz]
```

The "extract this spiral" half of the spiral's hybrid model (owner decision): the closed form is an
estimate, flagged as one, and this is how a caller gets the number to rely on. **A mode of `em`, not a
verb**, because what it produces is exactly what `em` produces — a Touchstone, the `.npy` in the
workspace's `results/`, and the same three-list report (`ReportEmRun`, shared with the `.cem` path).

It owns nothing. The line is read by `CnlReader` and elaborated, so `W=10 um` means what it means on an
instance line; the artwork is the component's own built-in PCell; `ComponentEmExtraction`
(`src/Design/Layout/Em`) puts a port label on every pin — **port n is terminal n**, so the file drops into
the schematic as an SnP in the part's place — and `EmRunService.Run` solves it. The technology is the
usual walk-up from the path (or the current directory), or a `.ctech` named directly; none is a refusal.
`-o` is required — there is no setup to name a default after — and `--freq` is refused on a `.cem` run.

**Two things it refuses rather than answer wrongly.** A component with no built-in generator has no
drawn part. A part whose artwork draws on a layer the stackup does not carry (other than a
`PresentWithLayer` mask) is refused naming the layer: a `TFR`'s film is a sheet resistance, not a
conductor level, and a solve would see two unconnected contacts.

**The mesh is traded for reach, and says so.** `ComponentEmExtraction.ExtractionMesh` is two cells
across the narrowest metal with no edge fan: at the default the shipped 2.5-turn spiral was 20,637
unknowns, past the planar kernel's 5,000 ceiling. The edge-mesh-off warning the run prints is the
trade's own statement (Q reads low). Measured numbers: `src/Design/RESOLVED.md` (AA-1). MCP: the `em`
tool's `component` and `freq` options, with `path` the workspace folder.

### 8.10 `--dry-run` — what a run would cost, before it is started (EMB-5 R-emb5-2)

```
circuitrf em <setup.cem | view.c3d> --dry-run [--setup <name>] [--device auto|cpu|gpu] [--memory-limit <GB>]
```

**It is `check` and `explain` of the same file, in one document**, and computes nothing of its own:
`result.check` carries every refusal `check` would raise and, for a planar setup, the mesh's figures
(`check`'s `em` block: kernel, unknowns, ceiling and verdict, and since this brief `memoryBytes`,
`factorSecondsPerPoint`, `points`, `factorSecondsTotal` and `memory` — `fits` or `past-limit`); and
`result.explain` carries a 3D setup's size rows (Palace's estimate after EMB-4's correction, with its
sentence about imported outlines when they make it low) and the memory limits. One diagnostic,
`em.dry-run.estimate`, restates those numbers in a line, which is what the MCP server sends as an `em`
run's first progress notification (§11.6). The planar factor time is the dense `c·N³` the mesh budget
quotes, or the accelerated solve's near-field factor; the fill is not in it, and Palace has no solve-time
estimate to state. The line gives the factor time a point and no sweep total, and says the fill is not estimated:
the fill, the core build and the calibration standards depend on the geometry far more than on N, and a factor-only
total once read 41 s for a 45-minute run. The run itself states the measured time of a point, and the rest of the
sweep at that rate, after its second point. A 3D setup's size row does give the geometry build's time when it passes a minute,
from the script's outline points, and names Crop to New Cell past ten. It solves nothing and writes nothing; a planar dry run meshes as `check` does.
`--component`, `--bands` and `--solver` are refused beside it (`cli.em.dry-run-needs-setup`): the first
two are not one setup file, and `explain` sizes the setup's own solver. MCP: `run analysis=em
dryRun=true`.

### 8.10a `--mesh-only` — the run as far as its mesh (brief-dfr35-1 R-dfr35-1-5)

```
circuitrf em <setup.cem | view.c3d> --mesh-only [--setup <name>] [--memory-limit <GB>]
```

**It is the run, stopped.** `RunControl.MeshOnly` reaches the Palace leg, which builds the problem, writes the script into the
run's own folder and stages Gmsh exactly as a run does, so it fails where a run would, then checks the entity table and the mesh
(`Em3dMeshCheck`) and returns before any solver. Stdout says the elements, the estimate before meshing and Gmsh's warnings in its
words; `--json` carries them as `em.mesh-only.meshed` and `em.mesh-only.warning`. Exit 0 on a mesh, 1 on a refusal or a mesher
failure (Gmsh's words, the objects named and where they are), 130 on cancellation.

What it does not do: it starts no solver and writes no result, no Touchstone and no `status.json`, so a result already in that
folder keeps its record. The size a solve would need is a note rather than a refusal, since meshing is what was asked; Gmsh keeps its
memory ceiling. A thermal setup stops the same way in `ThermalRunService`, after a circuit-driven one's harmonic balance, since
its currents decide the faces in the script. A planar setup is refused by name (`cli.em.mesh-only-needs-3d`), as is `--dry-run`, `--component`,
`--bands` or `-o` beside it (`cli.em.mesh-only-takes`). A comparison meshes Palace's script; a setup with no Palace leg is refused,
because EMerge meshes inside its own run and openEMS has a grid. `tools/MeshReplay` runs this over a folder of setups.

### 8.11 Component ports: `--component-ports` (brief-emb-1, brief-lcp-2, brief-lcp-5, brief-icp-6)

```
circuitrf em board.c3d [--setup <name>] --component-ports "C1,C2,L2"|"*"
circuitrf em board.cem --component-ports "C1,C2,L2"|"*" [--dry-run]
circuitrf em chip.cem --component-ports "X1/Q3,X2/*,cell:Seg" [--port-at pin|cell] [--dry-run]
circuitrf explain board.c3d|board.cem --component-ports ["C1,C2"|"*"|"X1/Q3,cell:Seg"] [--port-at pin|cell]
circuitrf check board.c3d|board.cem [--component-ports <list> [--port-at pin|cell]]
```

**Spellings (brief-icp-6 R-icp6-1).** A comma list of `"*"` (every placed two-terminal part and every device cell — a kit
device, or since brief-icp-9 a cell whose own schematic places a part with no layout, `EmPartKinds.Of` — never copper the
solver solves), a reference designator or LVS instance path (`Q1`, `X1/Q3`, `@2` for an unnamed placement, `X1/*`
for the first device on each branch under `X1`) and `cell:<name>` (every instance of a cell, by folder or PCell generator
id). `--port-at pin|cell` sets `PortAt` on every entry. Parsing is `ComponentPortSpellings` in `src/Cli`; what each entry
selects is ICP-1's `EmPartPads.Select`, so a spelling means what the same entry means in a `.cem`. A spelling that is none of
these — an empty segment, `*` before the last segment, a character no designator has, `cell:` with no name, `--port-at`
other than pin or cell, `--port-at` with no list — is refused as `em.component-ports.refused`, naming the grammar.

A setup's `ComponentPorts` for one run, in memory only (nothing is written back), as `--solver` is: one gap port across
each named part's own pads on the placed layout, numbered after the drawn ports and named by the part (`! Port[3] = C1` in
the Touchstone header). `"*"` is every placed two-terminal part. A part that cannot be built is left out with a warning
naming it, and the rest run. Two containers, two constructions:

- **On a 3D view** — a `.c3d`'s own setup, or a `.cem` whose LayoutRef names a `.c3d` — each is a lumped port sheet in
  the part's gap, built and verified by `C3dComponentPorts` inside `C3dProblemAssembly.Assemble`. A finished driven run
  also writes `<setup>_cosim.cnl` in the workspace (reported as the `cosim` output), the board's N-port with each part
  from its port's node to ground; a part with no model on the board's schematic is a warning, since the netlist carries
  a placeholder for it.
- **On a layout, planar** — a `.cem` whose LayoutRef names a `.clay` — each is a strip joining the two pads across the
  width they share, cut by an internal delta gap in the middle of the air between the two conductors, built and verified
  by `EmPlanarComponentPorts.Build` (LCP-1). The strip and the gap exist in the solved problem only; the `.clay` is
  never touched. A finished run writes `<setup>_cosim.cnl` as a 3D view's does (LCP-7): the writer reads ports
  (`EmCoSimPort`), so the strip's part stands from its port's node to ground exactly as a sheet's does, and a part
  with no model on the board's schematic is the same warning. With Radiation pattern on and a via in the mesh, no
  pattern is stored and the run's note says the netlist's board block is an SnP for that reason.
- **On a layout, 3D** — a 3D `.cem` whose LayoutRef names a `.clay` — the 3D view's construction, on the 3D view
  New 3D View from Layout would make of that cell, built in memory for this setup alone (`Em3dSetupProblem.Of`, LCP-5).
  Nothing is written. The `.clay` must be saved in a cell and be its cell's layout; a `SolveRegion` beside component
  ports is refused (a placed cell takes the whole layout); and the setup's drawn ports must each build as the generator
  builds them, since a `.cem`'s port cannot be moved afterwards as a `.c3d`'s can. A 3D view solves the copper that is
  drawn, so a board whose ground is only its stackup's refuses its drawn ports there. The run writes `<setup>_cosim.cnl`
  from the in-memory view's ports (`Em3dGenerationResult.CoSimPorts`, LCP-7), as a `.c3d`'s does.

**It owns no construction**: every line comes out of the function the run, `check` and the setup panel's Check call, so
the headless verdict is the GUI's. Which setups cannot take component ports at all is one rule,
`EmComponentPorts.Inapplicable`, and `em`, `em --dry-run` and `explain` refuse by the kept id
(`em.component-ports.refused`): a thermal setup and an electrostatic one have no ports. A magnetostatic setup takes
them: its ports are its current sources.

`explain --component-ports` builds them and walks one line per port — refdes, pads (with their nets), conductors, gap,
width and verdict, plus a 3D port's landings — and with a list builds that list instead of the setup's. It solves
nothing; a 3D one lowers its geometry, a planar one does not even mesh, and its line says "a delta gap across a strip",
because this is where a user or agent sees what was built. `em --dry-run --component-ports` hands the list to that walk,
so the dry run reports the ports a run would build and writes nothing; its `check` half reads the file as it is.
**The pin check (R-icp6-2).** A cut cell instance adds a `cell instance` step (its path and cell, how it was selected —
`by "*"`, `by name`, `by "X1/*"`, `by its cell (Seg)` — and what left the problem: its own shapes, or its box with its size)
and a `cut pin` step per pin: routed with its face (point, width, direction, layer), its port's number and name and its
reference; abutting another cut instance; grounded; a return of other pins' ports; floating; or left out with why. Every
line is `EmCutReport.Lines` over the build's `EmCoSimCut` (ICP-5's record, carried on both builders' ports), so nothing is
recomputed and nothing is meshed for it. With `"*"` on a layout, a copper instance it passed over is listed once as a
`cell instance` step. `--json` carries the same steps.

`check` reports each built port at info and each part left out at warning, a list that cannot be built at all at error:
on a `.c3d` as `check.c3d.port` / `check.c3d.component-port` / `check.c3d.port-refused`, on a `.cem` as
`check.cem.component-port` / `check.cem.component-port-warning` / `check.cem.component-port-refused`, without repeating
the preflight's copies of the same lines. A cut instance's line and each pin that takes no port by design (abutting,
grounded, a return) are info under the same ids; a floating pin or one left out is the build's warning. `check
--component-ports` checks with a list in place of the setup's own (the override a dry run already used). MCP: the `run`
tool's `componentPorts` and `portAt` (analysis `em`), the `explain` tool's `componentPorts` (`true` for the setup's own
list, or an array in the spellings above) and `portAt`, and the `check` tool's `componentPorts` and `portAt`; `ToolCatalogAgreesWithTheParserTests` reads the flag from both verbs' parsers, so neither tool can
lag behind its verb.

## 9. Adding a verb

1. Add the case to the dispatch switch and a line to `PrintHelp`.
2. Follow §3's five steps; use `SelectTop` with your base-analysis test.
3. Put overrides in the directive (§5), not at the engine.
4. Results to stdout, everything else to stderr (§3.1).
5. Pick the exit-code rule that is honest for that analysis (§7) — do not copy `hb`'s by reflex.
6. **Give the structured document its three lines** (§3.2): set `JsonRun.InputPath` when the input is
   known, `JsonRun.Analysis` to the chain that actually ran, and `JsonRun.Data` to the same `DataSet`
   the export writes. Call `JsonRun.AddOutput` beside every "Wrote …", and refuse through
   `JsonRun.Fail(CliDiagnostics.…)` rather than `Console.Error.WriteLine` + `return 1` — a refusal
   that is only prose is a refusal a caller has to parse back apart.
7. **Record every new diagnostic id in `CliStructuredOutputTests.ExpectedIds`, in the same change.**
   An id is a permanent contract and that list is what makes an accidental change visible; a new one
   not recorded leaves `DiagnosticIds_AreTheCommittedSet_UniqueAndCaseDistinct` RED, so the next
   person to run the suite inherits a failure that is not theirs. **This has now happened twice** —
   the `.cdd` arm's four ids, and railRF's `rail.frequency-flags.not-in-this-phase` — which is what
   makes it a checklist step rather than a habit. The obligation runs the same way a row added to
   `DocumentKinds.Classify` obliges an arm in `check` and a case in `explain`.
8. Update this file and the verb list in the repo-root `CLAUDE.md`.

`em` follows 1, 4, 5, 6, 7 and 8 and is deliberately outside 2 and 3: it does not read a `.cnl`, so there is
no chain to select and no directive to override. Its analogue of §5's rule is §8.2's — the one
override it takes lands in the `EmSetup`, not at the run service, for the same reason.

`check`, `explain` and `read` follow 1, 4, 6, 7 and 8, and their §5 analogue is §10's — they run
nothing and they write nothing.

`render` follows 1, 4, 6, 7 and 8. Its §5 analogue is §13's and it is the same one the authoring verbs
have in a different costume: **it owns no rendering.** Every pixel comes out of the three renderers in
`CircuitRF.Render` that the application draws each frame with, so "a headless picture and the GUI's are
the same picture" is true by construction rather than by care — which is what makes §13.6's byte
identity a gate rather than an aspiration.

`rail` follows 1, 4, 5, 6, 7 and 8 and is outside 2 and 3: it reads a `.crail` rather than a `.cnl`, so
there is no chain to select and no directive to override. Its §5 analogue is `render`'s and the
authoring verbs' in one: **it owns no analysis and no rendering** (§17.1). Its §7 rule is `em`'s —
a refusal exits 1 with the run service's own sentence, a cancellation exits 130 and writes nothing.

`reference` follows 1, 4, 6, 7 and 8 and is outside everything else, because it reads no file either
(§12). Its §5 analogue is R-aut6-7: **it transcribes nothing.** The prose half is the authored page,
embedded; the component half is generated from the live registries at every call. A fact typed into
that verb is a fact that will disagree with the code the first time either changes.

`lvs` follows 1, 4, 5, 6, 7 and 8 and is outside 2, 3 and 5: it reads a cell's two views rather than a
`.cnl`, so there is no chain to select. Its §5 analogue is the authoring verbs' and `render`'s in one:
**it owns no comparison** (§19.1). Every finding comes out of `LvsRun.Run` in `src/Design/Layout/Lvs`,
which is the function the GUI panel calls, so "a design that passes headlessly passes when it is
opened" is true by construction. Its §7 rule is `check`'s with `em`'s cancellation on the end: 0 unless
something at or above `--severity` was found, 1 on a refusal, 130 on a cancellation, and never 2.

`serve` follows 1, 7 and 8 and is outside all the rest, because it is not a verb that does work: it is
the one adapter that dispatches to the others (§11). Its §4 analogue is the inversion of §3.1 —
stdout is the protocol and the result goes into a frame — and its §5 analogue is R-aut-1: it owns
no logic at all, so there is nothing for an override to land in.

`convert`, `new` and `import part` follow 1, 4, 6, 7 and 8 and are outside 2, 3 and 5 for the same
reason: they run no analysis. Their §5 analogue is stronger and is the whole of
`brief-automation-3-authoring-verbs.md` R-aut3-1: **an authoring verb calls the capability the GUI's
own command calls, and adds nothing of its own.** A verb that re-implements what a view model does
will diverge from it silently, and the first symptom is a document created headlessly that the
application treats as subtly malformed — so step 2, for these, is "find the function the GUI calls,
and if it is trapped inside a view model, extract it and change the view model to call it too". That
extraction is not optional and it is not a follow-up.

## 10. `check` and `explain`

`brief-automation-4-check-and-explain.md`. These are the two verbs that close a headless client's
loop: it writes a document, asks whether the document is sound, and asks what circuitRF made of it —
without paying for a run.

```
circuitrf check   <path> [--recursive] [--severity warning|error]
circuitrf explain <path> [--expr "<expression>"] [--set var=expr]
                         [--analysis [<name>]] [--ref <relative-ref>] [--setup <name>]
```

**`--setup <name>` chooses which of a `.c3d`'s embedded setups the 3D picture is explained through** (designer
feedback round 11), spelled as `em` and `render` spell it — a view embedding several cannot choose one itself, and
said so by naming this flag, which `explain` did not take until then. An unknown name is refused listing the real
ones; on a `.cem` (its own setup) or any other kind it is a refusal. `render` takes it too, for the same reason.
`--analysis <name>` on a `.c3d` stays what it was: its THERMAL setups' size walk. The air-box line now gives every
face's distance from the content and where it came from — `setup: 2 mm`, `setup: 1.2 mm, 10 % of the content's
extent`, `floor`, `default: 18.74 mm, λ/8 at 2 GHz, the sweep's lowest frequency`, or `default: 4.014 mm, the structure's
largest extent, less than λ/8 at 400 MHz` — where a face that stated
only its boundary used to read `setup` and hide that its padding was the default's.
Gate: `tests/Ui.Tests/Cli/ExplainSetupCliTests.cs`.

**A picture is a kind: `picture`** (brief-img-2 R-im2-6) — `.png`, `.jpg`/`.jpeg`, `.bmp`, `.gif`, `.webp`, and a
named file with a wrong or missing extension by its signature. `check` reports what kind of drawing it reads as
(`check.picture.kind`, or `check.picture.no-drawing` with what was seen) as an INFO and exits 0; `explain` prints the
measurements behind that reading; `find` lists a workspace's pictures with their kinds. All three read through
`ImageSource` and `ImageKind` and nothing past them — `docs/design/image-to-circuit.md` §5.5.

### 10.1 Neither runs an analysis, and neither writes

**R-aut4-1.** `check` on a large design has to be cheap enough to call after every edit, so it stops
at elaboration — which is what answers "do the parameters, expressions and cycles resolve?" — and
nothing here solves a matrix. A check that needs a solve to answer belongs in the run verbs' own
warnings.

**R-aut4-6.** Not a repair, not a re-save, not a cache file. A caller must be able to run either verb
on a read-only tree and on a workspace another process has open. The technology cache is per
invocation and in memory; DRC waivers are read from the `.clay` and never written back;
a `.csch`'s `.cnl` round trip (§10.3) happens as a string.

### 10.2 `check` calls the validators that already exist

**R-aut4-2, and it is the whole design.** The repo is full of validators and they are scattered
rather than missing; what `src/Cli/Check.cs` adds is the WALK and the reporting, never a rule.

| Validator | Where | What it answers |
|---|---|---|
| `CellViewFileValidator.DescribeDefect` | `src/Design/Cells` | is the file the view its extension claims? |
| `CellFolder.ResolvePrimary` | `src/Design/Cells` | primacy — a named primary that is missing, or none chosen |
| `LayoutPersistence` (`LayoutView.LoadFindings`, built by `LayoutLoadAudit`) | `src/Design/Layout` | what reading a `.clay` IGNORED — a key the reader does not know (a warning: a newer file carries some) — and a `Poly`/`Path`/`Curve` with too few vertices to be a shape (an error). The GUI posts the same findings on a fresh load |
| `NameValidator` | `src/Design/Cells` | a cell name the GUI would reject |
| `TechValidation.Analyze` | `src/Design/Layout` | a `.ctech`'s problems, already typed as `TechProblem` |
| `DeviceDrawingCheck.Run` | `src/Design/Layout/PCells` | whether the generators a `.ctech`'s `Devices` and `PartLayouts` name exist — asked of the kit's own script, under §23.3's trust |
| `TechnologyResolver.ResolveForDocument` | `src/Design/Layout` | the technology walk-up |
| `EmSetupResolver.Resolve` | `src/Design/Layout/Em` | a `.cem`'s layout and technology, and its refusals |
| `EmRunService.Preflight` | `src/Design/Layout/Em` | a `.cem`'s EXTRACTION and MESH — everything wrong with a run that is knowable before the first frequency point is solved |
| `CellSymbolResolver` | `src/Design/Schematic` | every cell reference on a schematic |
| `NetExtractor` | `src/Design/Schematic` | naming conflicts — two labels on one physical net |
| `Elaborator.Elaborate` | `src/Core/Elaboration` | parameters, expressions, cycles, node numbering |
| `ChainSelector` | `src/Design/Circuit/ChainSelection.cs` | whether a declared analysis chain will dispatch |
| `DrcPredicateParser` | `src/Design/Layout/Drc` | a `.wasm` rule that will not parse |
| `DrcEngine` | `src/Design/Layout/Drc` | layout design rules |
| `TerminalMap.Validate` | `src/Design/Layout` | which layout pin is which schematic port — a declared map that names a pin the `.clay` does not have, a port outside range, a duplicate, a pin claimed twice, an unmapped port or pin, a map DERIVED by order, or one that cannot be derived at all |

**A `.cem` is extracted and meshed, and never solved** (`brief-em-run-severity-and-check.md`
R-emsev-5). `EmRunService.Preflight` is the first half of `EmRunService.Run` — the same flatten, the
same two extractors, the same registry choice, the same ports, the same mesh — **factored out of
`RunCore` so both call it**, with the solve left off the end. Every finding a run reports is produced
before the first frequency point: on the design that motivated EM-SEV the extract-and-mesh phase is a
second or two and the solve is eleven minutes, and a run that had silently dropped half the drawn
circuit used to `check` clean. It writes nothing, exactly as §10.1 requires, and the findings carry
the severity their PRODUCER attached (`EmFinding`), never one this verb invents.

**A cell's TERMINAL MAP is checked before anyone asks for an LVS**
(`brief-lvs-1-terminal-map.md` R-lvs1-4). `TerminalMap.Resolve` answers "which layout pin is which
schematic port" once, for `check`, for the cell Properties panel and for LVS itself, and it **returns
the ORIGIN of its answer as well as the answer** — declared, the import table, by name, by order, or
nothing. A map derived BY ORDER is a warning on every run that derives one, including an otherwise
clean one: it is a guess that happens to be right most of the time, and a guess that is never
announced is the shape of a wrong answer nobody finds. **A cell with no layout view — which is most
cells — is silent**, because one finding each would bury every real one.

**A rule that exists only in `check` is a rule the GUI does not enforce** — a design would pass here
and be refused when someone opened it. The converse matters just as much and cost a round to find:
see §10.3.

**Every finding is a `Diagnostic`** with a stable `check.` id and the producing validator's own typed
values (R-aut4-4) — `TechProblem`'s `Area`, a DRC violation's rule name, layer and measurement. The
id is the contract; the sentence is not.

**Exit code (R-aut4-5): 0 if nothing at or above `--severity` was found, 1 otherwise.** Default
severity is `error`. There is no `2` — nothing here converges. A check that found warnings and no
errors **exits 0 and still reports them**, because the alternative makes the exit code useless in CI.
Two states are deliberately warnings rather than errors: a cell sub-folder holding several views and
no named primary (`PrimaryState.NoPrimary`, which that enum's own remarks call "not an error"), and a
layout that resolves no technology (`layout-view.md` §2.4's normal, fully-supported state).

**One verb over every document type** (R-aut4-11, R-aut-9). The kind comes from the path — by
extension, and for a directory by what it contains — and an extension circuitRF does not own is
offered to **`convert`'s own classifier**, which reads content, before being called unknown. A GDSII
or Gerber file is reported as interchange rather than as something circuitRF cannot read; it is not
VALIDATED, because there is nothing to validate it against. **OASIS is the exception** (brief-oasis-gdstk.md
§10b): `GdstkImport.Header` opens it in the gdstk worker and closes it, transferring no geometry, and
`check.oasis.summary` reports its cells, counts, grid and `LAYERNAME` names. gdstk parses the whole file on `open`
(its CRC-32 or checksum included), so a damaged file is `check.file.unreadable`, an error, exactly when the import
would refuse it. With no worker it is `check.oasis.no-worker`, a warning: the file is named and was not read.

**A bare `.ccell` is the CELL it declares** (R-lvs1-4d), so `check` on one checks the folder around
it. That one redirection lives in `check` rather than in `DocumentKinds.Classify`, because every other
verb that classifies a path — `render`, `explain`, `find` — takes a cell as a DIRECTORY and would be
handed a file.

### 10.3 A `.csch` goes through the `.cnl` on its way to the elaborator

The GUI's Simulate is `NetExtractor.Extract → CnlWriter.Write → CnlReader.Read → Elaborator`
(`WorkspaceViewModel.WriteNetlist`, then `SchematicRunService.Prepare`), and the round trip is
load-bearing: a schematic parameter is an EXPRESSION, so `BiasTee=on` read straight out of extraction
fails elaboration with "Unresolved name 'on'", while the same value written to a `.cnl` and read back
is quoted by `CnlReader` and elaborates.

`check` and `explain` therefore both read a schematic through `src/Cli/CircuitSource.cs`, which
performs that round trip in memory. Skipping it made `check` report errors the application does not
have — the mirror image of R-aut4-2's rule, and just as bad.

### 10.4 `explain` reports resolution, and shows the walk

**R-aut4-7.** The value is as much in the path taken as in the answer, so every resolution comes back
as a step: what was being resolved, from where, to what, and by which rule.

- **A `.cem` or `.clay`** — the workspace found by walking up, the layout it resolved to, the
  technology and *which* workspace resolved it. The two walks start from different files and can land
  on different workspaces; that is deliberate (§8.1) and is exactly the thing a caller cannot
  otherwise see.
- **A `.cem` also reports its `return plane`** (RP-1, `brief-em-return-plane-1-explicit-ground-layer.md`
  R-rp1-8) — the conductor every port in that run returns through, **its height in µm**, and whether
  it came from R-em-4's inferred rule (the top surface of the highest ground-designated conductor
  below the lowest analysis level) or from the setup's own `GroundStackupLayerName`. It is the
  headless half of the run's "Every port returns through …" note, and before RP-1 the answer had no
  spelling outside a full solve: the panel's own Ground-reference row is bound to the *cross-section*
  readback, which a full-wave run never produces. **It runs the EXTRACTION, not the analysis** —
  geometry and a stackup in, a medium out, no solve, so R-aut4-1's no-solve budget is untouched — and
  it reports what the extraction resolved rather than restating the rule, because a rule restated
  here is a rule that can disagree with the run. The step is absent when the extraction refuses: the
  refusal is a `check` answer, and repeating it here would report a plane the run does not have.
- **…and each port's OWN return, once a port in that run has one** (RP-2b,
  `brief-em-return-plane-2b-port-reference-in-the-layout.md` R-rp2b-9). Since RP-2a a port may be
  referenced to DRAWN metal instead — two cuts at one station, driven against each other, with the
  plane nowhere in its loop — so a mixed run reported through the single plane step alone would say
  the plane was the negative terminal of a port for which it is not. Each port then gets a
  `port N return` step: the plane, or the conductor its return terminal landed on and the point it
  landed at. Read off the resolved `PlanarPort` the extraction produced, for the same reason the
  plane step is: a rule restated in the CLI is a rule that can disagree with the run. **Silent when
  every port returns through the plane**, which keeps an ordinary board's `explain` exactly as long
  as it was — but the moment one port differs, EVERY port gets a row, because the interesting
  question about a mixed run is which ports are which.
- **`--analysis`** — every declared chain, whether it is runnable, which one would dispatch and for
  which verb, and whether a named inner analysis would be **promoted** to its wrapper (§4). For a
  kind that reads one, it also prints the effective **`MarginThreshold`** in dB, or the word `none`
  — the WSProbe stability-margin report threshold (`stability-wsprobe.md` §9.4). The default is not
  written in the document, so it is reported rather than left to be assumed. Chain
  selection goes through `ChainSelector`, the same function the run verbs select with, so the report
  and the run cannot part company. A named analysis that comes back from selection but is not of that
  verb's kind is **not** reported as dispatched: `SelectTop` hands back `owner ?? named`, so
  `lp -a HB1` returns HB1, and calling that "lp dispatches HB1" would describe a run that cannot happen.

  **`runnable` is two claims, not one (AUT-8 R-aut8-8).** The chain has to bottom out in an enabled
  analysis *and* every reference the analysis names by string has to resolve. It used to be the first
  half alone, so a loadpull-pursuit naming a load tuner and a source tuner that do not exist in the
  design came back `runnable: true, dispatched: true, dispatchedBy: lpp`. Whether a thing will run is
  the question this verb exists to answer, and answering it optimistically is worse than not
  answering: the caller acts on the yes, and the refusal it eventually gets is about something it has
  already been told is fine. The references checked are the tuner instance names, the inner analysis a
  sweep wraps, the swept variable, and the variables a tone expression reads — each a lookup against a
  list already in memory, so R-aut4-1's no-solve budget is untouched. When any fails, `unresolved`
  carries one line per failure naming the key and what it pointed at, because "not runnable" without
  **which** reference failed leaves the caller no better off. What is deliberately NOT claimed is
  anything needing a solve: "this bench has no bias source" is a property of the solved circuit, and
  asserting it here would be the same overreach in the other direction.
- **`--expr`** — evaluated in the design's own resolved scope, through the one expression engine
  (`Elaborator.EvaluateInGlobalScope`), never by substitution. The kind is reported, never coerced.
  `--set` applies first, exactly as it does for a run verb (§5).
- **`--ref`** — what a relative cell reference resolves to from that document's directory, its
  three-state result (`resolved` / `not-found` / `primary-missing`), whether it leaves the workspace,
  and whether it only resolved through a recorded move. A model or data FILE a part's `File` names
  (`.cmodel`, Touchstone, Verilog-A, SPICE) resolves instead against the base a run of that document uses,
  and the result names it as `owningRoot` plus the walk that found it (`owningRootWalk`: `model-folder`,
  `workspace`, `host-workspace` or `document-folder`; brief vendorlib-8).

RND-3 (`brief-render-3-query-surface.md`) adds **the three questions a caller has to be able to ask
before `render` is usable** — *what cells does this hold and which views does each have*, *what layers
can I ask for*, *how big is this*. They are options here and not three new verbs (R-rnd3-1): they are
all asking what circuitRF DECIDED, which is what this verb is for, and `serve`'s tool count is capped
deliberately (§11.3).

- **`--cells`** *(a workspace, a folder, or one cell folder)* — every cell reachable from the path
  and, for each, the three views with the file primacy resolved to and the **state** it resolved in.
  It reports the RESOLUTION, not a directory listing (R-rnd3-3): `state` is `CellFolder.ResolvePrimary`'s
  own five-way answer and `defect` is `CellViewFileValidator.DescribeDefect`'s, both of which `check`
  already surfaces, so a cell whose schematic sub-folder holds three files and names no primary is
  **listed with its ambiguity**, not omitted and not silently resolved to the alphabetically first one.
  The enumeration is `CellLookup` — the same one `render --cell` resolves through, so a cell this lists
  is a cell that verb can draw. **`.generated-cells` is excluded by default and `--all` includes it**
  (R-rnd3-4): the project tree hides that folder deliberately, and the name lives once in
  `ReservedFolders`, below the firewall, shared with the tree's own scanner. On a cell folder it
  reports that one cell, in the same shape — which is what makes it composable with `render`.
- **`--layers`** *(a `.clay`, a `.ctech`, a cell or a workspace)* — the resolved technology's layers,
  each with its number/datatype pair, purpose, colour and fill, **and how
  many shapes this document draws on it**. That last field is what makes this worth having (R-rnd3-5):
  a technology defines every layer a process has and a given `.clay` draws on a handful, so a caller
  told only the technology's list will ask `render --layers` for empty layers and conclude the render
  is broken. The count is **hierarchy-inclusive and array-multiplied** (R-rnd3-6), through
  `CellHierarchy.ShapeCountsByLayer` — the same walk `render --json`'s own `layers[].shapes` now uses,
  so the two verbs cannot disagree. On a `.ctech` or a workspace there is no document to count against
  and the field is **absent, not zero**. The technology walk is reported as a walk (R-rnd3-7), and
  where it resolves to nothing that is the answer, with the **fallback palette named** — that is what
  `render` will draw with, and a caller needs to know the colours it gets are not the process's.
- **`--nets`** *(a `.clay` or a cell with a layout)* — the nets a layout names: name, shape count and the layers reached (a
  via adds the two conductors its stackup entry joins), in natural order so `N2` precedes `N10`. **The Nets panel's rows, from
  the one function the panel calls**, `LayoutNets.Of` in `src/Design`, so the two cannot disagree (brief-ipx-1 R-ipx1-3). It
  counts the cell's own shapes and flattens nothing: a net reaches copper inside a placed instance only through the schematic,
  the board netlist or a walk of the flattened copper, and none of those is a list built on every edit. The `nets` step of
  `walks` says what that leaves out. A layout naming no net is an answer and exits 0; a document kind with no layout is a
  refusal naming the kind.
- **`--extents`** *(a `.clay`, `.csch`, `.csym` or a cell)* — how big the document is, **from the same
  function `render --fit` frames on** (R-rnd3-9): `CircuitRF.Render.DocumentExtents`. If the two could
  disagree the number would be worse than useless, because a caller uses this one to compute a
  `--window` for that one. **Base SI with the unit AND the scale named** (R-rnd3-8) — a layout's
  numbers in metres with the DBU scale that produced them, a schematic's and a symbol's as
  `design-units`, said to be dimensionless rather than dressed up in metres. A document with no
  geometry reports `empty: true` **and no coordinates** (R-rnd3-10): `(0,0,0,0)` is a point at the
  origin, which is a different fact and one a caller would happily divide by. `perLayer` is layout-only
  and covers the document's own shapes on the layers that have geometry.

  What this box does NOT carry is the room a FIT adds for marks measured in PIXELS at render time — a
  symbol pin's name and a Fixed-mode ruler's readout, neither of which has a world extent until a page
  size is chosen. That is the stable, zoom-independent answer a zoom-independent verb owes, and the
  `note` field says so.

  **Every box also comes back as a `window` STRING, in the spelling `render --window` accepts**
  (R-aut12-3) — whole document and per layer. The numbers above are base SI, and `--window` refuses a
  bare number, correctly and for a good reason; so until this landed, the one tool that says where the
  content is emitted exactly what the other tool rejects, and every windowed render needed a hand
  conversion. A layout is spelled in the document's own DISPLAY unit (`0um,-3000um,402000um,402000um`)
  and not in metres, because `LayoutUnits.TryParse` — which is what `render` parses a coordinate with —
  reads nm, um, mm, mil and in and **has no spelling for a bare metre at all**, so emitting the numeric
  field's own unit would have produced a string that reads plausibly and is refused. A schematic's and a
  symbol's are bare design units, which is what `--window` takes there.

  The spelling is `LayoutUnits.Spell`, beside the parser it inverts, and **its decimal count is derived
  rather than chosen**: one DBU is `1000 / (nm-per-unit × dbu-per-micron)` of the display unit, so that
  many places resolve a single DBU and one more puts the two roundings an order of magnitude apart. A
  fixed four places silently quantises a nanometre-resolution layout written in millimetres to 10 nm —
  a window off by a hair, which is invisible. The suffix table is `LayoutUnits.AsciiSuffix`, which is
  **not** the display table beside it: that one gives micrometres as `µm`, which the parser does accept
  but which travels through an argument list, a JSON document and somebody's shell on the way back.

- **`--footprints`** *(a `.csch` or a cell)* — per component: **what it states, what that resolved to,
  how many pads against how many ports, and — for a built-in case size — the technology the land
  pattern would be generated against** (brief-footprint-4 R-fp4-4b). Resolution here is two different
  walks chosen by the first four characters of the stored value: `smt:` goes to the case table and is
  GENERATED on demand, anything else is a path resolved against the schematic's own folder exactly as
  a `CellRef` is — so which one produced the answer is reported, not just the answer. The technology
  is named **for a built-in and only for a built-in**, because a generated land pattern resolves its
  copper, mask and silkscreen BY ROLE against it and the shipped technologies disagree about every
  layer key; a cell's artwork is already on disk on keys of its own, and naming a technology beside it
  would suggest it was about to be re-resolved. The pad count is printed **against the port count on
  the same line**, because the pair is the contract and two numbers in two places is how a mismatch
  goes unread. It reads the SCHEMATIC and not the netlist: `Footprint` is dropped before parameter
  resolution (R-fp2-6), so asking the netlist would report every design as stating none. The
  resolution is `FootprintCatalog.Resolve`, the same one Update Layout performs, so `explain` cannot
  describe artwork the application would then refuse.
- **`--tunables`** *(a `.csch`, a cell, or a `.cnl`)* — every value that can be tuned or optimized, at
  any depth (`docs/design/tuning-optimization.md` §2): its key (`R1.R`, `Wline`, `X1.Rbias`,
  `DUT:R3.R`), where it lives and how many instances share it (`DUT · ×2`), its value, and the range the
  setup gives it — or the default range a first activation would — with whether Push can write it and,
  if not, why. Then the keys the schematic's tuning setup names that resolve to nothing. It owns no
  discovery: a schematic's list is `TunableCatalog.Discover` through `DiskCellResolver`, the descent a
  run makes, so the keys are spelled as the netlist spells its cells. On a `.cnl` every global counts as
  a variable and nothing is read-only, because a netlist has no drawing to push into. **An SnP block's
  offset rows (`SNP3.SdB_i_j`, `SNP3.Sdeg_i_j`, 2·N² of them) are folded to its one summary line**
  (`folded: true` in `snp`) unless `--snp-entries SNP3,…|all` (MCP `snpEntries`) names the block — a
  15-port board otherwise listed 450 rows ahead of the parts asked about (EMB-5 R-emb5-9). A `.cnl`'s
  `SpiceModel` lines offer their vendor parts as `C1.Part` here as a schematic's do (R-emb5-13).

The seven questions are **refused together rather than ordered** (R-rnd3-2) — each asks something
different, and a precedence nobody stated would be an invention. `--all` is `--cells`' own modifier and
is refused beside anything else; `--view` is only ever a cell folder's disambiguator, spelled exactly
as `render` spells it, and a cell folder holding more than one view is a refusal LISTING them.

**A 3D `.cem` (`brief-em3d-5`) reports its problem IN ADDITION to the walks above**: the solver and
em-3d.md §4.3's guidance for this geometry (a sentence citing its row, never a change to `Solver3D`),
the operating temperature and where it came from, each conductor's σ at it, every material and where
its values resolved from, every solid and sheet in construction order with its bounding box (a sheet
with the reason it is one), each wire with BOTH loop heights and the level that set its foot length,
the ports with their reference planes, the air box's faces, and the size of the run. Palace's size row
is an ESTIMATE from the Palace section's mesh sizes (`brief-em3d-7`); openEMS's is EXACT, because
`FdtdGrid.Build` is the grid a run writes (`brief-em3d-8`): lines per axis, cells, the smallest cell
and the features that set it, the Courant Δt estimate, steps, memory, every line merge, and the refusal
a run would stop with when the grid would not fit. The air box's `enlargements` list each absorbing
face's PML — the grid grows OUTWARD by that much. An unavailable row says why and is never printed as 0. It starts no process; the gate holds that
with a counter on `Em3dProcessLauncher`. In `--json` the rows are `explain.em3d`, lengths in base SI
with `lengthUnit`/`lengthScale`.

**A `.c3d` also reports whether each setup is solved (`brief-em3d-98` R-em3d98-8).** A **Solved** section, one line per
(setup, solver leg), in the words the editor's setup cards use — the state, whether the run was partial, when it finished,
how long it took, and what changed since:

```
Solved
  'Driven'     FEM (Palace)    Solved 14:32 (18 min)
  'Both'       FEM (Palace)    Solved 14:32 (18 min)
  'Both'       FDTD (openEMS)  Cancelled 14:51: no complete result
  'Lid modes'  FEM (Palace)    Out of date: 'Board.clay' has changed
  'Heat'       thermal         Not run
```

and in `--json` as `explain.solved`:

```
"solved": [ { "setup": "Driven", "solver": "fem", "state": "current", "partial": false, "running": false,
              "endedAs": "complete", "solved": "2026-10-02T14:32:05+01:00", "tookSeconds": 1080 },
            { "setup": "Both", "solver": "fdtd", "state": "notRun", "partial": true, "running": false,
              "endedAs": "cancelled", "solved": "2026-10-02T14:51:40+01:00", "tookSeconds": 95.3 },
            { "setup": "Lid modes", "solver": "fem", "state": "outOfDate", "partial": false, "running": false,
              "endedAs": "complete", "solved": "2026-10-01T09:12:00+01:00", "tookSeconds": 420,
              "staleWhat": "'Board.clay'" } ]
```

`state` is `notRun`, `current` or `outOfDate`; `partial` (cancelled, not converged, failed or interrupted) is independent
of it, because a not-converged result can still be the model's. `tookSeconds` is absent for a run kept before brief 98,
which recorded no duration. **It holds no rule of its own**: every row is `C3dSolveStatus.Of` (src/Design), the function the
editor's glyphs, the tree and the confirmation before a re-run read, against the results root `em` writes (`ResultsRoot`).
It replaced the per-setup `result of setup '…'` walk that brief 87 added; the `inputs` walk stays. `check` does not carry
it (D1): `check` reports soundness, and a result being out of date is not a defect of the design.

**R-aut4-8: `explain` never guesses and never falls back silently.** Where resolution fails, that is
the answer — a diagnostic naming what was looked for and where it was looked, because a caller uses
this verb precisely when something did not resolve.

**R-aut4-9: sweep units are reported with their scale.** `--analysis` prints a sweep's resolved
start, stop and step in **base SI**, with the unit it was stated in AND the scale that got it there.
Reading a mark without its scale has already produced a run at 2 Hz that looked entirely normal.

### 10.5 `--json`

Per §3.2, with `diagnostics` carrying the findings and `result` carrying the report:

```
"result": { "check":   { "root","severity","documentsChecked","errors","warnings","notes",
                         "documents":[{"path","kind","errors","warnings"}] } }

"result": { "explain": { "path","kind",
                         "walks":[{"step","from","resolved","how"}],
                         "analyses":[{"name","kind","enabled","runnable","isRoot","chain",
                                      "dispatched","promotedFrom","sweep"}],
                         "expression":{"expression","kind","text","real","complex","boolean"},
                         "reference":{"ref","from","resolvedPath","state","outsideWorkspace","redirect"},

                         "cells":[{"name","folder","outsideWorkspace","generated",
                                   "views":[{"type","primary","state","candidates","defect"}]}],

                         "layers":{"technology","resolvedFrom","resolvedBy","truncated",
                                   "layers":[{"name","number","datatype","purpose",
                                              "color","fill","shapes","instancesUsing"}]},

                         "extents":{"x0","y0","x1","y1","width","height","window","unit","scale",
                                    "empty","note",
                                    "perLayer":[{"name","x0","y0","x1","y1","window"}]},

                         "nets":[{"name","shapes","layers":[…]}] } }
```

Exactly one of `analyses` / `expression` / `reference` / `cells` / `layers` / `extents` / `nets` is ever
present — the seven are refused together. `walks` is always present, because "which workspace, which
technology" is the context every other answer is read against; `--layers` adds a `layers` STEP to it
carrying the technology and the defined/used counts, so the block below needs no heading of its own.
Coordinates and shape counts are **absent rather than zero** wherever there is nothing to measure or
nothing to count — a zero there would be a claim.

`read` uses the same two halves the run verbs do — `result.groups` for a result file it loaded back —
plus one field of its own for a document returned verbatim:

```
"result": { "document": { "path","kind","text" } }
```

`outputs` is empty for both — neither verb writes a file, and a caller looking for one must not find
one invented.

---

## 10A. The netlist contract: what the reader refuses

**AUT-8.** `check` and `explain` can only be as honest as the reader underneath them, and the reader
used to accept a line and discard whatever it did not recognise. That combination — accept, discard,
report clean — is what made the surface manufacture confident wrong answers about the product: an
out-of-process client wrote up a working component as defective, with a minimal reproduction case,
because nothing in the surface was willing to say which of the two participants was wrong
(`brief-automation-7-mcp-hardening.md` §3).

**The rule is that silence is the defect.** Three things follow from it.

### 10A.1 The analysis directive has a schema, and it is a registry rather than a document

`src/Core/Netlist/AnalysisDirectiveSchema.cs` states every `type=` token and, for each, every legal
key with whether the directive is incomplete without it. `CnlReader` validates against it before any
`TryParse*Directive` sees the line, so:

- an unknown `type=` is refused **with the legal tokens listed** — it used to fall through to a
  `RawDirective` and surface, much later, as *"The document declares no analysis"*, which named
  neither the token nor the problem and cost one exercise eight guesses;
- an unknown key is refused **by name, with the legal keys for that type**;
- **every** missing required key is reported at once, because a caller that must re-run to discover
  the second one pays the full cost of a run for each.

The schema is authoritative about a key's NAME and whether it is required. It is deliberately **not**
authoritative about defaults: the reader's own `GetValueOrDefault` calls still apply those, and a
second copy here would be a second place to change. `NetlistContractTests` holds the two halves in
step — every key `CnlWriter` emits must be one the schema declares (or the application could not read
its own output), and every token the schema declares must produce a typed analysis (or it is a
promise the reader does not keep).

**Aliases are derived, not tabulated.** The schematic serialises the same concepts as
`LpLoadTunerName`, `LpToneExpr`, `LppOutputGridPath` and about twenty more; the `.cnl` spelling of
each is that name with an `Lp`/`Lpp`/`Psa` prefix and an `Expr`/`Name`/`Path` suffix removed. Writing
the rule rather than sixty pairs is what keeps it true after the next key is added — and a key that
would itself be changed by the rule (and so could shadow another) fails a test rather than colliding.

**The tuning directives are the exception that is not refused** (TO-1). `tune`, `preset`, `goal` and
`optimize` have their own table (`AnalysisDirectiveSchema.TuningDirectives`); a key it does not list is a
WARNING naming the key, and the key is kept and written back, because a later version's key — a yield
tolerance on a `tune` line — must survive a round trip through this one. A malformed line is still
refused. `check` then applies `TuningValidator`'s rules (`tuning-optimization.md` §6), reported as
`check.tuning.*`.

### 10A.2 A net count is not a port count

`src/Core/Netlist/InstanceNetContract.cs` states how many nets each primitive's instance line binds.
It is a separate statement from `ComponentModel.PortCount` because **"port" means three different
things in this codebase and none of them is "net"**: a resistor's two ports are its two terminals; a
FET's two ports are (gate,source) and (drain,source), which is three nets; an ideal S-block's ports
take a signal net and a reference net each; a `Tuner` declares one port and takes two nets.

Reading a net count off `PortCount` is how the generated catalogue came to describe `Tuner` as a
one-net part — and a client that wrote it that way got a circuit whose bias tee delivered nothing,
`status: ok`, and Pout at the engine's floor sentinel at all 56 drive points.

The check runs in `Elaborator`, **after** the model is constructed (so a parameterised part answers
from its own resolved parameters) and **before** any node minting or family expansion (so the array
still holds exactly what the line wrote). The ordering matters more than it looks: every family
expansion in that method is guarded by an exact length — `resolvedNodes.Length == 3` and friends — so
a short line did not fail there, it *skipped* the expansion and built a wired-wrong circuit that
simulated to completion.

A model that returns null states no count, and each null is a named exception with a reason: `SnP`
takes N nets or N+1 and `CnlReader.ValidateSnpNets` already says so better; `ExtDevice`'s count is
the provider's external pin count, which is neither fixed per type nor equal to `PortCount`, and
`BuildExternalDeviceNodes` already refuses a mismatch with more detail than a number could carry.
There is no third category: a test walks `ComponentModelFactory`'s registry and fails on a type that
is neither counted nor named.

### 10A.3 One reading of a boolean, and one of an inline unit

`BooleanParameter` is the single reading of a yes/no parameter. There were three, each silent about
what it did not recognise, and two of them disagreed: `BiasTee` accepted the literal `on`, `IsTrue`
accepted the literal `true`, and the Verilog-A op-vars flag recognised four spellings of FALSE and
read everything else — a typo included — as true. **Widening without refusing would only move the
silent boundary**, so both halves ship together: the ordinary spellings all work, and anything else
is refused by name with the list.

`Units.LiftInlineUnit` is the single reading of a unit written inline in an assignment. The `.cnl`
reader lifted only the scaling units and the schematic's VAR path lifted those plus the identity ones,
so `VDS = 48 V` meant a variable in a schematic and a parse error in a netlist while the reference
page documented one rule for both. The rule is now the wider one, and the parse verification the wide
unit table needs — split only when the split turns text the parser rejects into text it accepts — is
what keeps `x = 2 * f` a multiplication rather than two femtoseconds.

---

## 11. `serve` — the protocol adapter

`brief-automation-5-protocol-adapter.md`. A **stdio protocol server** that advertises circuitRF's
capabilities to an external client and invokes them on request. The concrete target is the Model
Context Protocol — a JSON-RPC convention in which a server advertises tools over stdin/stdout and a
client discovers and calls them — but the protocol is the first adapter, not the architecture
(`automation-architecture.md` R-aut-13).

```
circuitrf serve --root <dir> [--kits <dir>]
```

**This is the disposable layer, and it is written to be deleted.** Everything durable was built in
AUT-1 through AUT-4; `src/Cli/Serve/` is five files that translate, dispatch and report, and
removing them takes nothing with it.

### 11.1 It calls the verb — it does not re-implement it

**R-aut-1, and it is the whole design.** A tool call becomes an argument vector and is handed to
`CliEntry.Run`, which is the same function `Program.cs` hands the real command line to. So R-aut-13
— nothing reachable here that is not reachable from the command line, and vice versa — is a
property of the code rather than a rule to remember, and the parity gate compares two documents that
came out of one function.

That is why `Program.cs` is now three lines and `CliEntry.cs` holds the dispatch: a local function of
a top-level program is private to `<Main>$` and callable by nobody. Nothing about the verbs changed.

**The adapter refuses only what it alone can see** — a tool that does not exist, an argument that
belongs to another mode of the same tool, an argument of the wrong JSON type, and a path outside the
root. Everything else is the verb's own refusal, arriving unchanged: `--grid` handed to a pursuit, an
unstated Excellon coordinate format, a source folder holding several parts.

### 11.2 stdout is the protocol, and nothing else may reach it

§3.1's exemption. The real stdout is taken at startup and held for the framing alone; `Console.Out`
is replaced with a sink before any capability runs, and each verb's document is written to a string
through `JsonRun.Sink`. `--json` on `serve` itself is **refused** rather than silently one-or-the-
other: it would have captured the stream the framing needs, and every tool call already returns a
document.

Nothing this program launches can leak there either — every child process it starts (the device
worker, the PCell host, the interpreter probe, the updater) redirects its own stdout to a pipe, which
was checked rather than assumed.

### 11.3 The tool surface

**Seventeen tools, and the count is the point** (R-aut-9). A client that discovers tools up front
carries every description for the whole session whether or not it calls one, so the surface is a
standing cost paid on every interaction. Sixteen come out of `ToolCatalog`'s one table; the
seventeenth, `batch`, is advertised beside them by `HistoryBatch` because it is the only one that is
not a command line.

**`import` and `convert` are two tools because they are two verbs** (2026-10-06). They were one,
`import` with a `what` selector, and that filed every EXPORT — a `.clay` to GDSII, Gerber, DXF,
STEP — under a tool whose name and description say artwork comes IN; the agent docs ended up telling
an agent to export "with `import`". Saving a tool is worth nothing if the capability it holds cannot
be found by its name.

| Tool | Becomes |
|---|---|
| `run` | `sparam` / `dc` / `hb` / `lp` / `lpp` / `em` / `opt` (`analysis=optimize`), selected by an argument — one tool, not seven. `em` takes a `.cem` or a `.c3d`, whose embedded setup `setup` names — every shipped eigenmode example embeds two |
| `check` | `check` |
| `explain` | `explain`, including RND-3's `--cells` / `--layers` / `--extents`, `--nets`, `--footprints` and `--tunables` |
| `create` | `new workspace` / `new cell` / `new view3d` (`what=view3d fromLayout=true`) |
| `import` | `import part` / `import model` / `import pdk` / `import netlist` / `import bump-map` / `import schematic` / `import voxels` / `import surfaces`, selected by `what` (brief-sar-11, brief-schimp-5, brief-gdf-1): every mode brings something in, so an export still never lands here |
| `convert` | `convert` — one import and one export between any two formats, so an export is a `convert` |
| `render` | `render` — **one tool over every document kind**, as the verb is (R-rnd0-4/R-rnd5-2). The kind comes from the path, so there is no selector; making the view type one would advertise three modes where there is one verb |
| `netlist` | `netlist` — the extraction Simulate performs, as a document |
| `plot` | `plot` — one picture out of a result file, with no `.cdd` to author first |
| `find` | `find` — what is here: workspaces, cells, views, analyses |
| `lvs` | `lvs` — one tool over every document kind, as the verb is. **The capability an out-of-process author needs most**: an agent that wrote a `.clay` cannot look at the screen |
| `impedance` | `impedance` — a drawn layout's traces, or (`tech`) the line calculator with nothing drawn |
| `read` | `read` |
| `history` | `history checkpoint` / `list` / `restore` (RC-5, `revision-control.md` §5.3d) |
| `pcell` | `pcell new` / `check` / `render` / `export` / `import`, selected by `what` (brief-pcd-7) |
| `solver` | `solver list` only — which 3D solvers are installed and what each build can do (§22). `install` and `remove` stay off: both download or delete behind a consent that is the person's to give |
| `reference` | `reference` — the same bytes the resources below serve, for a client that does not surface resources to the model |
| `batch` | none. Session state this process holds; see §11.6 |

`ToolCatalog` is one table, and **the JSON schema is generated from the same rows that build the
command line**. A description that says an argument exists and a translation that drops it cannot
happen, because there is one list; adding a flag is one row. Every argument is named after the CLI
flag it becomes.

**Two option kinds exist for `render` alone and both are about confinement.** `PathRepeat` is a
repeated flag whose items are files (`--data a.npy --data b.npy`), which no existing kind was.
`PathOrName` is `--theme`, which is genuinely two things: a theme NAME resolved through a chain of
directories the server root has nothing to do with, or a `.ccolor` file the caller points at.
Confining the first would turn `dark` into `<root>/dark`, which resolves to no theme at all; not
confining the second would let a client name a file outside the root and learn from the refusal
whether it exists. The split — an extension, a separator or a root means a path — is
`Render.ResolveTheme`'s own, one step earlier, and each end names the other.

A third, `StrMap`, arrived with `layerColors` (R-aut12-1) and is about SHAPE rather than confinement:
a JSON **object** of layer name to colour, emitted as the flag repeated once per entry. An object
because that is what the thing is, and a client made to assemble the `=` itself will eventually
assemble it wrong; repeated rather than comma-joined because the KEY is a layer name a technology
author chose, and one containing a comma would split into two names that resolve to nothing. The verb
takes both spellings, so a person at a shell still writes one quoted list.

`--only` and `--group` are reachable as tool arguments (R-aut5-6) — reading is the expensive
direction, and a client that receives eight full loadpull cubes when it wanted one number is the
failure mode this whole series is about.

**`--kits` is the operator's, not the client's.** It is one of the flags taken before dispatch, so
`circuitrf serve --root <dir> --kits <dir>` registers the resolver for the whole server and every
`run` resolves an externally-supplied device model with it. It is deliberately not a tool argument: a
kit folder is installed software rather than design data, it lives outside the root by nature, and
letting a client name one would be the server pointing at an arbitrary directory on its say-so.
**`--trust-kit` is the operator's for the same reason, and more so** (§23): `serve --trust-kit <dir>`
holds for the life of the server, and no tool advertises it — a client granting itself permission to
run a kit's scripts is the one thing that permission exists to prevent. What a client CAN do is let
the server ask its USER, through MCP elicitation — §23.3.

**Both of `reference`'s arguments are OPTIONAL positionals**, which no other tool has. Its
no-argument form is the topic LIST, which is a real answer rather than a usage error — so `topic` is
absent from the schema's `required`. Because argv is positional, an argument given with an earlier
one missing is REFUSED rather than promoted into the empty slot: `{"type": "MLIN"}` with no topic
would otherwise have asked for a topic called `MLIN`, which is a different question answered in
silence.

### 11.3b The one argument that is NOT a flag: `render`'s image attachment

**R-rnd5-4.** `attachImage` is advertised on `render` and becomes no command line at all. It is the
single deliberate exception to "every argument is named after the CLI flag it becomes", and it is
carried in its own list (`ToolSpec.Adapter`) rather than as a flavour of `ToolOption`, so the
invariant stays checkable by reading: everything in `Modes` becomes argv, and the only things that do
not are there.

**Why it has no CLI spelling and must not get one.** A command line writes the file and the person
opens it. A protocol client may have no way to read the path it was handed — and an agent that cannot
*see* the picture it asked for has gained nothing over `--json`. So it is a property of the ENVELOPE,
not of the render.

Three constraints, and they matter more than the feature:

- **The same bytes the verb wrote, read back — never a second render.** §11.1 applies to drawing most
  of all: the adapter attaches the file `outputs` names and decides no viewport, no page and no
  format. `ServeProtocolAdapterTests` decodes the attachment and compares it to the file on disk.
- **Opt-in, and capped at `ToolCatalog.AttachmentCapBytes` (4 MiB).** The number is derived from
  §13.4's measured table, not from taste: a real six-layer board is 1.4 MB as a PNG and 23.5 MB as an
  undecimated SVG, so the cap admits every raster this verb plausibly produces and refuses exactly the
  case where the caller should have narrowed. Base64 adds a third on top, which is why the cap is on
  the file rather than on the frame. **Over it, the answer is the path plus a diagnostic naming the
  size and what would narrow it** — never truncated and never dropped in silence, because a client
  that asked for a picture and got nothing with no explanation simply asks again. **The schema says
  so too** (AUT-10 R-aut10-5): stating the cap's behaviour only in the result leaves a caller that
  asked for bytes and got a path working out why from a note it may not have read.
- **Each format is attached as itself or not at all.** A `.png`/`.svg` is `image` content; a `.pdf` is
  an embedded `resource` with a `blob`, because a PDF is not an image. It is never transcoded to make
  it attachable — that would be the adapter making a rendering decision.

**The document is untouched, always.** Everything the attachment produces is an ADDITIONAL content
block, so block 0 stays byte-identical to what `circuitrf render --json` writes and §11.7's parity gate
keeps meaning what it means. The cap's diagnostic rides as its own text block rather than as a
diagnostic inside a document the CLI would not have written it into.

**Nothing here becomes a resource** (R-rnd5-5). §11.3a's rule is that a resource is right for a
standing catalogue whose bytes do not change. A rendered image is per-call and ephemeral, and
advertising one would mean advertising a URI whose content depends on arguments the URI does not
carry.

### 11.3c The server's `instructions` carry one worked example

**AUT-10 R-aut10-5.** `initialize` already said the three things a client cannot learn from a tool
schema — the formats are the interface, every path resolves under the root, nothing deletes. It now
SHOWS them once as well: create a workspace, write a six-line `.cnl`, `check`, `run`, `read`, in
about fifteen lines, with the three sentences a client most often needs after that (nets come before
the first `Key=value`; `nets` is not the symbol's pin count; `render` does not take a `.cnl`).

Most of what the exercise behind this series learned by trial and error is in that sequence, and a
worked example is the one form of documentation a client does not have to know to go and ask for. It
is ~1 kB per session against `tools/list`'s 20 kB, which is the proportion that makes it worth the
standing cost. **The example is a real one** — it was written out and run before it was written down.

**A second, shorter paragraph names the 3D EM half** (2026-10-07). Nothing else in the instructions
mentioned a `.cem`, so an agent could learn that circuitRF solves cavity and package resonances only by
spotting `Eigenmode` among `Problem3D`'s values in a 54 kB format topic. It says `run analysis=em` takes
a `.cem` or a `.c3d`, lists what each `Problem3D` returns, names the two format topics, and points at
`solver` for whether this machine's Palace can do it — about 600 bytes.

**A third names the optimizer** (brief-tuneopt-11 R-to11-6): five steps — `explain --tunables`, write
`tune` (one complex example, `tune mag(ZL) …`), `goal` and `optimize` lines, `check`, `run
analysis=optimize`, `read` the `.npy` — and the three topics that hold the grammar. About 650 bytes.

### 11.3a Resources — the cheaper channel for the same bytes

The server also declares MCP **resources**, one per reference topic — the generated ones
included, so `circuitrf://reference/analyses`, `.../data-display`, `.../technology`, `.../layout`,
`.../em-setup` and `.../wbond` are advertised
beside the authored pages — at `circuitrf://reference/<topic>`. This is the correct channel for the reference surface: a resource
costs a URI, a title and a size until it is read, where a tool description is a standing per-session
cost. Each entry advertises its `size` in bytes for the reason the CLI's own topic list prints one —
a list that hides the cost makes the cheap topics and the expensive ones look alike.

**A document format's field tables travel once** (EMB-5 R-emb5-12): `reference <format> --json` returns
the page with its tables as `topic.text`, and `--tables schema` (MCP `tables`) returns them as
`reference.schema` beside a text holding the preamble alone — both at once was the whole field list twice.
The `schematic` page expands every type it names, `src/Core`'s tuning model included (`TunableEntry`,
`OptimizationGoal`, `StatSpread` …, through `DocumentSchema.Format.Descend`), with a working `Tuning`
example.

**Both channels return the same bytes**, because both translate to `reference <topic> --json` and
hand back what came out of `CliEntry.Run`. The `mimeType` is `application/json` rather than
`text/markdown` for exactly that reason: the payload is the verb's own document with the page inside
it, not a second encoding of the page. `ServeProtocolAdapterTests` compares a resource read against
the CLI's document byte for byte, which is R-aut-13 applied to the resource half.

`circuitrf read` is deliberately NOT the vehicle. Its `path` is confined to `--root` (§11.5) and a
reference topic is not a file in the client's tree; overloading it would put a non-path through a
path-confinement check, which is the kind of exception that makes a security boundary stop meaning
one thing.

### 11.4 `read` — the verb the tool table needed

`read` is the inverse of a run verb: a `.npy` through `DataSetImporter`, a Touchstone through
`TouchstoneIO` plus `DataSetBuilder.FromSnp` — **the same pair the GUI's own source library reads a
file with** — and one of circuitRF's own documents returned as its own bytes, because the formats
ARE the interface (`automation-architecture.md` §4) and a round trip through a reader and a writer
would hand back something that differs from disk wherever the reader is lossy.

It was added because R-aut-13 required it: the tool table has a `read` in it, and a tool with no verb
behind it is exactly the privileged adapter that rule forbids. It writes nothing, for `check`'s
reason (§10.1). A directory is refused rather than walked — what a workspace holds is what `check`
and `explain` answer — and an interchange file is refused NAMING `convert`, since half those formats
are binary and handing back a GDSII stream as a JSON string would be an encoding decision this verb
has no business making.

**A `.wasm` assembly-rule module is refused for the same reason** (AUT-10 R-aut10-5). It is one of
circuitRF's OWN document kinds, so it fell through to the text path and came back as whatever its
bytes decoded to, with nothing saying so — a plausible-looking string, which is the failure class
this surface exists to remove.

**Its declared path kinds are audited against what it accepts.** The schema omitted `.cdd`, which
this verb has always taken; an out-of-process client found that by trying it. A schema that
under-promises costs a caller exactly what one that over-promises does, because a client believes it
either way, and `ServeProtocolAdapterTests` is where that stays true.

### 11.5 What it refuses

**R-aut5-8. The server runs with the invoking user's authority, and it constrains itself in one
place.**

- **A root is required at startup**, and every path a client names resolves under it — a relative one
  against the root, since the client cannot see the server's working directory. A path that escapes
  is a **refusal naming the root, never a silent clamp**: clamping runs a different operation than
  the one asked for and says nothing about it. Symlinks are resolved on both sides and at **every
  level of the path**, not just its last component — `ResolveLinkTarget` answers about the item it is
  called on, so asking it about `<root>/link/file` reports "not a link" and the escape goes straight
  through. **The refusal also says where the caller CAN write** (EMB-5 R-emb5-5): it names
  `<root>/.circuitrf-scratch`, created the moment the refusal names it, so an agent with a temp
  directory of its own has a place for a render or a result that the server will accept.
- **No shell and no arbitrary process launch.** The device-worker and PCell paths still start their
  own; nothing new becomes launchable because a client asked.
- **Destructive operations are refusals, not confirmations** — and by omission rather than by a
  filter: there is no tool that deletes, and no capability below writes outside the paths it chooses
  itself. There is no user at the other end to confirm with. A client that wants a file gone deletes
  it itself.

### 11.5a `--print-config` — the configuration, written by the thing it configures

`serve --root <dir> --print-config` starts nothing. It prints the `mcpServers` JSON that starts
*this* server and exits. The command is `Environment.ProcessPath`, plus the entry assembly as the
first argument when that is the `dotnet` host, because the executable's full path is the part people
get wrong by hand and a client's `PATH` is often not their shell's. The root and every `--kits`
folder are written absolute (a client starts the server from a working directory of its own), and
the root goes through `PathRoot.Open` first, so a configuration naming a missing root is refused
rather than printed. stdout carries the JSON alone, so it redirects cleanly into a file, and the
Claude Code `claude mcp add` line goes to stderr. `--json` beside it is refused
(`serve.args.print-config-json`), because what it prints is already JSON. The gate launches the
printed command exactly as a client would, from an unrelated directory, and requires it to answer
`initialize`.

### 11.6 Progress, cancellation, two lanes and jobs

**Two lanes** (EMB-5 R-emb5-1). The tools that write nothing a design reads back — `find`, `check`,
`explain`, `read`, `reference`, `solver`, `render`, `plot` (`ServeJobs.ReadOnlyTools`), and
`resources/read` — run on a pool of three threads; every other tool keeps the one serial worker
every call used to share. So a sub-second `check` of a `.cnl` is never queued behind a sixteen-minute
`check` of a board's `.cem`, or behind a run, while two runs writing the same result files, or two
meshers each taking most of the machine, still cannot overlap. What made one worker necessary was the
verbs' process-wide state, and it is per call now: `JsonRun`'s collectors live in a state each call
gets from `JsonRun.Isolate()` (an `AsyncLocal`, so a verb's own parallel work sees its call's state);
`RunHost`, `--kits`/`--workspace` and the per-invocation kit grants are `AsyncLocal` too; `Console.Out`
is silenced once by `serve` and never set again by a call; and the shared symbol caches a check or a
render fills are concurrent. **The reader loop never blocks on either lane**: `notifications/cancelled`
and `ping` have to be answerable while a run is going, and a run that cannot be cancelled is one a
client times out on and retries, doubling the cost of the run it gave up on.

**Jobs.** `run … async=true` (and `check … async=true`) answers at once with a job id on its own lane;
`job action=status id=…` reports its state, the stage it is in (the same message a progress
notification carries), the run's own counters, elapsed time and, where the run counts its work, an
estimate of the time left at the rate so far; `action=cancel` stops it at its next work boundary;
`action=result` returns **the same result the synchronous call would have returned** — the same
object, built by the same function and stored rather than sent. `status` with no id lists every job.
Jobs are the server's state: they last as long as it does and are not persisted. Without `async` a
call behaves exactly as it always did. `async` is an adapter argument (`ToolSpec.Adapter`), like
`attachImage`: it has no CLI spelling, because a command line that exits after one call has nothing to
hold a job in.

**What a progress notification says** (R-emb5-4): the stage, then the stage's own size where it has one
(`testing 1,240 row(s) against the metal — 310 of 1,240 row(s)`), then its live figure — a solver's
memory, Gmsh's node count, the near-field factor's columns (EMB-2 R-emb2-6, EMB-4 R-emb4-5) — so an
agent can see which part is slow and cancel. **An `em` run's first notification is its estimate**
(R-emb5-2): the server runs `em --dry-run` on the same argument vector first and sends its
`em.dry-run.estimate` line, so a client that did not ask for one still sees what it committed to. It
is made only when someone is listening (a progress token, or a job), and it costs what `check` of the
setup costs — the planar extract and mesh, or the 3D lowering — which a run repeats; a solve is
minutes against that.

Cancellation and progress both go through **the same `RunControl` the `em` verb already uses**
(`RunHost`), so cancellation lands at a work boundary and progress counts leaf units exactly as that
type's contract describes. A client that sends a progress token is sent `notifications/progress`; one
that does not is not sent notifications it never asked for. A cancelled run answers with **130**, the
code §7 already gives a run stopped at a work boundary, and it writes nothing — a cancelled run
abandons its result rather than publishing a partial one.

With no host installed, `RunHost.Control` is null and every engine takes the same optional argument
it always took, so a command line behaves exactly as it did.

### 11.7 The gate

`tests/Ui.Tests/ServeProtocolAdapterTests.cs`. For every tool, the document that comes back through
the server is compared **byte for byte** against the one `circuitrf <verb> --json` writes. Two things
are normalized and nothing else: the adapter RESOLVES paths, so the CLI side is given the resolved
path; and a verb that CREATES something cannot create it twice, so those two calls are given
different destinations and the destination is substituted out. The stdout audit, the three
root-escapes, the lifecycle and the cancellation are in the same file.

### 11.8 A server outlives an update — or says so and leaves

`serve` can run for hours out of an installation the GUI then updates (AUT-13 R-aut13-4). **Measured on
macOS, not assumed:** a `serve` whose single-file bundle was exchanged under it (`renamex_np`
`RENAME_SWAP`, which is what the updater does) went on answering `check` — every assembly it needs was
already loaded — and failed `run` with *Could not load file or assembly 'NumFlat'* and `history` with
*… 'System.Diagnostics.Process'*. The runtime reads a not-yet-loaded assembly out of its executable BY
PATH, and after the exchange that path is a different file (the same finding `src/Ui/RESOLVED.md`
records for the GUI's own update hand-over). The same family reaches Linux if an `app-<ver>` directory
a server runs from is reclaimed; Windows cannot delete a running executable's folder.

A server that answers some calls and fails others with a missing-file message is worse than a dead
one: a client concludes the TOOL is broken — AUT-7 §3's false defect report, by another road. So
`InstallationGuard` records the executable's size and write time at start, and before every
`tools/call` and `resources/read` asks whether it still matches. If not, that call gets a JSON-RPC
error **−32001** naming the reason, the sentence goes to stderr, and the server exits 1. The client's
next launch of the same command runs the new version, because the path it launches is exactly the one
the update replaced. Everything the guard runs is CoreLib, and `Changed` is called once at construction
so it is prepared while its whole closure is certainly loaded. Under `dotnet CircuitRF.Cli.dll` the
guarded file is `dotnet` itself, which never changes, so the development server never trips it.

Gate: `InstalledCliTests.Serve_AnswersAndLeaves_WhenItsInstallationChangesUnderIt` (replaced and
removed). The exchange itself was measured by hand, with a structurally different second bundle — two
builds whose assemblies sit at the same offsets make the swap invisible, which is how the first run
of that measurement came back clean and wrong.

## 12. `reference` — what a caller may write, before it writes it

`check` tells a caller that what it wrote is wrong. `explain` tells it what circuitRF made of what it
wrote. Neither tells it what it is **allowed** to write — the primitive type names, how many nets each
takes, what its parameters are called, what a unit suffix means, where a `define … end` block goes.
A client that cannot spell `MLIN` is blocked before `check` can help it.

**And the failure is quiet.** A netlist naming a type that does not exist fails at elaboration with a
sentence about an unresolved name; a component given a plausible-but-wrong parameter name resolves to
that parameter's default and simulates, producing a converged, complete-looking, wrong answer. That
second one is the same class of failure `explain --analysis` was built for.

```
circuitrf reference                     # the topic list, with each topic's size in bytes
circuitrf reference netlist             # one topic, as its own text
circuitrf reference components          # the catalogue
circuitrf reference components MLIN     # one primitive
circuitrf reference analyses            # every analysis directive and every key it takes
circuitrf reference analyses sparam     # one directive
circuitrf reference data-display        # the .cdd format, generated from the reader's own type
circuitrf reference technology          # the .ctech format, likewise
circuitrf reference layout              # the .clay format
circuitrf reference em-setup            # the .cem format
circuitrf reference wbond               # the .wBond format
```

It takes no path, reads no file and writes nothing — the only verb here about no document at all,
which is also why it is not a mode of `explain`: every `explain` answer is anchored to a path.

### 12.1 Two halves, and they are different in kind

**The prose topics are AUTHORED.** They are the pages under `docs/user/src/reference/`, embedded in
`CircuitRF.Design` as plain .NET `EmbeddedResource` items and read through
`Assembly.GetManifestResourceStream` — never Avalonia's `AssetLoader`, which throws with no live
platform. `ShippedTechnologies` is the precedent and its header names the trap this follows: **the
`<EmbeddedResource>` item and the class ship in the same commit**, because a class shipped without its
resources compiles, enumerates nothing and reports nothing.

The `.csproj` references the authored files **in place** rather than copying them into the project — a
copy is a file that will be edited on one side only and nothing will report it — so the embedded bytes
are the authored bytes, and `ReferenceCliVerbTests` compares them. The YAML front matter and the docs
factory's `{{…}}` placeholders are stripped **at read**, not at build, which is what keeps that
comparison possible.

**The component catalogue is GENERATED**, at every call, from `ComponentModelFactory` (the `.cnl`
tokens), `ComponentTypeRegistry` (parameters, defaults, units, visibility, meanings, category, search
terms) and `SymbolPortDefs` (the terminals, in the order a netlist line writes their nets). It
transcribes nothing. `DocTables` renders the documentation tables *from the same `ComponentCatalog`*,
because the page and the machine answer must be one computation or they will disagree the first time
one is changed.

**There is no third thing.** No grammar, no schema, no BNF: a hand-written grammar in the adapter
would be a second description of `CnlReader` that drifts from it silently, which is the exact failure
this whole series exists to prevent.

**Three more topics are generated the same way** (AUT-10). `analyses` is read from
`AnalysisDirectiveSchema` — the table `CnlReader` itself validates against — so every `type=` token,
every alias, every key, its default and whether it is required come from the thing that enforces
them. `data-display`, `technology`, `layout`, `em-setup` and `wbond` are read by REFLECTION from
`DataDisplayConfig`, `CtechFile`, `ClayFile`, `CemFile` and `WBondIo.WBondDocument`, the types their
readers deserialise into, with each field's default taken off a freshly-constructed instance, and a
polymorphic list (a layout's shapes) expanded into every kind with the `$type` value that selects it.
Each carries an authored preamble — what the format is for, and a minimal
example that was written out and run — and everything after the preamble is generated.

**What the generated half deliberately will not say is what a field MEANS.** A `.ctech` type carries
no per-field summary the walk could read, and an invented meaning is worse than none — R-aut6-8's
rule, applied to a format instead of to a parameter. The prose chapters (`stackup.html`,
`data-display.html`) answer that half.

### 12.2 The topic set is curated

Reading is the expensive direction (`automation-architecture.md` R-aut-10) and a client pays for every
byte, so what ships is the authoring critical path: `netlist`, `expressions`, `units`,
`measurements`, `pins-ports-terms`, `sdd`, `file-formats`, and `component-notes`. **`cli.md` is
excluded deliberately** — at 54 kB it is the largest page of them all, and a protocol client already
has every verb's schema from `tools/list`, so it is the one page it needs least.

The generated topics follow: `data-display`, `technology`, `layout`, `em-setup`, `wbond`, `analyses`,
`tuning`, `goals`, `optimizers`, `components`. **`tuning` and `goals`** (TO-1) print the four tuning directives from
`AnalysisDirectiveSchema.TuningDirectives` — the table the reader checks their keys against — each with a
worked example that is a complete netlist `check` passes as it stands. **`optimizers`** (TO-7) prints the
algorithm registry (`OptimizerAlgorithms`) — the same entries the optimizer reads its option defaults
from — with an id not built yet marked "not in this build". The five formats are here because they are documents a client must WRITE and that
`create` does not make (or makes only empty) — `layout`, `em-setup` and `wbond` are the authoring
surface for EM and wirebond runs, and the one `docs/design/em-3d.md` §4.6 extends to 3D — the
exercise behind this series got a plot only because an unrelated `.cdd` happened to be on the machine
to copy from.

The topic list carries each topic's size **as served**, in bytes, so a client choosing between a
4.4 kB page and an 84 kB one can choose.

**`components` is the catalogue; the prose page about components is `component-notes`.** The two
answer different questions — the catalogue says what may be WRITTEN, the page says what it MEANS —
and they cannot both hold the same name. The machine answer keeps the plain one.

### 12.3 A symbol's pin count is not a netlist line's net count, and the catalogue says both

**This was the origin of the series' worst finding** (AUT-7 §3, AUT-10 R-aut10-2). The catalogue
published the SYMBOL's pin count under the heading `nets`. They differ wherever a terminal is
implicit on the glyph — a `Tuner` draws one pin and its instance line binds two, and so do `Port`,
`Term`, `Vdc` and `IProbe` — and they differ for an `SDD` by construction. A client wrote
`Tuner:T1 n1 Z[1]=50 BiasTee=on Vbias=48` from the catalogue's own description, got a bench whose
bias tee delivered nothing with `status: ok` and Pout at the engine's floor sentinel at every drive
point, and reported the component as broken. The model was correct.

Each entry now carries **two** facts under two headings:

```
Tuner
  nets: 2                     <- what the .cnl instance line binds
  terminals: 1  1             <- what the symbol draws
```

`nets` comes from `InstanceNetContract` — the same table the elaborator refuses a wrong count with
(§R-aut8-4), so the catalogue and the reader cannot disagree. It is **measured**, not written down:
`ForToken` constructs the type at three port counts and asks `Expected` of each, so three equal
answers is a fixed count and a progression is a rule with its multiplier and intercept read off the
measurement. Four tokens no measurement can reach (`SnP`, `wBond`, `ExtDevice`, `VerilogA`) state a
sentence instead, each because the rule genuinely is not a number.

**The parameter that sets a variadic count is the NETLIST's spelling, which is not always the
symbol's.** The parameter panel calls an SDD's port count `NumPorts`; a `.cnl` line spells it
`SddPortCount`. The catalogue prints the first against `terminals` and the second against `nets`,
which is exactly what is true of it.

The note against a symbol-less type used to end "…and nothing below the UI firewall states how many
nets its instance line takes." **That caveat was the defect, not a disclaimer of it**, and it is
gone: the count is stated for those types like every other, and what such a type is genuinely
missing is the palette's defaults and its pin names.

### 12.4 A port count that is not fixed is reported as not fixed

Several primitives are variadic: an SDD's and a `Z_Port`'s and an `SnP`'s port count follow
`NumPorts`, a Verilog-A model's follows `Pins`, the ideal switch's follows `Throws`, a wBond's follows
the arrays it places. Printing a *default* where the answer is *"it depends, and here is what on"* is
the `sweep-unit-scale-and-mark` failure class — a number that is plausible, specific and wrong, with
nothing reporting it. So those report `determinedBy` and no count, and the terminals they do carry are
labelled with the port count they were listed at.

**Nothing constructs a parameterized model to ask it for a TERMINAL count.** And nothing reads
`ComponentModel.PortCount` anywhere: that is the model's port count in the MNA sense and is not the
number of nets an instance line writes — a current probe reports 1 and takes two nets, a FET reports 2
and takes three, a 2-port SDD reports 2 and takes four. `SymbolPortDefs` is the contract
`NetExtractor` emits nets by, so it is the one that answers the terminal question; `InstanceNetContract`
answers the net one (§12.3), and it DOES construct — from a minimal parameter set that the three-point
probe proves cannot have moved the answer, which is a different thing from reading a count off a model
built out of invented values.

### 12.5 The mismatch is part of the answer

`ComponentModelFactory` keys on the `.cnl` token; `ComponentTypeRegistry` keys on `SymbolKind`; and
`EngineReference` bridges them without being total in either direction. **Five** `EngineReference`
targets have no factory entry (`GND`, `MEAS`, `Pin`, `SpiceModel`, `VAR` — three of them are not
components at all, which is the answer for them) and **seven** factory types no `EngineReference` maps
to (`Chain`, `ExtDevice`, `I_nTone`, `SemiC`, `Short`, `Term`, `V_nTone`). A type in the second list is
placeable in a `.cnl` and has no palette metadata; one in the first is drawable and will not
elaborate. Both are things a client needs told, so the catalogue emits both with a note, never the
intersection.

### 12.6 The gate

`tests/Ui.Tests/ReferenceCliVerbTests.cs` for the verb, the embedded set and the catalogue;
`tests/Ui.Tests/ServeProtocolAdapterTests.cs` for both protocol channels. Every catalogue assertion is
made against the live registry rather than a committed list — a golden of all 68 primitives would pass
forever after somebody froze it.

`tests/Ui.Tests/GeneratedReferenceTests.cs` for AUT-10's three: **every stated net count is the count
the reader binds** — asserted by writing the instance line and elaborating it, one net short and one
net long as well, not by comparing two functions in one file; **every `type=` token and every key the
generated analyses topic lists is one the reader accepts, and vice versa**; and **every topic the index
lists resolves, is non-empty, and is the size the index promised**. The two format topics' examples are
extracted from the served page and parsed, because an example that does not work is the failure the
topic was written to prevent.


## 13. `render` — the one output the command line did not have

`brief-render-2-render-verb.md`. circuitRF could already run, check, explain, convert and author
headlessly. It could not SHOW anything: a client that had just authored a layout had no way to look at
what it made, and neither did the person reading its report.

```
circuitrf render <path> -o <out.svg|.pdf|.png> [options]
```

**One verb over every document kind**, with the kind inferred from the path through
`src/Cli/DocumentKinds.Classify` — the same function `check` and `explain` infer with (§10.2). There is
no `render-schematic`.

### 13.1 It owns no rendering, and that is the whole design

`SchematicRenderer`, `SymbolEditorRenderer` and `LayoutRenderer` are ~7,000 lines of measured, tuned
Skia that already draw every frame the application shows and already produce the SVG and PDF on its
clipboard. RND-1 moved them into `CircuitRF.Render`, below the firewall, precisely so this verb could
CALL them rather than resemble them: a CLI that re-implemented any of it would drift, and the drift
would be invisible, because a picture that is *plausible* is indistinguishable from a picture that is
*right*.

What `src/Cli/Render.cs` contains is argument parsing, viewport arithmetic, refusals and reporting —
which is what `src/Cli/Authoring.cs` already established a CLI verb is allowed to be.

**A layout's labels draw in the stroke font unless a label says Sans** (brief-silkscreen-stroke-font.md). The
stroke font is plain data in `src/Design`, so a stroke label rendered here is the same picture the
application draws, with no typeface to install; only a Sans label depends on the embedded faces
`RenderTypefaceInstaller` loads.

### 13.2 What it takes, and what it refuses to guess

| Input | Resolved by |
|---|---|
| a `.csch`, `.csym` or `.clay` | directly, **including one that belongs to no workspace** |
| a cell folder | `--view`, or the sole view it holds; primacy is `CellFolder.ResolvePrimary`'s answer |
| a workspace | `--cell <name>`, resolved by the same walk `explain --cells` reports |

**An orphan document is a first-class input, not a degraded one.** A `.clay` with no workspace above it
resolves no technology, renders on the fallback palette exactly as the layout editor does with an
unresolved technology, and says so as a NOTE. A caller rendering a bare `.clay` handed to it by a
converter already knows there is no workspace; calling that a warning teaches it to ignore warnings.

Everything a dialog would have ASKED is a refusal naming the flag that answers it (R-rnd0-6): a cell
folder holding three views lists them and names `--view`; a workspace with no `--cell` says so, because
rendering "the workspace" is not a picture of anything; an output extension this verb does not write
lists the three it does; a layer the technology does not define names `explain --layers`, because a
misspelling that was silently skipped is indistinguishable from a layer that is genuinely empty.

**`-o` is required and there is no picture on stdout.** A binary there would break §3.1's contract that
stdout is *the result* in a form a caller can read, and `--json` has to be able to co-exist with the
write. The extension picks the format exactly as `convert` infers one from a path; `--format` overrides.

### 13.3 The viewport, and the unit rule

```
--fit                      the whole document, with --margin (default 0.10 — Zoom to Fit's own)
--window <x0,y0,x1,y1>     an explicit world-space rectangle
--center <x,y> --span <w>  a centre and a width; height follows from the output aspect
```

The three are **refused together rather than ordered** — `explain`'s rule for its own three questions.
A precedence nobody stated is an invention.

**On a layout, every coordinate carries an SI unit and a bare number is a refusal.** `--window
0,0,500,300` could mean DBU, micrometres or millimetres; those are three pictures six orders of
magnitude apart and all three are plausible, and the picture that comes back from the wrong one is a
plausible picture of the wrong thing. This is `sweep-unit-scale-and-mark`'s failure class exactly, so
the refusal prints what it would have accepted and does not guess. A schematic or symbol takes bare
numbers, because its coordinates ARE dimensionless design units — and the `--json` document says
`"unit": "design-units"` rather than leaving a caller to assume metres.

**The requested window is honoured exactly and an aspect mismatch is LETTERBOXED** — never cropped and
never stretched. A caller that asked for a region and silently got less of it than it asked for has no
way to notice. The resolved window, after letterboxing, is in the document.

**What is fitted is the PAINTED box, not the stored one.** A label's stored bbox is its anchor, an EM
port paints a width bar and an arrow beyond it, and an instance's extent resolves through its cell.

That measurement lives in **`CircuitRF.Render.DocumentExtents`**, not in this verb, because
`explain --extents` reports the same box and the two must not be able to disagree (R-rnd3-9). It hands
back TWO: the document's own **zoom-independent** box, which is what the `--json` document reports as
`extents`, and that box **solved for the marks measured in pixels at render time** — a symbol pin's
name, a Fixed-mode ruler's readout — which is what a fit is framed on. On a document carrying neither
they are the same box, which is most of them.

### 13.4 Size, resolution and detail

```
--size <W>x<H>   device pixels for png, points for svg/pdf. Default 1600x1200.
--scale <n>      raster multiplier. png only; a refusal on svg/pdf, which have no pixels to multiply.
--dpi <n>        the same number spelled relative to 96. Refused together with --scale.
--detail full | screen | <pixel budget>
```

| `--detail` | Means |
|---|---|
| `full` (default) | every level-of-detail tier off. What is stored is what is drawn. |
| `screen` | the tiers engage exactly as they would on a canvas at this zoom — what a user sees. |
| `<n>` | the pixel budget; `LayoutRenderDetail`'s octave bucketing still applies and the effective tolerance is reported. |

**The default is `full` and it is a deliberate cost.** Measured on a board matched to
`LayoutRenderDetail`'s own import (3,284 shapes, 764,032 vertices), whole board at 1600x1200: an
undecimated SVG is **23.5 MB in 1.44 s**; the same picture at `--detail screen` is **6.2 MB in 0.36 s**.
The PDF is 9.6 MB against 2.6 MB. A PNG barely moves (1.4 MB against 1.0 MB) because a raster's size is
set by its pixels, not by the geometry behind them. The verb reports the vertex count and the file size
it produced, so a caller finds this out from the answer rather than from a 23 MB file.

`--detail` is layout-only and is refused on a schematic or a symbol, whose renderers key their own LOD
on zoom rather than on this. `PathCache` is null on this path — one-shot render, nothing to persist
across frames — which is what every existing export already passes.

### 13.5 Layers, colour and what is off by construction

```
--layers <a,b,...>       render only these        (layout only; refused on a schematic or symbol)
--hide-layers <a,b,...>  render everything except these
--fit-layers <a,b,...>   frame the fit on these; draw everything
--layer-colors <name=#rrggbb[aa],...>   how a layer draws, for this render only. Repeatable.
--theme <name|path.ccolor>   --variant light|dark   --background opaque|transparent
--grid                   default off      --no-rulers   default: whatever the document says
--outline-text           svg only: text as glyph outlines (also on plot); refused on png and pdf
--no-metadata            svg and pdf of a layout, schematic or 3D view: without the drawing's data block
```

**An SVG or PDF of a layout or schematic carries the drawing's data** (brief-vector-picture-data VPD-1, 2): the visible
shapes, their GDS numbers and the cells, or the components, pins, wires and net labels, as JSON in the SVG's `<metadata>` or attached to the PDF as `circuitrf.json`.
`LayoutPictureData.Build`, `SchematicPictureData.Build` and `PictureDataCarrier` (`src/Design/PictureData`) make it, after the picture is finished, so
the drawing's own bytes are the ones `--no-metadata` writes. Over 10 MB it is left out whole
(`render.metadata.too-large`, a warning), and the file keeps the head marked `"omitted":"size"`.
A 3D view's block (`ThreeDPictureData`, VPD-6) is the camera and the page's scale only: its objects are its stackup, which `render` never writes.

**`convert picture.svg -o <target>` reads it back** (VPD-4), from an SVG, a PDF, an EMF or a ZIP document holding one; `--picture <name>` chooses when
a document holds several, and without it that is a refusal listing them. A layout is an import like any other source, its bond wires a `.wBond`
in the cell (a warning when the target is not cells). A schematic goes only to a folder, its cells linked by name from the workspace around it.
A 3D view goes to a folder too; outside any workspace its materials get a `.ctech` of their own beside the cell, and inside one those the
technology lacks are a warning.
`PictureDataReader`, `PictureLayoutImport`, `PictureSchematicImport` and `PictureThreeDImport` do it, as File ▸ Import ▸ Drawing from Picture… does.

**`--outline-text` replaces each `<text>` with the outlines of the glyphs it names**
(`SvgTextOutliner`, in `src/Render`, beside `SvgFontNormalizer`). Skia's SVG device writes live
`<text font-family="IBM Plex Sans">`, and a viewer without that family substitutes a face of its own
without a word: the defect is invisible on the machine that wrote the file. Skia's own SVG canvas has a
convert-text-to-paths flag, but SkiaSharp 3.119 exposes only the flagless
`sk_svgcanvas_create_with_stream`, so the conversion runs on the finished document, as the font repairs
do. Each run's face is resolved through `SvgFontNormalizer.Resolve` to an embedded face, and each glyph
comes from `SKFont.GetGlyphPath` at the x Skia wrote for it. **A family that is not embedded stays as
text and is a warning, never a guess.** Every other attribute moves to the replacement `<g>`, so outside
the text the file is byte-identical to the plain one, and the gate (`OutlineTextTests`) checks exactly
that. It is refused on png and pdf rather than ignored: a PDF already embeds its fonts.

The default is **every layer**. A `.ctech` carries no visibility (brief-layout-layers-panel.md): which
layers a layout shows is each user's own view state, kept in the `.cwsuser`, so a headless picture never
depends on anyone's view settings. **The selection is applied to a CLONE of the resolved
technology, never to the cached one**: `TechnologyCache` hands back a shared instance and flipping
`Visible` on it would leak into the next render in the same process, which is not hypothetical because
`serve` runs many calls in one. That is the class of defect that only appears on the second call.
**All four of these flags go through that one clone** — `TechnologyLayerSelection.WithLayers`, in
`src/Design` — in a single pass, so a colour predicate reads the technology's own definition rather
than whatever a first pass left behind.

**`--fit-layers` exists because `--fit` frames what is DRAWN, and that is the wrong knob for one real
case.** The framing rule is not new and is now stated: `DocumentExtents.LayoutBox` gates on
`LayerDef.Visible`, which is the same flag `--layers` / `--hide-layers` write on that clone, so hiding a
layer takes it out of the framing as well as out of the picture. What the exercise hit is a Gerber
import whose drill-map fabrication drawing sits far outside the board and, framed with everything else,
shrinks the board to a fraction of the page — and hiding it is a *different picture* from the one that
was wanted. `--fit-layers` narrows the framing without narrowing the drawing. It is refused together
with `--window` and `--center/--span`, which state the frame outright, and refused when the layers it
names draw nothing, because framing on nothing is not a page. The `--json` layer report carries
`framed` per layer when it is in force, and omits it otherwise — "framed on everything drawn" is the
ordinary rule and reporting it per layer would read as a choice somebody made.

**`--layer-colors` is a RENDER-time override and writes nothing.** A Gerber import assigns the six
copper layers near-identical colours, so a copper overlay is unreadable; before this the only route was
to hand-edit the generated `.ctech`, which is changing the design to change a picture of it. The names
resolve through the same map `--layers` resolves through — a layer the technology does not define but
the document draws on is nameable under exactly the generated `L<layer>/<datatype>` name `explain
--layers` prints for it — and an unknown name, or a value that is not a colour, is a refusal rather
than a skip. **An eight-digit colour sets the layer's FILL OPACITY, not the colour's alpha**:
`LayoutRenderer` builds its `SKColor` from R, G and B alone at all four of its call sites and takes the
alpha from `LayerDef.FillOpacity`, so an override that wrote the alpha into the colour and stopped
would parse, report itself as applied, and change nothing in the picture. The layer report carries each
layer's `color` and `fillOpacity` AS DRAWN, which is what makes the override checkable — a colour
change is the one thing a caller receiving only a picture cannot verify from the numbers beside it.

Theme resolution is `ThemeResolver`'s existing chain and nothing new — an explicit `--theme <path>`
first, then workspace directory, user themes directory, shipped `.ccolor`. With no `--theme`, the
workspace's own recorded theme; with no workspace, the shipped default. A theme NAME that resolves to
nothing is a refusal listing what was looked at, because that chain's last step always succeeds and a
misspelling would otherwise produce a differently-coloured picture reported as a success.

**Overlay, handles, marquee, PCell pins, snap glyphs and the EM/DRC overlays are off by construction** —
each defaults off in `LayoutRenderOptions` and this verb never sets one. **Rulers are the exception and
they stay ON**, because a ruler is document content rather than overlay state: it is in the `.clay`, and
an export that dropped it would contradict `layout-view.md` §9B.9.

### 13.6 Progress, `--json`, and the gate

Progress goes to stderr and through `RunHost`'s `RunControl` — the same one `em` uses — so `serve` gets
`notifications/progress` and cancellation with no plumbing in this verb, and a cancelled render exits
**130 and writes nothing**. The bytes are complete before the file is ever opened, which is what makes
that true rather than merely intended. Four stages are reported: *resolve*, *measure*, *draw*, *encode*.
Measured, a whole real board is under a second and a half, so the value here is the cancellation rather
than the bar.

`--json` carries `outputs` with the file written and `result.render` with what was decided — the
viewport (including `letterboxed`), the document's extents, the size, the theme and WHICH step of the
chain resolved it, the layers with whether each was drawn and how many shapes the document has on it (hierarchy included
and arrays multiplied, from the walk `explain --layers` counts with — deliberately **not**
`counters.shapesDrawn`, which counts only the top-level shapes this frame issued a draw call for),
the detail mode with its effective tolerance in DBU, and `counters`. **There is no duration**:
`counters` is `LayoutRenderResult`'s own work count — deterministic and machine-independent by
construction — which is what lets a gate assert about work done rather than about a shared runner's
wall clock. Extents and viewport come back in base SI **with the unit and the scale named**, the rule
`explain --analysis` already follows.

AUT-12's own gates sit beside RND-2's, in the same file and for the same reason: **the colour override
is asserted across three renders in ONE process** — reference, coloured, plain — with the third
required to be byte-identical to the first, because a shared cached `Technology` written in place is
the defect that only appears on the second call; and `--fit-layers` is asserted to produce the viewport
`--hide-layers` produces while drawing what an unfiltered render draws, which is the whole difference
between the two flags and is measurable only where the narrowed frame still contains some of the other
layer's content.

`verticesEmitted` is the one counter this verb added, in that existing style and for that reason: nothing
else could be asserted against `--detail`'s claim, because the same shapes are drawn and the same paths
are built. It counts vertices of stored vertex lists emitted into committed-layer geometry, after
decimation; analytic geometry (a circle, a via annulus) has no vertex list and contributes none.

The gate is `tests/Ui.Tests/Render/RenderCliVerbTests.cs`: the verb run **as a process** writes the same
bytes as the in-process `CircuitRF.Render` call on the same document, theme and viewport — for the
schematic, the symbol and the layout, in SVG and in PDF — and that call is itself gated against the
GUI's own clipboard export by RND-1. Measured, **all four came back byte-identical with no exclusion at
all**: RND-1's `clipPath` id counter is per process and does not differ between the two here, and the
`SKDocumentPdfMetadata` date §5.2 predicted never appeared. Both normalisations are written and applied
only where the raw bytes differ, so an exclusion that stops being needed stops being applied.

### 13.7 A `.cdd` — the same verb, a different anatomy

`brief-render-4-data-display.md`. A data display is the fourth document kind this verb draws, and it is
the one that is not a drawing:

```
circuitrf render <path.cdd> -o <out.svg|.pdf|.png> [--data file]... [--tab name|n] [--plot n] [--all-tabs]
                 [--marker name=value|name=#index]... [--control name=value|name=#stop]... [--require-traces]
```

**It holds no data.** Its traces name a source — a path, or the sentinel `run.npy` meaning "whatever
this document has SELECTED" — and every curve in the picture is re-resolved from a file on disk each
time it opens. So rendering one is three jobs, not one: resolve the sources to `DataSet`s, resolve each
trace against its cube, then compose and draw. Only the first is this verb's;
`src/Cli/RenderDataDisplay.cs` and `src/Cli/CddSources.cs` are argument parsing, source binding,
refusals and reporting, on §13.1's terms.

`--require-traces` opts into a data check after link resolution, before any output is written. For each
selected Rect plot with saved X/Y curves, every such row must load and resolve to at least one finite (X, Y)
pair. Contours and summary columns are outside this check. A family needs one valid member.
A skipped row reports `render.trace.not-loaded`, a resolver
error reports `render.trace.unresolved` and an empty or nonfinite trace reports `render.trace.no-data`.
Tab, plot and trace numbers are 1-based. A skipped row reports counts because its index can be lost.
Other document kinds reject the flag with `render.trace.not-applicable`.

**Where the other two live, and why they moved.** `CircuitRF.Render.DataDisplay` — the Data Display's
models and its eight Skia renderers, plus four functions that were view models' until RND-4 and are now
called by BOTH sides: `TraceResolve` (spec → cube → points), `ContourResolve`, `SummaryResolve` and
`PlotConfigLoader` (a saved `PlotContainerConfig` → a live `Plot`), with `PlotComposer`,
`PlotDocumentWriter`, `PlotCanvasGeometry` and `PlotLabelStrips` carrying the page layout out of
`PlotExporter`. See `docs/design/data-display.md` §"Where the resolution lives". A CLI that
re-implemented any of it would produce a plot that is subtly different from the one on screen, which is
the worst possible output of this series, because nobody can see that it is wrong.

**An unresolvable source is a refusal naming `--data`, never an empty plot.** This is the rule the whole
verb is arranged around: an empty plot is a valid picture, it exports cleanly, and it looks exactly like
a measurement that came back empty. So every source the chosen pages reference is resolved BEFORE
anything is drawn. A reference is looked for beside the `.cdd` and then under the nearest ancestor
workspace's `results/`; the sentinel takes the document's own recorded selection, or the first `--data`.
`--data` may be repeated, it overrides a path that does not resolve, and **one that binds nothing is a
refusal too** — a caller that handed over last week's run must not get a picture drawn from whatever
happened to be lying beside the document.

**Selection and pages.** `--tab` takes a name or a 1-based number (a tab literally called "2" wins over
the second tab), `--plot` takes a 1-based number within it, and the default is the tab the document
opens on. **`--all-tabs` writes one page per tab and is PDF's alone** — `SKDocument` is a multi-page
format and SVG and PNG are not, and writing `out-1.svg`, `out-2.svg` from one `-o` is a filename this
tool invented, which §13.2's rule forbids. On those it is a refusal naming `--tab`.

**`--size` replaces the page; everything else about the composition is unchanged.** The default stays
`PlotExporter`'s own 792×612 pt landscape with 36 pt margins, so an unadorned render writes the
byte-identical file the GUI's own **Export** does. The bounding-box fit — plots, axis label strips and
marker info boxes scaled uniformly to fill the usable area and centred on it — is what makes a marker
info box the user dragged land in the file exactly where it sits on screen, and it was kept verbatim;
only the page became a parameter, and the margin scales with it.

**`--theme`/`--variant`/`--background` apply**, and the options that describe a DRAWING do not:
`--window`, `--center`, `--span`, `--fit`, `--layers`, `--hide-layers`, `--detail`, `--view`, `--cell`,
`--grid` and `--no-rulers` are each a refusal naming themselves. A display has no world coordinates and
no layers — its plots carry their own axis windows — and a caller that passed `--window` expecting a
crop would otherwise get a full picture back with no hint that its flag did nothing.

**`--json`** reports `result.render.dataDisplay`: the tab drawn and how many there are, the page count,
the plot count, and **every source with the file it resolved to and whether `--data` or the document
bound it**. That last is the part a caller cannot get from the picture: "the plot is empty" and "the
plot read the wrong run" look identical.

**Linked plots draw at the markers' saved positions, and `--marker` moves one first** (brief-ddl-1
R-ddl1-10). A pin that follows a marker (`Pout[@m1, :]`, `data-display.md` §2.10) is resolved by
`LinkResolve`, the function the window calls, after every plot is loaded — so a linked display loads every
tab that holds a marker or a link, not only the pages drawn, and those tabs' sources must bind too. A
display with no link loads exactly what it did before. `--marker m1=2.4GHz` puts the marker on its trace's
sample nearest that value (the unit is checked against the trace's X axis, and a different one is a
refusal naming both); `--marker m1=#17` puts it on sample 17. It may be repeated, applies to this render
only, and writes nothing back. A name that is no marker is a refusal LISTING the markers; a name on two
tabs is a refusal naming them; a marker placed freely on a chart, or an index off the trace, is a refusal
too. This is how an agent or a build draws "the detail at this load" with no window.

**Display controls are drawn, and `--control` sets one first** (brief-ddl-5 R-ddl5-10). A tab's controls
(`TabConfig.Controls`, `data-display.md` §2.10) are drawn by `ControlRenderer`, the window's own renderer, in
the canvas space annotations are in, and they are link sources in the same `LinkDocument`. A bound slider
reads its stops from its source, which is bound when it is there and never refused when it is not (the
slider keeps the range the file last saved, as it does in the window). `--control slider1=2.4GHz` takes
the stop nearest that value (a unit is compared in base SI against the slider's own, and a different one
is a refusal naming both; a bare number is in the slider's unit); `--control slider1=#5` takes stop 5. It
is parsed by the `--marker` grammar, applies before links resolve, may be repeated and writes nothing
back. A name that is no control is a refusal listing the controls. A knob takes the same two forms as a
slider; a button takes `=1` or `=0` (or `#1`/`#0`) and refuses anything else (brief-ddl-6). A readout has no
value to set; it shows what its source shows after the links resolve, and traces shown by a control are drawn
or left out by the same pass, so a display holding either is resolved even with no link in it.

The gate is `tests/Ui.Tests/Render/RenderDataDisplayCliTests.cs`, which authors a display through the
application's own view models, saves it, and compares the verb's output as a PROCESS against
`PlotExporter`'s — for eight trace kinds (a cube slice, an expression, a "plot versus", a derived
metric, an S→Z conversion, a stability circle, a loadpull contour and a summary-table column). The one
normalisation is Skia's SVG element ids, whose counter is per process and in hex; the PDF is compared
with none at all.
`tests/Ui.Tests/DataDisplay/LinkedPlotsTests.cs` holds the linked half: the window and `CddSources`
resolve a linked display to the same points, and `render --marker m1=#5` as a process draws the same
bytes as the in-process composition with m1 on sample 5.

---

### 13.8 A 3D EM setup — sections and an outline, with no solver

`brief-em3d-5-render-and-explain.md`. A `.cem` whose `Solver3D` is set is drawn from the problem the
backend would receive — generated in-process by `Em3dGenerator` through the `.cem`'s own two walk-ups,
so no solver, no mesher and no window is involved (`src/Cli/RenderEm3d.cs`, `Em3dSetupSource.cs`):

```
circuitrf render amp.cem -o top.svg  --section z=35um       # the XY plane at that height
circuitrf render amp.cem -o side.svg --section xz@y=1.2mm   # or yz@x=…, vertical cuts
circuitrf render amp.cem -o iso.svg  --iso                  # silhouettes and sharp edges
circuitrf render x.c3d -o iso.svg --iso --setup Palace      # a .c3d through one of its embedded setups
```

**Exactly one view, refused together rather than ordered**, and no view at all is a refusal listing
the three. **Every length carries an SI unit; a bare number is a refusal**, for §13.3's reason. A
planar `.cem` is a refusal NAMING ITS LAYOUT, which is what a picture of it would show. The layout
options (`--window`, `--layers`, `--detail`, `--grid`, …) and the `.cdd` ones are refused by name.

**The interface convention** is stated in the picture's caption: a solid is drawn where bottom ≤
plane < top, and the plane snaps onto any boundary within a part in a billion first — so
`z=<the substrate's top>` shows the copper, every time. **The isometric view has no hidden-line
removal** and its caption says so. A view is framed on the model, not on the air box (which the
generator pads by λ/8 at the lowest frequency, or by the structure's extent when that is less); a face outside the frame is labelled with its distance.
Conductors take their drawing layer's colour from the technology; `--json` adds `render.em3d` with the
plane after snapping, in metres, and every object the picture drew. Gate:
`tests/Ui.Tests/Em3d/Em3dRenderExplainTests.cs` — the verb as a process against the in-process render,
section and outline, SVG and PDF. **A `.c3d` that does not build as a whole is still drawn**: what
resolved, in a box at its own extent, with one `render.em3d.partial` warning per thing left out (a
field naming an undefined variable, a wire off its pad), exit 0. A picture is a best attempt at what
works; a run of the same file still refuses.

#### 13.8.1 A field plot, headlessly (`--field`, `--list-fields`)

`brief-em3d-84-field-plots-in-the-cli.md`. A `.c3d` keeps its field plots as records (brief-em3d-83), so
a plot can be drawn with no GPU:

```
circuitrf render cavity.c3d -o cut.png --field Field1           # the plot's own section, the field under it
circuitrf render cavity.c3d -o wave.png --field Field1 --phase 90
circuitrf render cavity.c3d --list-fields                        # every plot, and whether its data is there
circuitrf render Output.c3d -o wires.png --field "DC 14 A — along wire 4" --labels --tight --axes --scale-bar
circuitrf render "Eight Fingers.c3d" -o surface.png --field Surface --iso    # a Surfaces plot, seen from a direction
circuitrf render cavity.c3d -o walls.png --field Surf --view-dir front --region cavity
```

**It owns no resolution, no slicing and no range arithmetic** — §13.1's rule, and the reason the plot
resolution moved below the firewall to `CircuitRF.Render.Scene3D.Fields.FieldPlotResolver`, which the
3D view and the 3D editor now call too. The run directories, the discovery, the solution **by value**, the
R-em3d83-5 sentences, the quantity pick, the legend's lines and the scene origin are that one class's;
the cut and its range are `FieldSection`'s (the view's own slice goes through it); the colours and the
thinning are `Em3dSectionField`'s; every pixel is `Em3dSectionRenderer`'s. The stale comparison is
`C3dRunDocument.Check` in `src/Design`, the editor's banner's — the kept `document.c3d` and, since brief-em3d-87, the
`inputs.json` hashes of every file the run read, which the run service (not the GUI) writes, so `em` keeps them too. The results root is `ResultsRoot.For`, the
function `em` writes by. `src/Cli/RenderEm3dField.cs` is arguments, refusals and the report, and a source
scan holds it to that.

- **The view follows the plot.** A ClipPlane plot IS a section at its axis and DBU offset; a `--section`
  that disagrees, `--iso` or `--view-dir` is a refusal naming both — never a silent re-cut.
  A plot with `Through` (two plan points, `brief-dfr34-3`) is the vertical plane through them: drawn as
  `Em3dViewKind.SectionLine`, its horizontal the distance along the line from `From`, its vertical z. Any
  `--section` is a refusal for it; a temperature on it draws without the wire crossings and boundary marks an
  axis section finds, and a SAR peak marker is not drawn on it.
- **Missing data is a refusal carrying R-em3d83-5's sentence verbatim** — never the nearest frequency, never
  an outline presented as the field. **A stale run still draws**, with a `note:`.
- **The plot's drive is the record's, with no flag** (`brief-em3d-100`). `DrivePowerW` and `DriveReferredTo`
  are read through `FieldPlotResolver.Drive` → `FieldDrive.Read`, the reading the 3D view's layer takes; its
  factor goes into `FieldSection.Cut` / `FieldSurfacePlot.Em` and its line into `LegendLines`, so the legend
  `render` prints is the window's. Each step is opened at its solution's `DumpScale` (an openEMS dump referred to
  its port's incident wave), and an *Accepted* drive the run has no reflection for is a refusal carrying the
  Inspector's sentence.
- **A Surfaces or Faces plot is a picture of surfaces in depth** (`brief-em3d-89`). What it draws is
  `FieldSurfacePlot`'s (`src/Render`), moved out of the 3D view's view model so the window and `render` build
  the same triangles, nudges and range: All Faces (`FieldSurfaces.Exterior`) and picked faces for a
  temperature, the selected region's boundary or the conductors and picked faces (`FieldFacePainter`) for an
  EM field, with the view's ranges (a temperature's true minimum and maximum, extended to the wires; an EM
  field's percentile). `Em3dSurfaceField` projects it orthographically and removes hidden surfaces with a
  **software depth buffer**, supersampled up to 3 × 3 within an 8 M-sample budget: a painter's sort is wrong for
  interlocking parts, which a bond-wire package always has. The rest of the model is drawn as the 3D view's
  scene draws it (`Scene3DBuilder`, the editor's origin and face names): shaded `0.3 + 0.7|n·v|`, translucent
  objects blended back to front. The field is unshaded and read per SAMPLE through the quantity, range and
  map, the GPU's order. Feature edges (the outline's own rule, `Em3dSectionScene.FeatureEdges`) are drawn where
  the depth buffer does not hide them; the window draws none, but an unshaded field on a closed package
  otherwise reads as a flat blob. Owner decisions: **any direction** — `--iso` (the 3D view's Standard Views
  ▸ Isometric, from +x −y +z, which is *not* `render --iso`'s outline direction), `--view-dir
  top|bottom|front|back|left|right|isometric`, or `--view-dir x,y,z` toward the viewer at the camera's own
  yaw/pitch, so `0,0,1` is exactly Top; **PNG only** for now (`render.field.surface-png-only`); and **a
  temperature is mirrored across the document's symmetry planes by default**, as the view mirrors it
  (`--no-mirror` draws the modelled half; an EM field is never mirrored, as in the view). With no direction the
  plot is a refusal (`render.field.direction-required`): the view's camera is not saved. A volume quantity on
  Surfaces is drawn on the region SELECTED in the view's tree, which a file does not record, so it takes
  `--region <object>` (`render.field.region-required` lists the candidates). A face the model no longer has is
  left out, as the view leaves it out, with a `render.field.faces-missing` warning. `--scale-bar` works on a
  view along an axis and is refused on an oblique one (`render.field.scale-bar-oblique`); `--axes`, `--labels`
  (each object's material at the centre of its visible piece) and `--tight` carry over. The hot spot is ringed
  where it can be seen, and named in the legend. `--json`'s `render.em3d` is `view: "projection"` with
  `toward`, and its field adds `mirrored` and `hotSpot`.
- **A temperature section is a thermal page** (`brief-em3d-88`). A thermal setup has no EM problem, so the
  section is drawn from the view's own elaboration — `C3dProblemAssembly.ViewProblem`, the one problem the 3D
  editor's scene is built from too — in a box at its extent. The range is `FieldColorScale.MinMax`, the view's
  rule for a temperature (brief-em3d-75 D9), extended to the wires drawn; this point's, not the sweep's union
  (owner decision Q1). **Each bond wire is painted from its own T(s)** — a wire is a 1D element and is not in
  the 3D field — by `ThermalWireChains` (`src/Design`, the run's chain paired with its table) and
  `Em3dSectionThermal` (`src/Render`, the cut of each chain segment and node by the plane). Metals are
  outlined, not filled; there are no ports; the thermal boundaries are drawn and labelled on the frame instead
  of the air box's faces, and the caption names the setup, the point and the plane. `--json`'s field report
  adds `wires` (per wire: the pieces drawn, their T span, and every centreline crossing with its s and T) and
  `boundaries`.
- **`--labels`, `--tight`** (owner decision brief-em3d-88 Q2), field plots only: each solid labelled with its
  material where the words fit inside its cut; the page cropped to the section — the width kept, the height
  following the frame, the legend inset in its corner, margin 0 unless `--margin` says otherwise, no caption.
- **`--axes`, `--scale-bar`** — the 3D view's axis indicator (bottom left of the frame) and scale bar (bottom
  right), on any 3D section; the axis indicator on `--iso` too. Both are `Em3dDrawingSheet.DrawChrome`, the
  painter the 3D view's vector export uses, and the bar's length is `Em3dDrawingSheet.ScaleBarLength`, the view's
  own rounding, in the document's display unit. `--scale-bar` with `--iso` is a refusal: an isometric outline
  shortens each axis differently, so no one bar measures it.
- **PNG and vector differ in one way.** A PNG is `DrawVertices` with a colour per vertex, subdivided where
  one triangle spans more than 1/32 of the range, because Skia blends corner COLOURS and the GPU blends the
  field. A vector page has no mesh gradient: each triangle is one path of its centroid's colour. Above
  50,000 triangles a vector slice is **thinned** (owner decision Q2): neighbours of one colour step (256) are
  merged, area kept, and `Triangles`/`TrianglesDrawn` both reported; `--no-thin` draws every one.
- **`--phase <deg>`** (Q3) is refused on a quantity that is not read instantaneously, and never written to
  the document. A hidden plot renders as a shown one: hiding chooses the window's plot, `--field` names one.
- **A SAR or B1 plot** (brief-sar-6, `sar.md` §8.7) is drawn like any other, at 1 W accepted unless the plot states a drive,
  with its peak averaging cube marked. **`--mip x|y|z`** draws a SAR plot's maximum-intensity projection along that axis, on
  a plane through the middle of the tissue (a plot whose own `Mip` is on is drawn so without it); it is refused for any
  other quantity and together with `--section`, and never written to the document.
- **`--json`** adds `render.em3d.field` — plot, setup, solver, the solution as the file spells it, label,
  quantity and mode, the triangle counts, the range, `stale`, and the run directory read (`explain`'s rule:
  the walk is what a caller cannot otherwise see). `--list-fields --json` returns `fieldPlots`.
- A `.cem` holds no plots: `--field` on one is a refusal saying they live in the `.c3d`.

Gate: `tests/Ui.Tests/Render/FieldRenderCliTests.cs` — the verb as a process on the committed cavity,
against the 3D view's own triangles and range (gate 11 a Surfaces plot from the front); `SurfaceFieldRenderTests.cs`
for a Surfaces and a Faces temperature (depth, the mirror, the range); and `tests/Ui.Tests/Render/TemperatureSectionTests.cs` for a
temperature (its process gate solves *Thermal Output Wires*' `RfHarmonics`, so it is `Category=Benchmark`).

#### 13.8.2 The realistic picture (`--look realistic`)

`brief-em3d-110-headless-realistic-render.md`. What the 3D view's Export Picture makes in the realistic view, with no
window and no GPU:

```
circuitrf render pkg.c3d -o shot.png --look realistic --iso                     # the .c3d's own Look
circuitrf render pkg.c3d -o shot.png --look realistic                           # from the Look's Camera
circuitrf render pkg.c3d -o hot.png  --look realistic --look-set Exposure=1 --look-set Environment=Dark
circuitrf render pkg.c3d -o t.png    --look realistic --field Temps --look-set FieldStyle=Glow --supersample 4
```

- **The format is the contract.** The picture is drawn with the `.c3d`'s own `Look`. `--look-set Key=value` overrides
  one key (repeatable, and NOT split on commas: a gradient `Background` is `#rrggbb,#rrggbb`) on the copy the run
  reads. The value is read as the file's JSON reads it — a number, `true`/`false`, an object such as a `Camera`,
  `null` for the default, anything else a string — by the file's own reader. It is then held to the file's own Look
  validation (`C3dValidation.LookFaults`, `check`'s rules). **There is no flag per Look key**, so a new key needs no
  new flag. An unknown key, an unreadable value and a value the validation refuses are three refusals
  (`render.look-set.*`). `--look-set` and `--supersample` without `--look realistic` are refused, not ignored.
- **The camera.** `--iso` or `--view-dir` (brief 89's spellings: the 3D view's standard views, or `x,y,z` toward the
  viewer) is orthographic and fitted as the view's Fit frames. With neither, the Look's `Camera` (overview D17, written
  by *Set Camera*) is the camera, perspective included, through `Camera3D.SetPictureCamera`, the
  function Go to Camera View calls. With no camera at all, the run is refused (`render.look.direction-required`).
- **`--supersample 1|2|4`** (default 2) and `--background transparent` are Export Picture's: drawn at that factor
  each way within `FieldPicture.MaxSide` (`PictureResample.FactorFor`, the one rule), brought down by
  `PictureResample.Downsample`, and straightened before the PNG is encoded. `--size`/`--scale` are the picture's
  device pixels; `--scale` also sizes the legend's text and the occlusion's reach in pixels, as Export Picture's
  window multiple does. `--variant` picks the Theme background (`Viewer3DViewState.ThemeBackground`).
- **`--field <plot>` composes** for a Surfaces or Faces plot, in the Look's field style (Exact, Lit, Glow, and the
  opacity). The legend, the solution as the caption, and the `Lit Fields`/`Blended Fields` indicator are painted as
  Export Picture paints them, in the embedded typeface. A ClipPlane plot is a section and is refused
  (`render.look.clip-plane-plot`).
- **Refusals:** a `.cem` or any other non-`.c3d` (no appearances), an SVG or PDF ("a realistic picture is pixels;
  use .png"), `--section`, `--tight`, `--labels`, `--axes` and `--scale-bar`. A Look whose `.hdr` cannot be read
  lights the picture with Studio and says so in a `note:`, as the view's status line does. Reference images shown by
  `ShowImages` are not drawn headlessly yet, and a `note:` says how many were left out.
- **`--json`** adds `render.em3d.look`. It gives the environment and any fallback, the exposure, the field style, the
  supersample factor, where the camera came from and its projection, and each override. It also counts the work —
  samples shaded, shadow texels written, occlusion pixels — with no time in it.
- **`explain x.c3d --look`** walks the Look: every key with its value and whether the file stated it, the environment
  (a preset, or the `.hdr`'s resolved path and whether it reads), and the appearance table, each slot's values with
  the statement that decided each field and the objects that use it.

**Nothing here is a second renderer.** `src/Cli/RenderEm3dRealistic.cs` is arguments, the Look's overrides, the
camera, refusals and the report. The frame is planned by `Scene3DFramePlan`, the object the GPU backends read, and
executed by `RealisticPicture` (`src/Render/Scene3D/Look/`) pass for pass as `MetalViewer3DBackend` executes it.
The passes are the shadow map, the occlusion prepass with its horizon pass and blur (quantised to R8 as the GPU's
targets are), then the colour draws in order (rounded to 8 bits per write). Each fragment is shaded by `Pbr.cs`, the
reference the WGSL is scanned against. The triangles are rasterised by `SoftwareRaster`, the rasteriser brief 89's
`Em3dSurfaceField` draws with, factored out so there is one. Bands of rows run in parallel, and each pixel is
computed by one band in the plan's order, so the bytes do not depend on the thread count
(`CRF_RASTER_THREADS` caps it).

**The GPU/CPU agreement rule.** The two paths can only drift if the WGSL and `Pbr.cs` disagree. 106 §3g scans their
constants. `RealisticPictureTests` compares the PICTURES on macOS: the Metal backend offscreen and `RealisticPicture`,
the same plan, for spheres of each metal, dielectrics, a clear coat, glass, a box on a plate and a field plane,
Exact orthographic and Lit perspective. Away from a one-pixel band at each surface discontinuity (the two
rasterisers' coverage differs at an edge), at least 99 % of pixels must be within 4/255, and every field pixel within
1/255. Off macOS the gate is skipped with that reason. Gates: `tests/Ui.Tests/Render/RealisticRenderCliTests.cs`
(plain unchanged by recorded hash, the Look from the file, refusals, determinism, cancellation, as a process,
`explain --look`, the Look's camera) and `tests/Ui.Tests/Viewer3D/RealisticPictureTests.cs`.

#### 13.8.3 A dimensioned drawing (`--drawing`)

`circuitrf render <x.clay> --drawing <sheet> [--units mil|um|mm] -o sheet.pdf` draws a layout as the drawing it is built from. `AssemblyPlan` and `BoardPlan`
(`src/Design/Layout/Drawings`) read the layout; `AssemblyDrawing` and `BoardDrawing` (`src/Render`) draw it.

| Layout | Sheet | What is on it |
| --- | --- | --- |
| Package | `package` | the whole on its board: flange, die area, leads, wires, board copper. Nothing dimensioned |
| | `package-on-board` | the same on a finished board, with the board's width and height |
| | `die-attach` | every die and capacitor: number, size, centre from the package's centre. No wire |
| | `wire-bond` | the same parts, with only the wires dimensioned: rows of feet, pitch, count |
| | `wire-loops` | each kind of wire from the side: span, loop, foot to pad and die edges |
| | `package-side` | the whole package from the side and from the front, the bonding tool at the feet, and each group's loop and reach past the die |
| | `package-bom`, `wire-table`, `wire-list` | parts; wire groups; both feet of every wire |
| Board that places the package | `package` | the same picture on the whole board; a long board lies along the page, input at the left |
| Board | `board`, `board-lines` | outline, opening and part centres; every line named, with its size where there is room |
| | `board-planes` | the board plain, with a reference plane at each `--plane <line>=<name>`: at the end of that line nearer the package, or nearer another part with `<line>@<ref>=<name>`, named past the board's edge |
| | `line-list`, `board-bom` | lines; parts by value and size |
| | `metal-density` | each metal's coverage of the board and in its `Density` rule's window (2 mm without one), the windows outside the limits counted, not drawn; the vias' coverage. The numbers are the design-rule check's |
| | `die-section` | the die `--part` names, on its laminate: the solids of the cell's 3D view cut along the bond wires and across them, with the stackup named, the vias under the die dimensioned and listed. The cut runs in a straight wire where one has vias under it. A cell with no 3D view, or one whose die stands elsewhere, is a refusal |

- **Two assembly sheets, because two people use them.** Dies are attached first, by someone who needs no wire on the page.
- **`--turn 90|180|270` turns a package's sheet counter-clockwise**, places, sizes and tables with the picture: a leadless package laid out with its gates at the left is drawn with them at the bottom. A board's sheet is never turned.
- **`--wires <prefix>` narrows `package-side`** to the wire groups whose names start with it and the parts they land on, so each device of a pair has a view of its own. Marks, colours and the bonding order stay the whole package's; a view no wire runs along is left out.
- **`--merged` draws a layout's metal as it is made**: what touches on a conductor is one piece, and the bond wires are left out, because they are not metal of any layer. Layout pictures only.
- **Units are the technology's `DefaultDisplayUnit`** unless `--units` says otherwise. Wire diameter is always in mils.
- **Leads are cut square a little past the body**, and an empty stretch is drawn shorter between broken lines. The sheet says both.
- **A wire group is marked with its own name** where every name is six characters or fewer and no two are alike; otherwise with a letter.
- A foot is on the highest part under it. Where the wire is stored at another height than that part's top, `wire-loops` names the group.
- Values come from the schematic beside the layout. Without one the lists give names and sizes only.

## 14. `netlist` — the extraction, as a document

`brief-automation-11-missing-verbs.md` R-aut11-1.

**The gap it closes is the largest one this surface had.** `run` on a `.csch` failed with
`Error: Cell '"FormatVersion"' not found in libraries` — it had parsed the JSON document as netlist
text and reported its first key as a missing cell name — while `check` and `explain` both accepted a
`.csch` happily, so the surface read as though a run should too. The consequence was that **the
automation surface could not simulate any design a user had actually drawn.** It ran hand-authored
netlists only.

Two things landed together, and neither is complete without the other:

- **Every run verb takes a `.csch` and extracts it in memory** — the same round trip §10.3 describes,
  through `CircuitSource.ReadRunInput`. A document that is neither is a refusal naming its kind.
- **`circuitrf netlist <path> [-o out.cnl]`** writes that extraction as a file.

```
circuitrf netlist Stage1.csch -o stage1.cnl
circuitrf netlist ./MyWorkspace --cell Stage1 -o stage1.cnl
circuitrf netlist Stage1.csch                    # the text on stdout
```

**It owns no extraction.** Every byte comes from `CircuitSource.CnlTextOf` — `NetExtractor.Extract`
followed by `CnlWriter.Write`, the first half of the round trip the GUI's own Simulate performs — so
the file a caller is handed is not merely equivalent to what a run consumes, **it is the same bytes**.
The provenance comment is deliberately constant for that reason: a timestamp or a verb name in it
would make two extractions of one schematic differ. `tests/Ui.Tests/Cli/MissingVerbsCliTests.cs`
compares the verb run as a PROCESS against the in-process call, and scans the whole of `src/Cli` for
a second `CnlWriter.Write`.

**It is also the reference answer.** AUT-7 §3's false defect report — a working component written up
as broken — came from a one-net instance line that one look at a known-good extraction would have
settled. A client that has written a `.cnl` by hand can now compare it against what the application
produces for the equivalent drawing.

**A cell folder and a workspace resolve as `render` resolves them** — the same `CellLookup` and
`CellFolder.ResolvePrimary`, so the cell extracted is the cell that verb would have drawn. There is no
`--view`: a netlist comes out of a schematic and out of nothing else. `-o` takes a `.cnl` and refuses
any other extension, because there is one format here and `-o plot.svg` is a caller who meant `render`.
A `.cnl` input is refused rather than re-emitted: passing it through the reader and the writer would
hand back a file that is not the one given — comments gone, directives reordered — and call it an
extraction.

### 14.2 The same verb, the other way: `--to-schematic`

`brief-agent-authoring-overview.md` AA-6.

```
circuitrf netlist filter.cnl --to-schematic -o filter.csch
circuitrf netlist filter.cnl --to-schematic > filter.csch
```

An agent can write a correct netlist far more easily than it can place symbols and route wires, and
a person reviewing that agent's design wants a drawing. **A drawing from a netlist is the extraction
run backwards**, so it is this verb in another mode and not a new noun.

**A flag, not an inference from `-o`.** The verb's direction everywhere else is schematic → netlist,
and a `.cnl` handed to it is refused (§14). Reversing the direction because `-o` happened to end in
`.csch` would make one typo turn an extraction into a drawing. `-o` with the flag must end in `.csch`.
The board flags are refused alongside it.

**Two routes, one flag.** A `.cnl` with no cells of its own is `NetlistSchematic.FromFile`, unchanged. Everything else (a SPICE
or VACASK deck, a `define … end` netlist, a `.cnl` that defines cells) is `NetlistImport.Draw`, which is File ▸ Import ▸ Netlist…
with the schematic at `-o` and the cells it calls in `<name>_parts` beside it. That folder is never written over: a caller may
have given a placeholder in it a schematic. With no `-o` there is nowhere to put those cells, so such a netlist is refused. An
unknown type is a placeholder and a warning in a foreign netlist, and a refusal in a `.cnl`, where it is a mistake in what was
written.

**It owns no placement and no routing.** Both are `NetlistSchematic.Build` in `src/Design/Schematic`,
below the firewall, so the window can offer the same drawing without a second copy. The wiring is
`SchematicAutoRouter`, the router the SPICE subcircuit import draws with, because geometry IS
connectivity here: a wire laid wrongly across another does not look wrong, it joins two nets.

**The gate is the round trip.** Every committed `.cnl` (they are all under `testdata/`; `examples/`
ships schematics) either draws and extracts back, through `SchematicCircuit`, to the same instances,
nets in order, parameters, globals, measurements and analyses, or is refused for a reason the test
pins. A netlist that defines
cells is refused by `NetlistSchematic` alone and drawn by `NetlistImport.Draw`. **Every net is labelled** with its netlist name because a net's name is part of the
circuit (`V(out)` reads it), and an unlabelled wire extracts under an invented one. The one parameter
a drawing adds is a variadic symbol's port count, when the line left it to the nets. Gate:
`tests/Ui.Tests/Cli/NetlistToSchematicTests.cs`, which also holds every drawing to no overlapping
symbols and orthogonal wires, and the verb as a process byte for byte against the in-process call.

**The layout, in order.** The main line is the shortest chain of elements from port 1 to port 2 (with
fewer than two ports, between the two drive or termination fixtures furthest apart). Each two-terminal
element on it is turned so its entry pin faces left. Elements with one signal net hang below the net
they connect to, signal pin uppermost, spaced by their measured glyph and label widths. A
two-terminal element bridging two path nets sits above. Everything else goes in rows below, growing
downwards from the nets it connects to. Upright parts have their labels moved beside them, because
the default place under the glyph is on top of the ground symbol. Labels are keep-out for wires.

**The netlist is read as written** (`CnlReader`, not the technology binding a run uses), because the
binding writes the workspace's substrate into each microstrip line. A drawing carrying those numbers
would carry them twice once its own extraction bound the technology again. A Touchstone `File`, which
the reader makes absolute, is written relative to where the drawing is saved.

### 14.1 The same verb, over a BOARD

`brief-authored-board-3-companion-writers.md` R-ab3-2.

A board netlist, a placement table and a bill of materials are *the extraction a layout performs*.
That is the same sentence about a different document, so it is the same verb — **not a fourth noun,
and certainly not a `convert` pair**: `convert` is artwork to artwork and every one of its readers
lands on a cell folder plus a technology, where these are derived tables and neither is that.

```
circuitrf netlist board.clay --ipc out.ipc --placement out.csv --bom out.csv
circuitrf netlist ./MyCell   --placement out.csv          # a cell folder's layout view
```

**`-o` alone on a `.clay` is a refusal naming all three flags.** Two of the three tables are `.csv`
and the extension cannot say which — and "which table" is exactly what a dialog would ask. The same
refusal covers a `.clay` with no destination at all: there is no table on stdout, because three of
them cannot share one stream. A `.csch` behaves exactly as §14 describes; the board flags on one are
a refusal BY KIND.

**More than one in a run is ordinary and encouraged.** Footprint 5 R-fp5-2's reason is the governing
one: *they have to agree, and hand-editing three files is how that goes wrong silently.* One
invocation is ONE projection — `BoardCompanions.Project`, off briefs 1 and 2's pads, the root's own
vias and the schematic beside the artwork — and three files that cannot disagree.

**It owns no projection and no writer.** `BoardCompanions` is what the layout editor's File ▸ Export
▸ Board netlist / Placement / Bill of materials rows call, and byte identity between the CLI as a
process and that in-process call is the gate — the two drifting is invisible, because a board
exported from the window and one exported on a build machine both look like board netlists.

**Nothing is written on a refusal, and a partial table is never written.** `BoardNetlist` and
`PlacementTable` both state on the way IN that a non-null refusal means nothing was read and nothing
may be used; that contract applies symmetrically on the way out. Over the flatten ceiling the pads
were never read, so no table is written; a connected piece of copper carrying two different net
names is either a short or a wrong label, and nothing is written for that board either. A part whose
footprint pins cannot be joined to its component's ports contributes no records and is NAMED — brief
1's per-part rule, unchanged.

**A board that resolves no schematic still writes all three**, thin and honest about being thin: the
netlist and the placement off the artwork, the bill of materials off nothing but the reference
designator and the footprint each placement carries. The verb says so on stderr before it writes, and
the dialog says so before it writes; neither refuses, because a placement file with no nets in it is
a perfectly useful placement file.

Three things the writers declare that their readers would otherwise have to infer — and the middle
one is the payoff: the netlist's units, the placement's units, and **the placement's coordinate
ORIGIN**, which is a refusal in the import dialog when a file does not state it (*three quarters of a
millimetre on an 0402 is the difference between landing on the part's own pad and landing on its
neighbour's*). A file circuitRF wrote must never provoke that question, and `SymbolOrigin` is the
honest answer because that is what an instance's origin is. Conversely, **a field the artwork does
not state is OMITTED rather than defaulted**: a surface land writes no drill and no access code, and
a plausible `A01` there would make a through feature read as a surface one.

Gate: `tests/Ui.Tests/Cli/NetlistBoardVerbTests.cs` and `tests/Ui.Tests/RailRf/CompanionWriterTests.cs`.

---

## 15. `plot` — one picture, without authoring a display first

`brief-automation-11-missing-verbs.md` R-aut11-2.

Hand-authoring a `.cdd` to draw a single trace was the largest piece of incidental work in an
otherwise short task: a document with a tab, a plot container, a placement, a source reference and a
slice, every field of which has to be right before anything appears.

```
circuitrf plot lc.s2p -o s21.svg --trace cube=S,i=2,j=1,y=db20 --title "LC lowpass"
circuitrf plot run.npy -o pae.png --trace cube=PAE --trace cube=Pout,axis=right --x 5:25
```

**There is ONE plotting path.** The verb builds a `DataDisplayConfig` — the document a `.cdd`
deserializes to — and hands it to `RenderDataDisplay.Draw`, which is the same function §13.7's `.cdd`
half calls. `--write-cdd` hands that document back, so a caller has a correct starting point to edit
rather than a blank page, and so the claim is checkable: the gate renders the written display with
`render` and compares the two pictures byte for byte, in all three formats. **Every source reference in
the written `.cdd` is the result's path relative to the `.cdd`'s own folder** (EMB-5 R-emb5-14), and both
readers resolve a relative source the same way — beside the document first, then the workspace's
`results/` (`CddSources.LocateFile`; the Data Display's `DataSourceLibraryViewModel.ResolveAbs`, which
before this looked only in `results/`, so a `.cdd` written into `results/agent/` opened with every plot
empty and no error). A Touchstone a display holds reaches its source list without a `.cws` `KnownFiles`
entry. `tools/UiSnapshot`'s `--results` now defaults to the workspace's `results/`, as the application's
does, rather than to the `.cdd`'s folder, which hid exactly that difference.

**A trace spec is the trace card's own.** `cube=` is parsed by `CubeTraceSpecParser`, which is what
the spec box on a trace card parses, so `S[:,1,0]`, `Pout` and `mag(V[:,"X1.drain"])` mean here
exactly what they mean there. The fields are split on TOP-LEVEL commas only, because the shorthand
they carry is full of commas.

| Key | Means |
|---|---|
| `cube` | the cube, bare or with a slice and a transform. Required. |
| `i`, `j` | pin the cube's axes named `i` and `j` by **port number**. Refused alongside a bracketed slice. |
| `y` | `db`, `db10`, `db20`, `mag`, `phase`, `real`, `imag`, `conj` — folded in as the transform prefix, so there is one table of those names and it is the parser's. |
| `axis` | `left`/`y` (default), `right`/`y2`, `y3` or `y4`. |
| `xaxis` | `x` (default) or `x2`. |
| `label` | the trace's own name — `label="As built"`, quoted when it holds a comma. It replaces the generated name in the legend, the Y-axis title, the marker box and a table header, with no source prefix and no quantity after it; `--write-cdd` writes it as the trace's `Label`. |
| `probe` | the WSProbe a metric is taken at, by the LABEL `__WspProbes` carries. Turns the trace into a probe metric. |
| `with` | the second probe of a pair, for the `wsp_block_calc` metrics. |
| `set` | the ordered probe set for Ohtomo, semicolon separated. Order is part of the answer. |
| `metric` | which of the reference document's quantities (WSP-4). Required alongside `probe`. |
| `z0` | the reference the circulator, pair and Ohtomo metrics normalise by; absent means the source group's own port-1 Re(Z0), else 50 Ω. |
| `side` | `G` or `L` — which side of every probe Ohtomo treats as the active subnetwork. |
| `gi` | which of Ohtomo's `G_i` to draw, 1-based. |
| `stat` | `histogram`, `cdf`, `quantile` or `yieldsens` — rewrites the trace exactly as the trace card's Statistics menu does (`TraceStatistics.Build`, brief-yield-8); the `.cdd` written carries the same expression, style and origin. |
| `over`, `bins`, `percent`, `param`, `fit` | the statistic's options: the axis (default `trial`), the bin count (default Freedman–Diaconis), `percent=1`, a yield sensitivity's statistical variable (`R1.R`), `fit=normal` for a histogram's fitted normal. Refused without `stat=` (a fit is also accepted on a typed `histogram(…)`). |
| `style` | `line`, `bars` or `step`. |
| `line`, `color`, `width` | `solid`, `dashed` or `dotted`; a colour's name (`blue`, `brown`, `cyan`, `gray`, `green`, `indigo`, `mint`, `orange`, `pink`, `purple`, `red`, `teal`, `cornflower`); the line's width, 0 to 10. |
| `colorby` | colour a family's members (or a scatter's points) by a per-member cube (brief-yield-9 R-ya9-1): `pass` (the result's `trials.pass`), `corner` (a family over `corner`, one colour each), or any cube on the family axis such as `trials.goal:S21:pass`. Passes draw in the trace's colour at reduced opacity, fails in the fail colour after them, a trial that did not evaluate not at all; the legend counts them. |
| `envelope` | `minmax`, `p:<p>` (the Pp–P(100−p) band) or `sigma:<k>` (mean ± kσ): a shaded band per X point from `pctl_over`/`median_over`/`mean_over`/`std_over` over the family axis, the median (or mean) as a line. A Rect plot's only. |
| `curves`, `nominal` | `0` draws the envelope without the members; `nominal=0` hides the nominal's curve that a yield result's family draws over its trials. Both default to `1`. |
| `fitline` | `1`: a scatter's least-squares line, its R² in the legend. |

**`--spec-lines` / `--no-spec-lines`** turn the goals' limits on or off (brief-yield-8 R-ya8-3); absent is the
window's default, on, and a line exists only where the result records its goals — a `.yield.npy`. `--spec-lines` on a
result that records none is refused (`plot.spec-lines.no-goals`) rather than drawn without them. The gate
`HistogramPlotParityTests` compares the verb's SVG of a histogram with spec lines to the in-process composer's, byte
for byte. `TrialPlotParityTests` does the same for a pass/fail family with a P1–P99 envelope (brief-yield-9
R-ya9-7). Selecting a trial is the window's alone — a picture has no one to click it.

**`--title-size <%>`** is Plot Properties' title size, 30 to 200 % of the ordinary one (`plot.title-size.malformed`); 100 is not written to the
`.cdd`. A trace takes `opacity=`, above 0 and up to 1, as its card does, and `glyph=` (circle, square, diamond, triangle, plus or cross) at every point, with `glyphsize=` and `glyphcolor=`. `legend=off` leaves it out of the legend, which a caption that says what a dashed line is makes room for.

**`--fill`** gives a rectangular plot the shape of `--size`, with a narrow margin; without it the plot keeps its own shape in the middle of the
page. A Smith or polar plot stays round. **`--text-scale n`** (0.5 to 3) sets a plot's lettering against its usual size, which goes with its height.

**`--legend off|inside|below`** is the Plot Inspector's Legend (brief-dfr26-6 R-dfr26-6-2): each trace's line beside its
name, in the plot box's top-right corner or in a band under the plot, on a rect, Smith or polar plot. Absent is
`off`, the window's default, and `off` is not written to the `.cdd`; anything else is refused (`plot.legend.malformed`).

```
circuitrf plot div.yield.npy -o h.svg --trace cube=trials.goal:Vout:worst,stat=histogram,fit=normal --spec-lines
circuitrf plot div.yield.npy -o ys.svg --trace cube=trials.pass,stat=yieldsens,param=R1.R
circuitrf plot lpf.yield.npy -o fam.svg --trace cube=SP1.S,i=2,j=1,y=db20,colorby=pass,envelope=p:1
```

**An integer on an `i`/`j` axis is a PORT NUMBER, not an index** — `S[:,2,1]` is S21, which is what
makes that spelling readable. Off by one here is the quietest possible wrong answer, since S12 and S21
are both legal curves and on a reciprocal part they are the same one; the gate pins the slice indices.

**A cube the result does not hold is refused BY NAME, listing what it holds.** The parser's own answer
for a bare unrecognised name is "Missing `[`" — correct from where it stands and useless to a caller
who mistyped a cube or is looking at the wrong run — so that one refusal is made here rather than
forwarded. **A plot with no trace is refused rather than drawn**, for R-rnd4-4's reason: an empty plot
is a valid picture that exports cleanly and looks exactly like a measurement that came back empty.

**A WSProbe quantity is the same trace the card authors** (WSP-4 R-wsp4-12), so there is no second
probe path here any more than there is a second plotting one:

```
circuitrf plot run.npy -o loci.svg  --type polar --trace cube=SP1.wsp,probe=GATE,metric=invH0
circuitrf plot run.npy -o margin.svg          --trace cube=SP1.wsp,probe=GATE,metric=SM_Y0,y=db20
circuitrf plot run.npy -o lgm.svg   --type polar --trace cube=SP1.wsp,probe=GATE,with=DRAIN,metric=LGM
```

`cube=` names the run's own `wsp` MATRIX and the metric is taken of it; the written `.cdd` carries
the probe spec in the field the window writes, and the byte-identity gate above extends to it
unchanged. **Case is load-bearing in the metric names** — the document writes `LGF` for one probe's
forward circulator loop gain and `LGf` for a probe pair's feedback-as-synthetic-FET one — so the
exact spelling resolves first and a case-insensitive form resolves only where it is unambiguous;
`1/H0`, which no shell takes, is also spelled `invH0`. **A probe the run does not have is refused BY
NAME with the run's own list**, in the library's own sentence, and a `probe=` without a `metric=` is
refused naming the flag that answers it: a probe alone would draw the raw matrix entry and look like
an answer. A `probe=` on a cube that is not a `wsp` matrix is refused by kind, for the same reason.

**The stability envelope has its own five keys** (R-wsp4-9), and they are the card's own: `src=` and
`load=` name the probe each side is pulled at, `gammaS=`/`gammaL=` take a `|Γ|` **ladder** —
semicolon separated, because a comma is the field separator — `theta=` is the angular step in
degrees, and `passive=` names the passivated run `NDFenc` is taken against.

```
circuitrf plot run.npy -o env.svg \
  --trace cube=SP1.wsp,probe=P3,src=PS,load=PL,gammaS=0.9;0.875;0.874,theta=15,metric=SMenv,y=db20
circuitrf plot run.npy -o ndf.svg \
  --trace cube=SP1.wsp,probe=P3,src=PS,gammaS=0.875,passive=SP2.wsp,metric=NDFenc
```

An omitted side, an empty ladder or a single `0` leaves that side unpulled, and both sides unpulled is
a refusal. **A pulled probe must sit directly at its `Term`** — the library's
`wsprobe.envelope-probe-not-at-termination` refusal is forwarded verbatim rather than drawn as an
empty picture. The slice the verb writes is the ENVELOPE's own axes (`rhoS`, `thetaS`, `rhoL`,
`thetaL`, and `freq` for the two loci), with the pulled side's **phase** as the x axis when there is
no frequency axis, because that is the axis [E] Fig. 6–9 read the margin against.

`--x`/`--y`/`--y2` are optional and independent — an axis without one autoscales, which works because
`Plot.RestoreAxesFromConfig` re-autoscales only the axes whose own flag is still set. They are refused
on a Smith or Polar chart, whose window is the complex plane framed on the unit circle.

**`--axis <name>:<key>=<value>,…`** is the Axes section of the Plot Inspector: `range`, `step`, `minor`, `color` and `label`
on any of `x`, `x2`, `y`, `y2`, `y3`, `y4`; `scale` on `x` and `y`; `at=top|bottom`, `width` and `offset` (percent of the box) on `x2`. One option over six axes rather
than six options each: `--x`, `--y`, `--y2` and the three `--*label` options are the short spellings of its `range` and
`label`, and both land in the same field, the later one winning. Given twice for one axis, the settings add. It writes
`AxesConfig` fields only (`XStep`, `Y3`/`Y4`/`X2`, `X2AtBottom`, `X2Width`, `X2Offset`, `Looks`). **An option that could not show is refused**:
an axis no trace is on (`plot.axis.unused`), any axis of a plot that is not rectangular (`plot.axis.needs-rect`), a
`step` or `minor` on a log axis (`plot.axis.malformed`). **This is the
convenience over `.cdd` authoring, not a replacement for it**: everything a display can express stays
reachable by writing one and calling `render`.

### 15.1 An antenna pattern — `--radial db`, and the cut

ANT-7. **Whatever the Data Display gains, this verb gains the same**, because it writes the document
the display reads; `--radial db` is one field on the plot container and nothing here draws it.

```
circuitrf plot run.npy -o eplane.svg --type polar --radial db --db-unit "dB(W/sr)" \
  --trace cube=farfield.U,cut=0,port=1,freq=2.45G,y=db10
circuitrf plot run.npy -o pattern.svg --type polar --radial db --db-floor -30 --db-ring 5 \
  --trace cube=farfield.U,cut=all,y=db10
```

| Flag | Means |
|---|---|
| `--radial linear\|db` | how the polar RADIUS is read. `db` makes it a pattern plot; refused on any other `--type`, because there is no radius for it to be. |
| `--db-floor` | the centre, **relative to the outer ring**. Default −40. A positive value is a refusal naming the sign convention, not a silent flip. |
| `--db-ring` | ring spacing in dB. Default 10. |
| `--db-ref peak\|<dB>` | the outer ring: the data's own peak (normalised, the default) or an absolute level. |
| `--db-unit` | what the radial numbers are in — `dBi`, `dB(W/sr)`. Blank takes the cube's own `Unit`, which ANT-4's and ANT-5's cubes do not yet carry. |
| `--whole-plane` | each `cut=` becomes **ONE** trace spanning −θ_max … +θ_max, fetching the φ + 180° half alongside its own, instead of the two traces below. Needs a pattern scale, like the flags above it. |
| `--angle-labels` | bearings every 30° outside the disc, with a spoke to each. **Not a dB option** — a LOCUS has a bearing too — so it is not in `DbOptions` and is refused on its own terms: polar only, either radial mode. |

Every one of those is refused when the plot has **no pattern scale at all**, rather than doing nothing.
`--radial db` gives a polar plot one; `--type surface` (§15.2) has one by construction, so the floor,
the reference, the ring step and the unit are live there with no `--radial` — they are properties of
the SCALE, and both kinds read them the same way.

**Values below the floor are drawn AT the floor and never dropped.** A gap in a pattern trace reads as
a null in the antenna, and a real null and a clipped value must not look the same. Above an ABSOLUTE
reference a sample is drawn at the outer ring and the plot says how many were — the same discipline,
the other end of the disc.

**The plot states whether it is normalised or absolute**, with its reference, under the picture; a 0 dB
peak with no reference is not a result. Beside it, the θ span and what it means, built from the axis
rather than written as a constant, so ANT-11's extension to 180° changes the sentence with it. The
cut, the driven port and the frequency are the trace's own pinned axes and are already in its label
strip.

Two trace keys, both shorthand over the general slice mechanism:

| Key | Means |
|---|---|
| `cut=<deg>` | pin `phi` to the nearest sample to that bearing and sweep `theta` — the E-plane / H-plane plot. The verb PRINTS the φ it landed on. |
| `cut=all` | sweep `theta` and keep every `phi` as a curve family — the whole pattern at one frequency. |
| `port=<n>` | pin a `port` axis by **port number**. |
| `freq=<f>` | pin the `freq` axis to its nearest sample; takes an SI suffix (`2.45G`). |

**An integer on a `port` axis is a 1-based PORT NUMBER, not an index** — the same trap `i`/`j` record,
and for the same reason. It is resolved against the axis's own VALUES rather than by subtracting one,
because a far-field cube's port axis carries the numbers of the ports that were DRIVEN and those need
not start at 1; a port the run does not have is refused listing the ports it does.

**0° is at the top and angles increase clockwise** — the compass convention, which is what both an
elevation cut (θ from zenith) and an azimuth cut read on. It is fixed rather than a flag: a plot whose
orientation has to be read off a control before the picture means anything is worse than one
convention stated on the plot.

### 15.2 The 3D pattern surface — `--type surface`

ANT-10. A surface r(θ, φ) = the pattern in dB above a floor, over the upper hemisphere, coloured by
the same value. **It is not the default pattern view and must not be read as the better one**: the
principal-plane cuts of §15.1 tell an engineer more about an antenna. What the surface is genuinely
better at is seeing a pattern is *not* what you assumed — a squint, an unexpected lobe, a mode that is
not the one you designed for — and being the picture that goes in a report.

```
circuitrf plot run.npy -o lobe.png --type surface --view iso --db-unit "dB(W/sr)" \
  --trace cube=farfield.U,cut=all,port=1,freq=2.45G,y=db10
circuitrf plot run.npy -o broadside.svg --type surface --view broadside --db-floor -25 \
  --trace cube=farfield.U,cut=all,y=db10
```

**The trace spelling is `cut=all`, unchanged** — the same two-open-angle-axis slice the polar family
plot uses. Nothing new is authored: the surface finds θ and φ **by name**, on the same
`theta`/`el`/`phi`/`az` test the polar cut already applies to decide whether an axis can be an angle
at all, so it never depends on which of the two `:` the positional family convention would have made
the X axis. A cube with no such pair is refused by name rather than drawn as something plausible.

| Flag | Means |
|---|---|
| `--view iso\|broadside\|phi0\|phi90` | a named camera. `broadside` looks down +z at the zenith; `phi0` and `phi90` put that principal plane IN the screen. Keeps the current `--zoom`. |
| `--rotate <az>,<el>` | the camera directly, in degrees. Azimuth wraps; elevation clamps to ±90 — **negative is allowed and is informative**, since from below a hemisphere shows nothing but the ground disc. |
| `--zoom <k>` | how much of the canvas the unit sphere fills. 0.25 … 8. |
| `--color-map <name>` | the contour plot's own ramp set. Default `cool`. |

All four are refused on any other `--type`, and `--x`/`--y`/`--y2` are refused on a surface: its
framing is the camera's and it has no x and no y axis for a range to be a range of.

**The principal planes are named by their own φ, not "E-plane" and "H-plane".** Which cut is the
E-plane is a property of the antenna's polarization; the cube does not say, ANT-6 computes it
separately, and a view button that named the wrong plane would be a caption that is confidently wrong.

**The ground plane is drawn as a disc at θ = 90°, and the θ span is stated under the picture** — the
same sentence §15.1's cut carries, from the same place. It is §4's whole point: in 2D a missing lower
hemisphere reads as a half-disc and needs a note, but **in 3D a hemisphere floating above a plane
reads as a complete, very good antenna** unless the view says otherwise. Both halves are built from
the cube's own axis, so ANT-11's extension to 180° changes the sentence and closes the surface
underneath with no constant to edit.

**Orthographic, no lighting, no perspective.** Orthographic is easier to read for a pattern and easier
to get right; a shaded surface would encode the same number twice, in two scales, one of which has no
legend. The scale that IS shown is the colour bar, with its floor and its reference, on ANT-7's own
ring lattice and in ANT-7's own words.

**The camera is carried in the `.cdd`, not re-read from a flag** — two angles and a zoom, which is the
whole of it — so `plot --write-cdd` followed by `render` draws the same view, byte for byte. That is
the gate (`tests/Ui.Tests/Cli/Pattern3DCliTests.cs`, all four named views).

**Frame cost, measured once** (Release, an M-series Mac, the drawing alone): at **1° × 1° — 63,000
triangles — 55 ms, about 18 fps**, which is not comfortably interactive; decimated for interaction it
is **4,050 triangles and 4.4 ms**, past 200 fps. So the app draws the decimated grid while the pointer
is down and the full one on release, and the endpoints of both angle axes are kept whatever the stride
so the silhouette and the peak direction do not move between the two. `plot` and `render` always draw
the full grid. Cost is set by the triangle count and barely by the canvas: halving the canvas in each
direction moved 55 ms to 50 ms. A 2° × 2° grid is 15,660 triangles at 14 ms and needs no decimation
at all.

---

## 16. `find` — what is here

`brief-automation-11-missing-verbs.md` R-aut11-3.

There was no way to ask the surface what exists; locating a workspace that holds a particular device
meant searching the filesystem outside the automation surface entirely, which a protocol client with
only the server cannot do at all. Every document below is one this program already knew how to read.

```
circuitrf find ./projects                    # workspaces, cells, views, analyses
circuitrf find ./projects --depth 6 --json
circuitrf find ./big-tree --no-analyses      # names only; each analysis costs an extraction
```

**It reads what the other verbs read**: a workspace is a directory holding a `.cws`
(`DocumentKinds.Classify`), its cells are `CellLookup`'s answer, each view is
`CellFolder.ResolvePrimary`'s, and the analyses are the ones the elaborator would see —
`CircuitSource`'s extraction, which is the GUI's own Simulate path. A cell whose analyses could not be
read reports `analyses` as ABSENT rather than empty, because "declares none" and "could not be read"
are different answers and the second must not read as the first.

**The walk is bounded and says when it stopped short.** A listing that quietly gave up is the one
failure this verb must not have: a caller reads a short answer as "the workspace is not here" and goes
elsewhere. So `--depth` is an argument (default 4, at most 12) and `truncated` is in the document,
with a warning beside it. A workspace nested inside another is a leaf: two workspaces have different
default technologies, and attributing the inner one's cells to the outer is worse than not listing
them.

**It never leaves the root.** A directory symbolic link is not followed — that is the one way a
bounded walk stops being bounded and a confined one stops being confined. On `serve` the root is
already `PathRoot`'s.

**A 3D view says which of its setups are solved (`brief-em3d-98` R-em3d98-8).** Its view row carries `solved` — per
(setup, solver leg) the state alone, `{"setup","solver","state","partial"}`, from `C3dSolveStatus.Of` as `explain`'s
Solved section is; the detail (when, how long, what changed) is `explain`'s. In text, one `solved:` line under the cell:

```
    Launch                   3d: Launch.c3d
                             solved: Palace fem current, openEMS fdtd outOfDate (partial)
```

**`find <workspace> --parts "<query>"` lists vendor library parts** (brief vendorlib-1 R-vl1-5b), one tab-separated
row per part: library, **kind** (`spice` or `model`, brief vendorlib-9 R-vl9-4b), part, value, **tolerance** (brief
vendorlib-5 R-vl5-5a), description, frequency range and the instance parameters a placement writes — for a model,
`CellRef=vendormodel://<library>/<model folder>` first, the reference a `.csch` cell instance places it by, and
`--json`'s `kind`/`cellRef` per part. The tolerance column is `±0.1 pF` / `±5 %`, `not known`, or empty for a part
with no C or L value. `--json` carries it per part as `"tolerance": {"text": "0.1 pF", "kind": "absolute", "source":
"part-number"}` — `text` is what `tol=part` resolves to, `kind` is `absolute` or `percent`, `source` is `part-number`
or `header` — and `"tolerance": null` beside `"toleranceNote": "<reason>"` when it is not known. The index's own count
(*Tolerance known for N of M parts.*, and one line per file the one-offset guard refused) goes to stderr and into the
diagnostics as `import.note`, as `import library` prints it. `result.find.placedBy` says which documents take the
parameters (EMB-5 R-emb5-13): a `.csch` component with `Symbol` `"SpiceModel"`, or a `.cnl` line
`SpiceModel:C1 <net> <net> File="vendorlib://<library>/<file>" Name=<part>`. The `.cnl` line is emitted by
`NetExtractor.ResolveNetlistSpiceModels` — the schematic's own `EmitSpiceModel`, so the library lookup through the
`.cws`, the block read and the cells are one path — called from `CnlTechnologyBinding.Bind`, so every reader of a
`.cnl` (run, `check`, `explain`, the optimizer) takes it; a line that cannot be emitted is a read refusal carrying the
schematic's sentence. Its top-level parts are offered as `C1.Part`, so `tune C1.Part parts="…"` works from a
netlist. `import library --result summary` keeps the counts per library and folder and the tolerance note, and
collapses the per-file tolerance notes to one count (R-emb5-8).

## 17. `rail` — the whole railRF window, with no display

`brief-railrf-10-cli-verb.md`; `docs/design/railrf.md` §11.5 and §5.

**Why it exists** is §5's claim for the whole railRF architecture: *a board that can only be judged by
opening a window cannot be judged in CI.* This is the one command that reads the document, resolves the
artwork and the stackup, runs the extraction and the solve, applies the via check and answers with an
exit code. It is also, per R-rail10-9, the cheapest way to exercise a real reference board — a refusal
that names its own flag is readable in a terminal in a way a red control in a dialog is not.

```
circuitrf rail board/Panel.crail
circuitrf rail board/Panel.crail --rail +1V8 --accurate -o report.pdf
circuitrf rail board/Panel.crail --load U1.VDD=120mA --target-drop 50mV --json
circuitrf rail board/Panel/layout/Panel.clay          # the .crail beside it
```

### 17.1 It owns no analysis, and no rendering either

`src/Cli/Rail.cs` is argument parsing, refusals and reporting, on `src/Cli/Authoring.cs`' terms. Every
number comes out of `RailDcRun.Run` — which is what the window's Run button calls — and every pixel of
an `.svg`/`.pdf` comes out of `RailReportPage` in `CircuitRF.Render`. The file names neither SkiaSharp
nor any extractor, and `RailCliVerbTests.TheVerbHoldsNoAnalysisAndNoSecondExportPath` is a
comment-stripped scan that keeps it that way.

**`RailReportPage` is new and it is below the firewall on purpose.** §11.7 says *there is one route
from an overlay to a page and not two*, and brief 9 put the clipboard composition in
`src/Ui/RailRf/RailGraphicExport.cs` — which cannot be reached from `src/Cli`, because it goes through
`LayoutClipboard` and that class performs `IClipboard` traffic and hands back an Avalonia `Bitmap`. So
the page composition lives in `src/Render`, where the headless verb and the GUI's future `Report ▸`
both reach it. Detail in `src/Cli/RESOLVED.md`.

### 17.2 What it takes, and what it refuses to guess

The kind is inferred through `DocumentKinds.Classify`, exactly as `check`, `render` and `netlist` infer
it, and **any other kind is a refusal BY KIND** — a `.cnl` is refused as a netlist, not as an unreadable
file. A `.clay` with no `.crail` beside it is the interesting case: there is a board and no rail
declaration, so the verb refuses and names the four flags a declaration answers (`--rail`,
`--reference`, `--source`, `--load`). **It does not author one** — `new`'s own rule: once a document
exists, the way to change it is to WRITE it, because the format is the contract.

| Option | Meaning |
|---|---|
| `--rail <name>` | Which rail. **Omitting it runs them all**, in `RailOrder`'s dependency order — `hb`/`lp`'s own shape for a wrapped sweep, and for the same reason: a downstream rail solved alone starts its source from a nominal instead of from the upstream answer. |
| `--fast` (default) / `--accurate` | §2.9's two readings of the geometry. Fast is the default, as in the window. A rail Fast refuses because it reaches a load only through spreading copper is **meshed in the same run** and its report opens with a `model:` line saying so — the window does the same and shows a Model card. |
| `--no-escalate` | Keeps that refusal instead: the rail is not solved, and the sentence names the copper and both remedies. |
| `--source REFDES.PIN=<model>` | Repeatable. The model is `3.7V,50mOhm,10nH` (any subset, in any order, each field identified by its UNIT or by a `v=`/`r=`/`l=` key) or a Touchstone file. A row for the same anchor is **replaced**, not added beside — two sources on one rail are two branches in the same mesh. |
| `--load REFDES.PIN[=<current>]` | Repeatable. **No current is accepted** — see §17.3. |
| `--target-transient dV=<v>\|ripple=<pct>%[,dI=<a>][,tr=<s>]` | §2.2's transient target, which the model always carried and no flag could state (designer feedback round 11). `ripple` is taken of the first source's voltage and `dI` defaults to the loads' peak (else DC) current — the window's "derive Z from the load" defaults — through the same `RailTransientSpec.FromRipple`; `tr` is optional and sets the band top to 0.35/tr. The derived target is said (`rail.target.derived`, stderr and `--json`) WITH its arithmetic, because V/I — the load's DC resistance — is the commonest slip and is 20× too large at a 5 % ripple. Stating it with `--target-z` is a refusal: both are the one frequency-domain target. |
| `--target-drop`, `--target-z`, `--mask [PORT=]<file>` | §2.2's target forms. A mask is per observation port, so the un-anchored spelling states which ports it means; a mask that lands on no port is a refusal, because a mask nobody applied reads on the report exactly like one that was honoured. |
| `--aggressor NAME=<freq>[xN]` | Repeatable. `x` and `×` both spell the harmonic count. |
| `--reference <layer>`, `--extent as-imported\|filled\|infinite` | Brief 1 `R-rail1-6`. |
| `--rows N`, `--all` | How much of the ranked breakdown the console prints. |
| `-o out.{csv,npy,mat,txt,svg,pdf}` | The result document — §17.4. |

**Anchors.** `REFDES`, `REFDES.PIN`, or `@x,y` in DBU. The coordinate form is the fallback
`RailPortAnchor` documents — *a coordinate is accepted where there is no placement file and no board
netlist* — and headless that is every document, because a `.crail` names no placement file and nothing
fills `PdnExtractionRequest.Pads` in. See `src/Cli/RESOLVED.md`: that gap is not this verb's and it is
the window's too.

**Values carry units, through `Units`** — the expression engine's own table, so a spelling that works
in a `.cnl` works here and the two cannot drift. A bare number is base SI, which is what every number
in a `.crail` already is.

### 17.3 An unstated value is a refusal; an unstated CURRENT is not

R-rail10-3, and the distinction is the whole of Q-16 — it is easy to implement backwards.

| Unstated | Answer |
|---|---|
| The reference layer | **Refusal**, naming `--reference`. railRF never infers one (Q-8), and the verb checks it before the run so the sentence can name a flag rather than a combo box. |
| The technology | **Refusal**. Unlike `render`'s orphan `.clay`, which is a NOTE: a picture on the fallback palette is honestly a picture of geometry, where copper priced with no thickness and no conductivity produces numbers that look exactly like numbers with physics behind them. |
| The Excellon coordinate format | **Refusal** — `convert`'s existing sentence, on the import path. |
| The via plating thickness | **Not a refusal.** Brief 6 takes it as a setting and every flag says which basis produced its limit. |
| A load's current | **Not a refusal.** It is an observation port, it contributes nothing to the DC solve, and the report lists it AS observed. Refusing it — or defaulting it to zero — would make *not added* and *added with no current* indistinguishable. |

`--set` is the one flag in the brief's table with nothing to land on: a `.crail` declares no variables,
every quantity in it is stated in base SI and none is an expression. It is a **refusal naming the flags
that do state those quantities**, rather than being accepted and dropped — §3.3's own finding, one verb
along.

### 17.4 What it writes, and the provenance every export carries

`.csv` is the tables (ports, sources, the ranked breakdown, the via fields and their flags, the
regulators, the findings and the notes). `.npy`/`.mat`/`.txt` go through `DataSetExporter` over a
`DataSet` holding each rail's own cubes in a group named after it. `.svg`/`.pdf` is the report page.
`.sNp` is **refused**: Z(f) at the observation ports is the frequency answer and this phase answers DC,
and a Touchstone holding the DC point repeated would look like a measurement. **There is no picture on
stdout** — `render`'s own rule, because stdout is the result document and `--json` has to co-exist with
the write.

**R-rail10-5: every export says which model produced it.** Overview §4 rule 1 — a file read six months
later has no status strip beside it. So every format carries the model (Fast or Accuracy), the reference
extent, the temperature, how many parts are modelled from a file, how many have no bias curve, and
whether any ESR resolved to a class default (which makes a derived peak height *indicative*, Q-15). The
CSV carries it as a comment header, the `.npy` as a `provenance` group whose strings ride on a labelled
axis (`em`'s diagnostics group is the precedent), the page as a banner under its title, and `--json` as
`result.rail`.

**Where there is no part library, the counts are not zero — they are unknown**, and the line says so. A
`0` there would read as "checked, and all fine".

### 17.5 Progress, cancellation and exit codes

`RunHost`'s `RunControl`, exactly as `em` and `render` ride it. 0 on success; **1** on a refusal, with
the run service's own sentence kept whole; **130** on a cancellation, which **writes nothing** — the
bytes of every format are complete before anything reaches the filesystem, so that is true by
construction rather than by a guard.

### 17.6 The gate

`tests/Ui.Tests/RailRf/RailCliVerbTests.cs`. The verb run as a PROCESS writes the `.svg` and the `.pdf`
that an in-process `RailReportPage.Draw` writes for the same result, and its `--json` voltages are
`RailDcRun.Run`'s to twelve places. **Two exclusions, both stated and neither a property of either code
path**: Skia's SVG device numbers its `clipPath` elements from a process-wide counter it never resets,
and a PDF carries its own creation timestamp — the same two `RenderCliVerbTests` already measured, and
applied only when the raw bytes differ. Beside them: the source scan, the five rows of §17.3, the
provenance read back out of three written files, the two exit codes, and the end-to-end that authors a
workspace, checks a rail document and solves it **with no display at any step**, which is §5's claim
for this whole architecture.

## 18. `smith` — the Smith Chart tool's answer, with no display

`brief-smith-10-cli-verb.md`; `docs/design/smith-chart.md` §9 (P3).

**Why it exists** is that note's own phasing decision: the window ships first, the arithmetic lives
below the firewall from day one, and the headless verb is therefore *wiring rather than a refactor*. A
matching network that can only be judged by dragging a gripper cannot be judged in CI; this is the one
command that evaluates a `.csmith`, reports the reading and the walk, and answers with an exit code.

```
circuitrf smith match/Lmatch.csmith                      # the reading and the per-node table
circuitrf smith match/Lmatch.csmith --at 1.9GHz          # somewhere else in the band
circuitrf smith match/Lmatch.csmith -o load.s1p          # the load Γ across the band
circuitrf smith match/Lmatch.csmith -o chart.svg --json  # the picture AND the document
```

### 18.1 It owns no arithmetic, and no rendering either

`src/Cli/Smith.cs` is argument parsing, refusals and reporting, on `src/Cli/Authoring.cs`' terms. Every
number comes out of `src/Design/Smith` — `SmithCascade.Evaluate`, `SmithReadings`, `SmithBand`,
`SmithDesign.Refusal` — which is what the window's status strip reads on every edit, and every pixel
comes out of `SmithPlotBuilder`, `SmithChartChrome` and `PlotComposer` in `CircuitRF.Render`, which is
what the window draws each frame with. `SmithCliVerbTests.TheVerbHoldsNoEvaluatorAndNoPlotOfItsOwn` is
a comment-stripped scan that keeps it that way: no `new Plot(`, no `Complex.Conjugate`, no
`Math.Log10`, no VSWR quotient.

**Three things had to move below the firewall for that to be true**, and each is the wiring the design
note promised rather than a rewrite:

- **`SmithPlotBuilder`, `SmithChartScene`, `SmithMarkerBridge` and `SmithOverlayResolver`** →
  `src/Render/Smith/`. They were already framework-free; they simply lived in `src/Ui`, which
  `src/Cli` cannot reference. *(`SmithOverlayResolver` is retired as of `smith-chart.md` §9.4: an
  overlay is now a Data Display trace config, restored through `PlotConfigLoader.LoadTrace` over a
  `SmithDocumentSources`, which are in the same folder and reached by the same route.)*
- **The DRAW half of `SmithGripperOverlay`** → `src/Render/Smith/SmithChartChrome.cs`. The gesture —
  hit test, press, drag, undo entry — stayed in `src/Ui` with the view model it calls back into.
  Without the split, a headless picture silently loses the arrowheads and the load-point frequency
  labels, which is exactly the failure `PlacedPlot.Overlay`'s own remark was added for.
- **`MatchValueFormat`** → `src/Design/Matching/`. A load point's frequency is LABELLED below the
  firewall and REPORTED above it, and two spellings of one frequency are two answers.

**The reading itself was extracted, not copied** (`SmithReadings`): VSWR and the conjugate-match
mismatch used to be computed in `SmithChartViewModel.ComputeStatusLine`, and a verb deriving them a
second time would be a second chance to get a sign, a conjugate or a square wrong in a quantity whose
wrong value looks entirely ordinary. The strip now formats what this type computes.

### 18.2 What it takes

The kind is inferred through `DocumentKinds.Classify`, exactly as `check`, `render` and `rail` infer
it, and **any other kind is a refusal BY KIND** — a `.csch` is refused as a schematic, not as an
unreadable file, because the caller very likely meant a run verb.

| Option | Meaning |
|---|---|
| `--at <freq>` | Evaluate here instead of the document's design frequency. Parsed by `MatchValueFormat.TryParseWithUnit`, the window's own frequency field's parser, so `2.4 GHz`, `2.4e9` and `900 MHz` all mean what they look like and a bare number is hertz. **Outside the generator table's span it is a refusal with the span in the sentence** (`R-smith2-5`) — the document's own rule, including its one-row exception: one row is one impedance, flat, and every frequency is legal against it. |
| `--set var=expr` | **Refused.** A `.csmith` states every quantity as a number in base SI and holds no expression scope, so there is nothing for an override to land on; `rail`'s own `--set` refusal is the precedent and §3.3's accepted-and-dropped defect is the reason. The remedy named is the standing one — once a document exists, the way to change it is to WRITE it. |
| `-o out.s1p` | The load Γ as Touchstone — §18.4. |
| `-o out.{svg,pdf,png}` | The chart — §18.3. |
| `--size WxH`, `--scale N` / `--dpi N`, `--background opaque\|transparent`, `--dark` | `plot`'s own picture options, spelling for spelling and refusal for refusal. |

**`smith` is the one verb that owns `--at` itself.** AUT-9's global `--at axis=value` narrows the axes
of a RESULT document and is taken before dispatch; this verb produces no `DataSet`, and its `--at`
says where to EVALUATE. `JsonRun.TakeFlags` therefore leaves the flag alone for this verb by name —
not by the shape of its value, because deciding on the presence of an `=` would make
`smith --at freq=2GHz` mean something different from `smith --at 2GHz`, silently.

**There are no per-primitive edit options** — no `--add-element`, no `--set-value`. The format is the
contract; `new` and `history` already follow the same rule.

### 18.3 The picture goes through `render`, not through a second renderer

The chart is built as the `Plot` the window builds — `SmithPlotBuilder.NewChartPlot` + `Fill`, which
brings the constant-Q arcs, the per-element trajectories, the swept band, the load points, the
conjugate targets, the resolved overlays and the document's markers in the window's own draw order —
placed by `RenderDataDisplay.Place`, and composed and encoded by `RenderDataDisplay.Emit`, which is
the same page, theme, composer and writer `render --data` and `plot` already go through.

The transient chrome rides `PlacedPlot.Overlay`, the field the GUI's own `PlotExporter` fills from
`IPlotOverlay.Draw`, with `SmithChromeState.None`: **nothing hovered and nothing dragged**, because
those are states a live pointer has and an exported picture does not.

**Nothing is narrowed in place.** There is no per-render layer or overlay selection here at all, which
is the cheapest possible answer to `TechnologyCache`'s defect — a shared instance narrowed once stays
narrowed for every later call in the same process, and that is invisible until the second call.

**An overlay row that does not resolve is a WARNING, not a refusal** (`R-smith8-2`): reference material
that is missing must not take the work down with it, and the chart still draws everything that did.

**There is no picture on stdout.** stdout is the result document, `--json` has to co-exist with the
write, and both blocks are present when it does — `result.render` for what was written and
`result.smith` for what was evaluated.

### 18.4 `-o out.s1p` — the band, or one point

The band is the generator table's own span and is always walked (owner instruction, 2026-09-19), so
the file holds exactly the locus the picture draws. A **single-row** table has no band — one row is
one impedance, flat — and the file then holds the one frequency the report is about. That is the only pair of
answers that cannot surprise anyone: a caller who asked for a band and got one point, or the reverse,
would have a file that plots as something they did not run.

**A load is a one-port**, so anything other than `.s1p` is refused rather than padded — a `.s2p` of one
reflection coefficient would be three quarters invented, and it would plot. The refusal is raised from
the ARGUMENT, before the document is read.

**No date comment**, deliberately: the same document written twice is the same bytes, so a caller can
diff two revisions of a matching network and see only what changed about the network.

### 18.5 What the report says, and why the table is the point

With no `-o` the verb prints the reading the window's status strip states — the design frequency, the
generator and load impedances, Γ in polar form, VSWR and the mismatch loss in dB — and then
**the walk, one row per node**, generator first and load last, each with its impedance and its Γ.

The reading alone answers *is it matched*. The table answers *where did it stop being matched*, which
is the question a caller has when the answer is no, and it is the half an exit code cannot carry. It
is also what a caller comparing two revisions of a network actually diffs.

`--json` carries all of it as `result.smith`, including `nodes[]` and, when there is one, `band`.
`vswr` and `mismatchDb` are **absent rather than large** where |Γ| ≥ 1: an active S2P or a
Z1P with negative R legitimately puts the load outside the unit circle, and a finite VSWR reported
there is a lie about a stability result.

### 18.6 Progress, cancellation and exit codes

`RunHost`'s `RunControl`, exactly as `em`, `render` and `rail` ride it. 0 on success; **1** on a
refusal, with the model's own sentence kept whole; **130** on a cancellation, which **writes nothing**
— the bytes are complete before anything reaches the filesystem.

### 18.7 The gate

`tests/Ui.Tests/Smith/SmithCliVerbTests.cs`. The verb run as a PROCESS writes the `.svg` an in-process
`SmithPlotBuilder` + `SmithChartChrome` + `PlotComposer` composition writes for the same document —
**byte-identical, with no exclusion applied at all**, not even the Skia `clipPath` counter the render
gates allow for. Its `.s1p` carries `SmithReadings`' own Γ and is reproducible run to run. Beside
them: the source scan, the three refusals by kind, `--at` against the span and its one-row exception,
the `--set` refusal, exit 130 writing nothing with its vacuity guard, and `--json` co-existing with the
picture.

## 19. `lvs` — does the artwork implement the drawing?

`brief-lvs-11-cli-verb.md`; `docs/design/lvs.md` §8.3.

```
circuitrf lvs <path> [--flat] [--flatten-cell <name>] [--testbench] [--no-reduce]
                     [--recognize] [--set var=expr] [--severity warning|error]
                     [--json] [-o report.txt]
```

It answers the one question a headless client cannot answer any other way: **the design was drawn
twice — as a netlist and as artwork — and do the two say the same thing?** An agent that authored a
`.clay` cannot look at the screen.

### 19.1 It owns no comparison, and that is the whole design

`src/Cli/Lvs.cs` is argument parsing, refusals, reporting and **one call** into `LvsRun.Run`
(R-lvs11-1a) — the same function the GUI panel calls, with the same arguments. §9's rule for the
authoring verbs, unchanged: *an operation that lives only in a verb is not a capability, and a verb
that re-implements one diverges from it silently.* A second extraction, partition, terminal
derivation or correspondence in `src/Cli` would mean a design passed headlessly and was refused when
somebody opened it, and nothing would report the drift. The gate is a comment-stripped source scan
over the whole of `src/Cli` for any of them, plus the assertion that `LvsRun.Run(` appears exactly
once — two calls would be two sets of defaults.

**It is its own verb and is NOT folded into `check`** (R-lvs11-1c, note R-lvs-54). §10's rule is
that `check` must be cheap enough to call after every edit and stops at elaboration; an LVS on a
real board is seconds rather than milliseconds, and a `check` that had become slow is a `check`
people stop running. What `check` *did* gain from that series is the terminal-map validation, which
is cheap and static and which the GUI enforces too.

### 19.2 One verb over the kinds it can answer for

The kind comes from the path through `DocumentKinds.Classify`, exactly as `check` and `render` infer
it (R-lvs11-2a).

| Path | Compared |
|---|---|
| a **cell folder** | its primary schematic against its primary layout — **the default unit** |
| a **workspace** | every cell holding both views; one holding a single view is reported at info and skipped |
| a **`.clay`** | its sibling schematic, in the cell folder that holds it |
| a **`.csch`** | its sibling layout, likewise |

A view file names the CELL, because the cell is the unit of comparison — so all four spellings reach
the same one call.

**A cell with only one of the two views is not an error** (R-lvs11-2b). It is the ordinary mid-design
state, and a verb that failed on it would be a verb nobody runs while a design is being drawn. A
workspace of nothing but land patterns therefore exits 0 and says, per cell, which view is missing.

**Any other kind is a refusal BY KIND** (R-lvs11-2c) — `render`'s own rule: the sentence names what
the path *is*, because "circuitRF cannot read this" and "circuitRF reads this and `lvs` does not
compare it" are different answers and only one of them says what to do next. A foreign extension
goes through `convert`'s own content classifier first, so a GDSII or Gerber file is named rather than
called unknown.

**`--set var=expr` lands in the design's own scope before elaboration**, exactly as §5 spells it for
every run verb. It is here because a design whose component values depend on a configured global has
more than one correct layout, and a caller must be able to say which. It reaches the SCHEMATIC side
and, there, the resolved parameter values the property pass compares: LVS reads its topology from
the drawing's own instances and nets rather than from the elaborated netlist, and the artwork is
already drawn.

**`--recognize` reads devices out of COPPER as well as out of instances, and it is OFF by default**
(`brief-lvs-14-recognition.md` R-lvs14-1d; `lvs.md` §4.1 tier 3). circuitRF's layout is
instance-bearing: a device is already a first-class object in the file, so the primary reading is
correspondence rather than recognition, and turning this on for a design circuitRF authored would
re-recognise devices it already knows, from geometry, less reliably than reading the instance that is
right there. It exists for artwork that carries no instances at all — a hand-drawn MMIC device, a
GDSII import whose hierarchy was flattened away, a Gerber board read back as polygons.

It is off per RUN and off per TECHNOLOGY, and both halves matter: the deck is a `DeviceRules` block
in the `.ctech`, and a process that declares none recognises nothing whatever the flag says, which is
not an error. A run that recognised anything reports `lvs.recognize.in-use` at info naming the
technology and the count, so a clean report is never mistaken for the stronger claim — recognition
answers *what does this copper look like*, never *is this the device the process actually makes*.
Every candidate it rejected is reported with its reason, and a recognised device carries no
designator, so it can only ever be matched structurally.

The deck itself is checked by `circuitrf check <tech.ctech>`, before any run: an unreadable region,
an unknown `Kind` (listing the real ones), a formula naming something neither measured nor declared,
and a cyclic constant are all technology problems, because a deck that fails at run time instead is a
deck that fails during the one operation the user wanted to succeed.

### 19.3 What it writes, and what it does not

**stdout is the result and the result is the report** (R-lvs11-3a/3b): a summary line per cell, then
the findings grouped by severity, each naming the designer's own objects — un-reduced, so a
collapsed four-finger device names all four — with the technology, the reduction mode and both
sides' counts on the face of it. Progress and refusals go to stderr.

`--json` projects `LvsRunResult` and **adds nothing** (R-lvs11-3c). Every finding travels as its
`Diagnostic`: a stable `lvs.` id and typed arguments, so a caller reads the layer, the coordinate or
the two values **without parsing the sentence back apart**. The id is the contract; the sentence is
not. The findings are in the document's own `diagnostics` array as well, which is where a caller
that does not care which cell produced what reads them; `result.lvs` carries the per-cell structure,
the marker box and the waiver state, which a flat array cannot.

**Each cell also carries a `turned` array** (brief LVS 16): every part on that cell's own layout
placed end for end, as `{refdes, instance, land1: [x, y], land2: [x, y], margin}` in DBU. It is
**uncapped**, where the `lvs.device.turned` findings stop at 20 per id, and it is everything a caller
needs to make the fix itself — the verb stays read-only: move the instance to `land1 + land2 − (x, y)`
and add 180° to its rotation, and each land then sits exactly where the other one was. A part inside
a placed cell is reported as a finding under its placement but is not in the parent's array, because
its index is that cell's; it is in the cell's own entry when the cell is compared on its own account,
which a workspace run does.

**`-o report.txt` is the only thing this verb ever writes, and with no `-o` it writes nothing at
all** (R-lvs11-3d). LVS is read-only on §10.1's terms, so it runs on a read-only tree and on a
workspace another process has open — asserted by mtime over a copy of a whole workspace, which
catches a re-save that happened to write identical bytes.

**It honours waivers and does not create them.** A waiver is a deliberate, reasoned act with a
sentence attached, written in the editor beside the thing being waived; a waived finding is still
reported here and merely not counted.

### 19.4 Exit codes

**0** when nothing at or above `--severity` was found, **1** otherwise; the default threshold is
`error`. A run holding warnings and no errors **exits 0 and still reports them** — §10's rule for its
reason: the alternative makes the exit code useless in CI. A refusal exits 1 with the producing
component's own sentence and carries **no `lvs` payload at all**, so a run that could not happen
cannot be read as one that concluded something with a note attached. **130** on a cancellation,
through `RunHost`'s `RunControl` like `em` and `render`, and nothing is written.

**There is no 2.** Nothing here converges; LVS runs no solve, ever.

### 19.5 `serve`

The tool falls out of the verb with no second implementation, and its result is the `--json`
projection (R-lvs11-5a/5b). This is the surface the capability matters most on, for the reason at the
top of this section.

### 19.6 The gate

`tests/Ui.Tests/Lvs/LvsCliVerbTests.cs`. The one that matters is the first: the verb run as a
PROCESS reports exactly what an in-process `LvsRun.Run` reports — same findings, same ids, same
objects, same order — which is what makes *"a design that passes headlessly passes when it is
opened"* true rather than hoped for. Beside it: the correct board clean and the six-fault board
naming all six, warnings-only exiting 0 with `--severity warning` flipping it to 1 and changing
nothing else, all four document kinds resolving to one comparison, the single-view cell skipped at
info, three refusals by kind, the mtime proof that nothing is written, 130 with its vacuity guard,
the typed arguments read as values, `--set` distinguishing three answers on one board, the source
scan, and `serve` returning the identical payload.

**One measured correction to the brief.** Its gate 11 asks that `--no-reduce` and `--flat` *change
the counts* on the correct board. They do not, and cannot: nothing on either example board collapses
and the MMIC's only sub-cells are leaf parts, so both flags leave every count identical. What they
do change is what the run SAYS it did — the mode is on the face of the human report and of the
document, both sides, every run — and that is what the gate pins instead.

## 20. The installed CLI — the `circuitRF` executable is the command line

**Every release through 1.0.0-beta.32 shipped no command-line driver at all** (AUT-13). All three
packaging scripts published `src/Ui` only, `src/Ui` did not reference `src/Cli`, and `Program.Main`
handled no verb — so `circuitRF serve` opened a window, and on Linux, where `/usr/bin/circuitrf` and
`~/.local/bin/circuitrf` link to the application, the documented `circuitrf sparam amp.cnl` started
the GUI and handed it `sparam` as a file to open. Every CLI gate stayed green throughout, because
every one of them launches `src/Cli/bin`.

### 20.1 One executable, dispatching on its first argument

The owner's two requirements — no meaningful size, and the command is called `circuitRF` — point at
one design. Each application is a self-contained single-file publish of 130–143 MB carrying its own
runtime, Avalonia and Skia; a second self-contained executable would be another copy of all of it,
×15 artifacts, for code that is ~0.67 MB. And it could not be called `circuitRF` anyway: it would sit
beside the GUI's `circuitRF.exe`, or inside the same `Contents/MacOS/`, on file systems that are
case-insensitive by default.

So `src/Ui/Program.cs`'s `Main` begins:

```csharp
if (args.Length > 0 && CircuitRF.Cli.CliEntry.IsVerb(args[0]))
    Environment.Exit(CircuitRF.Cli.CliEntry.Run(args));
```

**First, and before every line that was already there**, each of which is wrong for a CLI call and
fails silently: `CrashReporter.Install` (a CLI exit is not a GUI session), `AppRelaunch` and
`ReleaseNotesGate` (a CLI call is not a launch), `UpdateStartup.RunBeforeUi` (it applies a staged
update and HANDS THE PROCESS OVER — `execv` on Linux — so `circuitrf check` could become a GUI launch of
the new version), and the Windows mutex / Linux lock / socket (a CLI call made while the window is open
would take the "not first" branch and forward its arguments to the window). `ExternalWorkerPolicy` is
left out as well, so the installed CLI behaves as `src/Cli`'s own executable does. Avalonia is never
initialised on that path: no `AppBuilder`, no `NSApplication`, no Dock icon. Only circuitRF's entry
point does this — harmonicaRF and wBond have no CLI (out of AUT-13's scope).

**`IsVerb` is answered by the switch `Run` dispatches on** (`CliEntry.Dispatch`), plus `--version`,
the one first argument that is not a verb. No list of verbs exists anywhere else and `src/Ui` names
none. It compares the WHOLE argument, lower-cased as `Run` does — never its file name — which is what
keeps opening a document untouched: a double-click delivers a full path (Windows `"%1"`, Linux `%F`)
or, on macOS, an Apple Event with no argument at all, so a file literally named `check` arrives as
`/home/x/check` and is not a verb. The corollary is that **the verb must come first** on the installed
executable; `circuitrf --json check .` reaches the GUI. (`JsonRun.TakeFlags` already assumed the verb
leads — `smith`'s own `--at` is decided on `args[0]`.)

`--version` prints `JsonRun.Version()` — the assembly's `InformationalVersion`, stamped from the
`VERSION` file — and nothing else, and exits 0. It is not a document: a caller asking which build
answered has not yet decided how to talk to it.

### 20.2 A library, not a reference to the executable

`src/Ui` referencing `src/Cli` directly builds and publishes — measured — but the publish tree then
carries a framework-dependent `CircuitRF.Cli` apphost with its `.deps.json` and `.runtimeconfig.json`
beside `circuitRF`: three files in every installer that cannot run there, since no shared runtime is
installed. `ValidateExecutableReferencesMatchSelfContained=false` would silence NETSDK1150/1151 without
removing them. So the verbs are `src/Cli.Verbs/CircuitRF.Cli.Verbs.csproj`, which compiles
`src/Cli/**/*.cs` **where they stand** (minus `Program.cs`, `bin/`, `obj/`). Moving them would have
broken every source scan that names one (`Authoring.cs`, `History.cs`, the second-`CnlWriter.Write`
scan), dozens of document references, and `dotnet run --project src/Cli`, which needs exactly one
project file in that folder. The `InternalsVisibleTo` grants moved with the code: `CircuitRF.Render`
now grants `CircuitRF.Cli.Verbs`, and the verbs grant `CircuitRF.Ui.Tests` and `CliSmoke`.

Measured growth of the published executable, every RID, before → after: **+668,818 to +677,648
bytes**, which is `CircuitRF.Cli.Verbs.dll` (668,160 bytes) and nothing else; no file was added to any
publish tree. harmonicaRF and wBond carry the same DLL unused, because the three applications are one
`.csproj`.

**What the application's module initializers change.** `src/Ui` has seven `[ModuleInitializer]`s and
they run before `Main`, so the installed CLI gets them and `CircuitRF.Cli.dll` does not. Each only
installs a seam — the PCell generator source for `CellPins`, the Verilog-A cache directories and
preferred compiler, the git path, a Data Display note sink (a no-op until `CrashReporter` is
installed), a wBond default, and a `NumericUpDown` property hook. Measured: `check --json` over all ten
shipped examples and `lvs --json` over three are byte-identical through both doors. The one seam that
can change an ANSWER is the PCell generator source, and only for a PCell cell written before pins were
persisted — there the installed CLI resolves its pins exactly as the GUI does, which is the better of
the two answers. The Verilog-A compiler and the git executable follow the user's GUI preference when
it is set.

### 20.3 Windows: the launcher stub, and `circuitRF.com`

Two routes reach the CLI on Windows, and `packaging/windows/stub/circuitrf-stub.c` serves both.

1. **A program spawning `circuitRF.exe` with pipes** — every MCP client. In a per-user install that
   is the stub, which starts `app-<version>\circuitRF.exe`. It now sets `STARTF_USESTDHANDLES` with its
   own three handles (inheriting them makes them VALID in the child; only the flag makes them its
   stdio), and it raises its `MessageBox` only when it has no pipe, file or console to write the
   reason to — a modal dialog on a headless agent waits for a click nobody makes.
2. **A person typing `circuitrf` in cmd or PowerShell.** A GUI-subsystem executable gets no console
   and neither shell waits for it. So the same source is compiled a second time with `-DCRF_CONSOLE`
   for the CONSOLE subsystem and installed as `circuitRF.com` beside `circuitRF.exe` in both scopes.
   **Windows starts the GUI-subsystem child with NO console and drops the console handles it is
   given** (they arrive as 0), so `Program.Main` attaches to the caller's console before a verb runs
   (`src/Ui/WindowsConsole.cs`): the parent's, else the shell behind the per-user launcher stub. Only
   missing handles are replaced, so a pipe, a file and `NUL` are untouched, and text goes through
   `WriteConsoleW`, so no code page is changed. It lives in the application because an update never
   replaces the `.com`. The `.com` ignores Ctrl+C while the child is attached to its console, so the
   child cancels cleanly; with a child that is not (the window), Ctrl+C ends both as before.
   `PATHEXT` puts `.COM` before `.EXE`, so a typed `circuitrf` reaches it, while shortcuts, every
   association (`TargetFile="CircuitRfExe"`) and `CreateProcess("circuitrf")` — which appends `.exe`
   — still reach the `.exe`. With no `current` file (a per-machine install) it starts the
   `circuitRF.exe` beside it. It ties the child to itself with a kill-on-close job, so Ctrl+C in the
   console does not leave a solve running in the background; `SILENT_BREAKAWAY_OK` limits that to
   the direct child, so the GUI's own Relaunch successor and the device workers are never killed
   with it. Both stub builders read the subsystem back out of the PE and refuse a wrong one — 2 for
   the stub, 3 for the `.com`.
Checked from a real console on Windows 11 arm64 (2026-12-17): cmd and PowerShell, per-user and
per-machine layouts, the `.com` and the `.exe` typed, `>file`, `2>nul`, `| findstr`, the exit code,
and Ctrl+C on a running install.

Both MSIs add `INSTALLFOLDER` to `PATH` (`Part="last"`): the user's for per-user, the system's for
per-machine, removed on uninstall. It is the folder that never changes across updates — never an
`app-<version>` folder.

### 20.4 The packaging gate: run what was built

`tools/CliSmoke` is the gate that was missing for 32 releases, and every packaging script runs it
against the tree that goes into its installers — `Contents/MacOS/circuitRF` in the bundle about to be
imaged, `publish/linux-*/circuitRF`, and on Windows the stub laid out as a per-user install
(stub + `current` + a copy of the publish tree), because that is the pipe route MCP clients take.
It fails the build unless `--version` prints exactly the `VERSION` file, `reference --json` exits 0 and
parses, and `serve` answers `initialize` with `serverInfo`, answers `tools/list` with exactly the tools
`ToolCatalog` defines plus `batch` — compared with the catalogue, never a count — and exits 0 when stdin
closes.

An architecture the build machine cannot execute is reported as **NOT SMOKE-TESTED** and fails the run
at the end unless `CRF_ALLOW_UNSMOKED=1`: x64 on Apple Silicon needs Rosetta, the other Linux
architecture needs qemu's binfmt handler, and Windows on ARM runs all three. The `.com` cannot be
checked through a pipe — a pipe is the one condition it does not exist for — so it is checked by hand
from a real console at a phase boundary (`packaging/RESOLVED.md`).

Source-tree halves, in `tests/Ui.Tests`: `Cli/InstalledCliTests.cs` (dispatch order, `IsVerb` over every
shape a double-click delivers, `check --json` byte identity through the application executable, the
update guard) and three text gates in `PackagingScriptTests` (the smoke step in all three scripts,
double-click routes still targeting the `.exe` and `%F`, the `.com`'s subsystem demand).

## 21. `impedance` — Trace Impedance Analysis, headless

`circuitrf impedance <layout> [--target 50] [--tol 10] [--warn 20] [--max-freq 6GHz] [--layers "A,B"] [--max-width <um>] [--severity warning|fail] [-o report.pdf [--report full|summary]]`

**It owns no analysis and no page.** Every number is `TraceImpedanceAnalysis.AnalyzeFile`
(`src/Design/Layout/Em`) and every pixel of the PDF is `TraceImpedanceReportDocument.Pdf`
(`src/Render/Renderers`) — the two calls the layout editor's Impedance Analysis dialog makes — so the
headless report and the exported one are the same document. `src/Cli/Impedance.cs` is argument
parsing, the layer-name lookup, refusals and reporting.

- **Input.** A `.clay`, or a cell folder (its primary layout view). Anything else is refused by KIND
  (`impedance.path.not-a-layout`).
- **Layers by NAME, refused with the names that exist.** `--layers` resolves against the layout's own
  technology; a name that is not a stackup-bound copper layer is `impedance.layers.unknown` listing the
  copper layers. A review that quietly analysed fewer layers than it was asked for reads exactly like
  one that found nothing wrong.
- **Units.** stdout and the PDF speak the layout's own `DisplayUnit`; `--json` is µm throughout, so a
  script reads one unit whatever the layout says.
- **Three tiers** (brief-impedance-1): every trace is PASS / WARN / FAIL and every finding a warning or a
  fail, graded in `TraceImpedanceAnalysis` and nowhere else. `--max-freq` requires its unit, the rule
  every CLI frequency follows.
- **Exit codes**, on `check`'s convention. 0 nothing fails (warnings are reported and still exit 0); 1 one
  fails, is unsolved, or the run is refused — and with `--severity warning`, one warns; 130 cancelled.
  **A cancelled run writes the layers that finished** (owner, 2026-09-25) — the analysis is layer by
  layer so that stopping a long run keeps what it has done. This is the one verb where a cancellation
  writes anything, and the report's first page says it was cancelled.
- **The findings are the report, not diagnostics.** Every `impedance.` id is a refusal of the verb's
  own; a failing trace is the verb working.
- **`--diff-target`** sets the review's `DifferentialOhms` for the run and `off` clears a saved one. Which traces are a pair is
  `TraceImpedanceAnalysis.FindPairs`'s to say. **`--fix`** prints `TraceRun.FixFor` at the cut that stands for each trace not passing. It
  is asked for because it costs several solves a trace.
- **`--report full|summary`** (brief-impedance-9) picks the PDF's style, `TraceImpedanceReportDocument.Pdf(report,
  style)`. **The default is Full and stays Full** (owner decision D1 (a)): a script that exported Full yesterday gets
  Full today. Only the panel pre-selects Summary, past 50 pages (`TraceImpedanceReportDocument.SummaryAbovePages`);
  past the same length a Full written WITHOUT `--report` carries the warning `impedance.report.long` with both page
  counts, laid out by `PageCount` rather than written twice. Anything else is
  `impedance.args.unknown-report-style`. `--json` is unaffected: it always carries everything.
- MCP: the `impedance` tool, single-mode, `path` positional (`ToolCatalog`); `path` is optional so the
  calculator below is reachable as the same tool.

### 21.1 The line calculator — `impedance --tech <t> --layer <name> (--width … | --z0 …) [--gap g] [--freq f]` (AA-3)

A MODE of `impedance`, not a verb (owner's answer to brief-agent-authoring-overview AA-3): that verb owns
the cross-section, and the question is the same one asked before the line exists. `--tech` selects it.
**It owns no analysis**: every number is `LineCalculator.Calculate` (`src/Design/Layout/Em`), and
`src/Cli/ImpedanceLine.cs` is the technology lookup, refusals and reporting.

- **Two columns, neither a second copy.** The model column is an MLIN *elaborated* — a one-instance test
  bench with `MicrostripSubstrateInjection.BuildOverrides` for the layer's conductor, through the
  `Elaborator`, asked `MicrostripLineModel.LineParameters`, which is what its `Stamp` calls (the method
  was split out of `Stamp` for this, with the sum order kept so stamps are bit-identical). The
  cross-section column is `TraceImpedanceAnalysis.Analyze` on a layout built in memory: one straight line
  20 widths long, and for `--gap` ground strips 10·(W+G) wide either side, selected by a pick so the
  strips are copper and never traces under review. Gate: `tests/Ui.Tests/Em/LineCalculatorTests.cs` —
  the model equals an elaborated `.cnl` MLIN field for field with `==`, and the cross-section equals
  `AnalyzeFile` on a `.clay` with the line drawn elsewhere and at another length.
- **Synthesis per column.** Model: `HammerstadJensen.SynthesizeWidth` (bisection on the static
  `Compute`, 60 halvings over W/h ∈ [0.01, 100]) — the MLIN parameter editor's Z0 field calls the same
  function. Cross-section: a bracket grown ×1.6 from the model's width (or H), then false position on
  ln W with the Illinois step, to **one DBU** (1 nm); at most 60 solves. Both target the STATIC Z0.
- **`--tech`.** A `.ctech`; a `.clay` by the layout's own resolution; any other file or folder by the
  walk a schematic there uses (nearest `.cws`, its default technology) — because that is the substrate an
  MLIN there elaborates on; else a shipped id. Nothing resolving is `impedance.tech.none`/`not-found`.
- **Refused, not ignored:** a layout path with `--tech` (`impedance.line.path-not-used`), any
  layout-review flag (`impedance.line.option-not-used`), `--z0`/`--gap`/`--freq` without `--tech`
  (`impedance.line.tech-required`), a layer the technology lacks (`impedance.layers.unknown`, listing).
- **`--json`** is `impedanceLine`, lengths in µm, loss in dB/mm. Exit 0 when every row has an answer in
  every column it can have one in (a coplanar line has no model, which is said, not failed), 1 when a row
  has none or the calculator is refused; a column that could not answer is `impedance.line.unanswered`.

## 22. `solver` — the 3D solver install assistant, headless

`circuitrf solver list [--capability gpu]` · `circuitrf solver install <palace|gmsh|openems|emerge|ngspice> [--version <v>] [--yes]` ·
`circuitrf solver remove <palace|gmsh|openems|emerge|ngspice> [--version <v>] [--yes]` · `circuitrf solver remove --all [--yes]`

The tool ids are `Em3dSolvers.Tools` (brief-emi-2) followed by `CircuitSolvers.Tools` (brief TRN-7: ngspice, listed last, as
Settings ▸ Solvers' Circuit group is at the foot of the tab), and the usage and diagnostics list them from there. EMerge's row in
`--json` also carries `tier`, its probe's sparse-solver tier.

(brief-em3d-24 R-em3d24-7; `em-3d.md` §7.2's "a build machine installs the same way the GUI does".)
**One verb with nouns, on `history`'s pattern** (owner decision D1); brief-em3d-25 added `remove`.

**It owns no install logic.** `list` is `SolverStatus.Of` — the call each Settings ▸ Solvers row makes —
and `install` is `SolverInstaller.Consent` then `SolverInstaller.Install` (`src/Design/Em3d/Install`),
which the Settings row and a 3D run's *Install …* action call too. `src/Cli/Solver.cs` is argument
parsing, the consent refusal, progress on stderr and reporting; a comment-stripped source scan in
`SolverInstallTests` holds it (and the GUI runner) to that.

- **`list --json` is `solvers`**: per tool its id, state, path, version, route, whether the version is
  validated, the install command when one would work, and each probed capability with a stable id —
  `driven`, `wave-ports`, `eigenmode`. That id is how an agent learns, before writing a 3D setup,
  whether an eigenmode or wave-port run can happen on this machine; the MCP `solver` tool is this.
- **Nothing is fetched without `--yes`.** Without it the verb prints the consent text on stderr — the
  program and version, every upstream URL and how each is checked, where it installs, what it cost when
  measured and on what machine, the ParMETIS sentence for Palace — and exits 1
  (`solver.install.consent-required`). It creates nothing, not even the state directory.
- **A missing prerequisite is a refusal before any download**, naming the one command the user runs for
  the detected distribution (`solver.install.refused`). circuitRF never runs `sudo`.
- **Progress** is one stderr row per stage, keyed on the stage's name, and the stage's live figure (bytes
  downloaded, the Spack packages being built) at most every two seconds. A Palace build prints
  *package k of N*, N from Spack's own plan. Every row carries the time so far, and **nothing is ever
  quiet for more than 30 s**: a `still running:` row follows (`InstallProgress`). Before anything slow
  it says what it is doing (the Linux subsystem can take a minute to answer), and once the install
  starts, how long to expect: the recipe's measured time, else the range measured for the same program
  installed the same way elsewhere (`SolverInstaller.ExpectedTime`). `list` and `remove` say what they
  are doing too. An update says *Updating Palace 0.18.1 to 0.20.0*.
- **Ctrl-C cancels cleanly**: the running step's process tree is stopped and nothing is published. A
  second Ctrl-C ends the process at once. On Windows this needs the `circuitRF.com` of a current
  installer (§20.3); an older one ends the command at once.
- **Exit codes.** 0 installed or already installed (the program's path on stdout and in `--json`
  `outputs`); 1 refused or failed, with the report on stderr (`solver.install.failed` carries `step` and
  `log`); 130 cancelled.
- `list` exits 0 whatever it finds; each tool's line says found or not, the route, the version, whether
  it is validated, each capability probe, and — where installing would change what a run finds — the
  command that installs it here.
  It also lists each home circuitRF installed, with the command that removes it.

**`remove` (brief-em3d-25)** is `SolverUninstaller.PlanOne`/`PlanAll` then `SolverUninstaller.Remove` —
what each Settings row's *Uninstall …*, *Remove all 3D solvers* and the Windows Apps-list uninstall call.

- **Only what circuitRF installed.** A tool found any other way is `solver.remove.refused`, naming where
  it was found and that circuitRF did not install it. Several installed versions and no `--version` is
  the same refusal, listing them.
- **Nothing is removed without `--yes`.** Without it the verb prints the confirmation on stderr — each
  home, its size measured now, that removal is permanent, what reinstalling cost on this computer, that
  documents are untouched — and exits 1 (`solver.remove.consent-required`). With `--yes` the
  confirmation is not repeated; the report names what went.
- **Refused while in use** — by a 3D run in any process (each holds an `in-use.<pid>` lock in the home;
  a dead pid's lock is ignored and deleted) or by an install of that tool. `--all` is all or nothing.
- **Exit codes.** 0 removed (each home in `--json` `outputs` as `removed`); 1 refused, or
  `solver.remove.incomplete` when files could not be deleted — the home is already out of discovery's
  sight (renamed `<home>.removing`), the files are listed by path, and the next `remove` finishes it.
- **There is no `circuitrf uninstall`** (R-em3d25-4c): a build machine runs `solver remove --all --yes`
  and then the platform's own uninstall.

**Palace on Windows (brief-em3d-26).** Both nouns reach the Linux subsystem through the same functions
the Settings row calls, so the verb gained no code of its own beyond one call:
`SolverInstallPlan.For` picks the recipe and the installer — natively everywhere else, and for Palace on
Windows brief 24's LINUX recipe run inside a WSL 2 distribution (the location setting's, else the
default one). A subsystem precondition — the feature not enabled, virtualization off, no distribution,
a WSL 1 one, a distribution that does not start — is `solver.install.refused` carrying the one step that
fixes it; nothing starts. `list` names the distribution a Palace was found in, offers `install` "inside
the Linux subsystem", and lists a home installed there by its mirrored record, which it reads without
starting the subsystem. `remove` of such a home renames and deletes it inside the distribution and then
the mirror; it is `solver.remove.refused` while the distribution cannot start. Headless there is no
location preference, so the verb always acts as *Automatic*.

## 23. Generated cells — every geometry verb rebuilds them, or refuses

`brief-generated-cells-2-headless-regeneration.md`. A placed PCell — a built-in microstrip element, an
`smt:` land pattern, a kit's script-drawn cell — is an instance of a cell folder under the workspace's
`.generated-cells/`, which is a **cache**: nothing commits it, and an unpacked archive, a
`history clone`, a CI checkout or a workspace nobody has opened since a generator changed does not have
it. Until this, a headless verb resolved such an instance only if a GUI session had already written the
folder; otherwise the flatten dropped it with a warning and the verb went on to give a complete,
plausible answer for a board with parts missing — a rail with no land patterns, an LVS against missing
devices, a Gerber with no pads.

### 23.1 One rebuild, the application's

Every verb that USES layout geometry — `render`, `check`, `lvs`, `explain --extents`, `rail`,
`impedance`, `em`, `convert` from a `.clay`, `netlist` on a board — first calls
`GeneratedCellsRun.Prepare` (`src/Design/Layout/PCells`), which walks what the layout PLACES (and the
hierarchy under it, never the rest of the workspace) and rebuilds each placed generated cell from the
placing layout's snapshot through `GeneratedCellsLifecycle.Rebuild` — the step the application's own
workspace open takes, so an open document and a CLI run can never generate different artwork.
`src/Cli/GeneratedCells.cs` owns no generation: it is the flag, the choice of target, and the sentences.

| Verb | Where a rebuilt cell goes |
|---|---|
| `check`, `explain`, `render`, `lvs` | **in memory, for the run** (`GeneratedCellOverlay`). These promise to write nothing, and they still write nothing. |
| `rail`, `impedance`, `em`, `convert`, `netlist` | the workspace's `.generated-cells/`, as the application would, so the next run is free — **never on a read-only workspace** (SL2), which falls back to memory. |

**A headless run edits no document.** The application answers a STALE cell (its generator or
technology changed, so its snapshot now builds under a new name) by repointing the instances and saving
the layout; a CLI run redirects the stale folder to the rebuilt one for its own duration instead, and
never prunes. The artwork is the same; the `.clay` another process may have open is untouched.

### 23.2 What cannot be rebuilt is a refusal

A placed generated cell that is **not on disk and cannot be rebuilt** — no snapshot to rebuild from, a
generator nothing provides, a kit that is not allowed to run or has no interpreter, a generator that
throws — makes every verb above exit **1** with `cli.generated-cell.unbuildable`, naming the cell, its
generator, the layout that places it and why. Nothing is run and nothing is written: a number computed
without a part cannot show a placeholder the way a window can. `check` reports the same thing as the
ERROR finding `check.generated-cell.unbuildable`, so its exit code carries it; `lvs` counts it as an
error for that cell and compares the rest.

A cell that IS on disk but whose generator cannot be asked whether it is current is used as it is, with
a `cli.generated-cell.note` — the application's open does the same.

The sentence is `GeneratedCellsLifecycle.CouldNotRebuild`'s, and the application's Messages line says
the same one for the same cell (it keeps its placeholder), so a user who has seen one has read the other.

### 23.3 A kit's scripts run only under trust — `--trust-kit`

A kit's generator is a script, and circuitRF runs one only with consent (`PCellTrustStore`). A headless
run cannot ask, so it honours:

1. **a decision already recorded on this machine** — read from the per-user `preferences.json` by the
   key the Settings store writes, and never written back; and
2. **`--trust-kit <dir>`**, which allows the kit whose generator manifest is in `<dir>` for THIS run
   only, and is taken before dispatch like `--kits`, so every verb has it.

3. **under `serve`, the person's answer to circuitRF's own question** — below.

Anything else is a refusal naming each kit that was not allowed and the exact flag that would allow it
(`cli.generated-cell.kit-not-allowed`, a note beside the refusal).

**`serve` asks the person, never the agent.** When a client declares the `elicitation` capability at
`initialize`, and a call needs a MISSING cell from a kit nobody on this machine has decided about, the
server sends `elicitation/create` and the run waits for the answer. The client shows the question to its
user; the agent driving the tools never answers it, and no tool argument can. Its one field, `allow`,
is a required boolean that defaults to false, so a form accepted without being read grants nothing.

- **Allow** holds for the life of the server, and one question covers every later call. **Decline** is
  remembered too, so a session is not nagged; **a dismissal** is not a decision, and the next call that
  needs the kit asks again.
- **Nothing is written.** A grant given to one agent session is not a machine-wide one: it never reaches
  `preferences.json`, and circuitRF asks again in a later session.
- **Never asked:** a kit recorded on this machine as NOT allowed (the person already refused it, and a
  headless question must not be a way round that); a cell that is on disk (it is used as it is, and a
  question about artwork that is already there would train the reflexive "Allow"); a client that did not
  declare the capability, which gets the refusal it always got — worded for a client, since it cannot
  pass a flag.
- The request is the only one the server ever sends. Its answer arrives on the reader thread and is
  handed to the waiting run (`JsonRpc.Request`/`Deliver`); a cancelled call or a disconnect releases it. **A flag, not a prompt and not an
environment variable**: a grant has to be visible in the command that used it, and a variable left
exported would quietly grant every later run in that shell. The spelling names the directory because
consent is keyed by the directory — the same key the application records.

### 23.4 The gate

`tests/Ui.Tests/Cli/GeneratedCellsHeadlessTests.cs` runs the CLI as a process on a board whose copper is
cut under one land-pattern pad, so the part is load-bearing: `rail` gives the same answer with
`.generated-cells` deleted as with it present and rewrites the folder byte for byte; `render`, `check`
and `lvs` agree with and without it and leave it deleted; an unbuildable cell is a refusal and a check
error; a kit's cell is refused without trust, naming the kit and the flag, and with `--trust-kit` the
folder written is the application's placement's, byte for byte. Through `serve`, a client that can ask
is asked once and an Allow rebuilds the cell; a Decline is a refusal and is not asked again; a client
that cannot ask is never sent the question.

## 24. `opt` — the Optimizer window's run, headless

**brief-tuneopt-11.** `circuitrf opt <path.csch|path.cnl>` runs the design's `tune`, `goal` and
`optimize` lines (`reference tuning`, `goals`, `optimizers`) and reports what it found. It follows the
run-verb anatomy (§3): parse, read, run, report, export.

### 24.1 It owns no optimization

The run is `OptimizationRun` (`src/Design/Optimization`), the object the Optimizer panel drives, over the
`PreparedCircuit` Simulate prepares — `FromSchematic` for a `.csch`, `FromFile` for a `.cnl`. The best
point's full results come from `CircuitEvaluation.Evaluate`, as the panel's finish re-evaluates it.
`src/Cli/Optimize.cs` is argument parsing, the flag overrides, the two narrowing flags, reporting and the
one opt-in write. The gate `OptParityTests` runs the verb and the panel's headless view model on the `Optimization`
example's L-section (TO-12), with the algorithm and seed its schematic saves, and compares best values,
cost and evaluation count exactly.

### 24.2 Flags override the file for this run only

`--algorithm`, `--max-iter`, `--max-evals`, `--time` (seconds, or a number and `s`/`ms`/`min`/`h`, with or
without a space — `600`, `90s`, `10min`, `10 min` and `1.5h` alike, through `TuningValidator.TimeLimitSeconds`,
the one reader the `optimize` line's `timelimit=`, `yield center --time` and the MCP `time` share; a refusal
quotes those spellings, EMB-5 R-emb5-7),
`--cost lsq|minimax`, `--analyses goals|all`, `--parallel`, `--seed` replace the `optimize` line's keys
for this run; `--set` overrides a global as every run verb does. `--vars key,key` and `--goals name,name`
narrow to a subset of the file's opt-enabled entries and enabled goals — a name outside that set is a
refusal listing the set, and **a whole complex key (`--vars ZL`) is a refusal naming its four parts**,
since a complex value is optimized by its parts (overview D18). A narrowed-out entry keeps its range,
because a complex value's ranges hold together whatever the flags. `--snap` is TO-8's snap and polish at
the end; `--sensitivity` adds a sensitivity pass at the best point (n more evaluations, never unasked);
`--show-iterations` reports every iteration as well (§24.3). Preferred values snap to the SHIPPED ladders: the
user's own live in the GUI's preferences, which a headless run has none of. `--corners all|none|a,b` replaces the
optimize line's `corners=` (brief-yield-7): every goal must then be met at the nominal and at each corner at once,
one evaluation per corner per point; a statistical corner replays the `<design>.yield.npy` beside the design when it
is the run the corner names (`yield.md` §11).

**Nothing is written to the design's values** (overview D14). The values are REPORTED as the text the
schematic would hold, so an agent that wants them writes the file. **`--save-preset <name>`** is the one
write: the best values as a preset in a `.csch`'s tuning block — `TuningPresets.LockIn`, the Optimizer's
own Lock in — after a `BeforeBatch` checkpoint when the workspace keeps a history; the file goes back
through its own persistence, so every other byte is unchanged (gated). A `.cnl` is refused: the preset is
a line the caller adds. A preset name Lock in would refuse is refused before the run, not after it.

### 24.3 Output and exit codes

stdout: the finish reason, the best cost, a variables table (key, start, best, min, max, railed — a part
of a complex value is its own row, followed by one line per value, `ZL  80+0j Ohm → 107.551763917658-48.0049696570421j Ohm` — the
text Push would write, at its full precision) and
a goals table (name, met, value, where on the axis, margin — and, across corners, the `binding` corner, whose
values every other column is; `Corners:` above it names the points and what one costs). **A met goal reports its TIGHTEST point** —
the one closest to its limit — and its margin, the slack there in the expression's own unit; an unmet
goal reports its worst point and −(violation). `--json` carries the same as `result.optimize` plus the
snap and the sensitivity when they ran, and — for a part — the `whole` value beside it, as `explain
--tunables` does. Across corners each goal carries `corner` (the binding one) and `perCorner` (met, value, at and
margin at each), and the report `corners` and `evaluationsPerPoint`. A multi-objective run (`algorithm=nsga2`,
`tuning-optimization.md` §11a) adds a `Front (N members):` table after the goals — one row per member, each goal's
value and its own cost, then each value key as Push would write it — and `result.optimize.front` (values, cost,
and per goal its name, value, cost and met); `-o` and `--history` write group `pareto` beside `opt`.

**The final result is the default, and the whole default** (owner decision, 2026-10-07): an optimization
of a few hundred iterations would otherwise hand a script or an agent hundreds of lines it did not ask
for. `--show-iterations` adds each iteration — a line on stderr
(`iter 12 · 140 evals · best cost 0.0123 · goals met 1/2 · 3 infeasible`) and an entry in
`result.optimize.perIteration` (iteration, evaluations, best cost, goals met, failures, infeasible, stage,
the best values so far). The document carries no cubes: `-o`
writes them (`.npy` only — the one format that keeps the results and the `opt` group apart), stamped with
the tuned-values provenance.

Exit: **0** every enabled goal met · **3** finished with a goal unmet · **1** refused (before the run, or
a goal that cannot be scored at the start point) · **2** no evaluation converged · **130** cancelled,
writing nothing (§7).

### 24.4 Over the protocol

`run analysis=optimize` is the same verb (§11.1): every flag is an argument (`maxIter`, `savePreset`,
`showIterations` …). `result=summary` (`--result summary`) is accepted here and on `montecarlo`, `yield`,
`corners`, `center` and `doe` (EMB-5 R-emb5-8; `JsonRun`'s `ReportSummaries`): the outcome, the values as text and
each goal's margin and binding corner, with the per-corner, per-trial, statistics, history and inactive-effect
records left out and `result.summarized` naming what was. It returns the final result only; with `showIterations` it returns `perIteration` too
and sends one `notifications/progress` per iteration, carrying the line stderr prints — **a progress
token alone does not turn them on**, because the default is the result and nothing else. Total is left out, because an Auto run's stages and a stall make the iteration count
an upper bound rather than a denominator. Cancellation is the existing path: the token reaches
`OptimizationRun`, which abandons the run, and the verb answers 130. A long run does not hold the
writer between notifications: `JsonRpc` takes its lock per frame, so the progress path costs one frame
write per iteration. The server's `instructions` carry a five-step walk-through beside the end-to-end
example (§11.3c).

### 24.5 `check` and `explain`

`check` reports an `optimize` setup that would refuse at run time — nothing to optimize, no enabled goal,
three parts of one complex value, an algorithm this build lacks, a cost form the algorithm refuses — in
the run's own words, by asking `OptimizationRun.Create` (which evaluates nothing). It asks only when the
tuning rules found no error, since the run refuses on the first of those itself.
`explain --analysis` says, per analysis, whether an optimization runs it under `analyses=goals`, under
`analyses=all`, and which scope the optimize line chose — through `OptimizationRun.AnalysesUnder`, the
promotion an evaluation applies — and, when the line names corners, the points each candidate is evaluated at and
what one point costs (`optimizeAt`; `OptimizationRun.EvaluationPointsOf`).

### 24.6 The gate

`tests/Ui.Tests/Optimization/OptCliTests.cs`: `OptCliVerbTests` (the verb as a process — the L-section
meets its goal at the analytic L and C, the unreachable pad exits 3 naming its goal, `--save-preset` adds
one preset and nothing else byte for byte, a complex load prints its whole best value and `--vars ZL`
refuses naming the parts), `OptParityTests`, `OptMcpTests` (the protocol returns the verb's object,
progress arrives, a cancelled call answers 130 with no outputs) and `OptReferenceTests` (the goals page is
generated from the schema and the template catalog).

## 25. `yield` — Monte Carlo and yield, headless

**brief-yield-5.** `circuitrf yield mc|estimate|trial|corners <path.csch|path.cnl>` runs the tolerances on the
design's `tune` lines, its kit's distribution calls and its `statistics` line (`reference statistics`)
and reports the spread, the yield or one trial. It follows the run-verb anatomy (§3). **One verb with
nouns** — the `new`/`history` rule: `mc` (the spread alone, every enabled goal scored, no target),
`estimate` (pass/fail against the `use=yield|both` goals), `trial` (one trial re-run alone), `corners` (every
enabled corner, §25.7). YA-11 adds `center` as a noun, not a verb. It landed **before any UI** (yield overview D12), so an
agent can set up and run a yield with nothing but the MCP tools.

### 25.1 It owns no statistics

The run is `StatisticalRun` (`src/Design/Statistics`), the object the Yield panel drives, over the
`PreparedCircuit` Simulate prepares; the result file is the one that run writes, at
`StatisticalRun.ResultPathFor` — `<design>.yield.npy`, never `run.npy` — unless `-o` moves it. The setup
is handed to the run only when a flag changed it, so a plain run IS the in-process one: `YieldParityTests`
compares the verb's `.npy` with `StatisticalRun.Run`'s for the same file and seed **byte for byte**.
`src/Cli/Yield.cs` is argument parsing, the flag overrides, the two narrowing flags, reporting and the
two opt-in writes. The verb's noun and flag tables (`Yield.Nouns`, `Yield.Flags`) are what `reference
statistics` renders, so a flag added there is documented with nothing else to edit.

### 25.2 Flags override the file for this run only

`--trials`, `--seed`, `--sampling`, `--target p%`, `--confidence p%`, `--autostop`, `--nonconverged`,
`--save`, `--process 0|1`, `--mismatch 0|1`, `--sigma-scale`, `--parallel`, `--analyses goals|all`
replace the `statistics` line's keys; `--set` overrides a global as every run verb does. `--vars k,k`
draws only those statistical entries (the rest keep their distribution and stay at nominal, as `stat=0`
keeps them, and a `correlate` line naming an entry left out goes with it) and `--goals g,g` scores only those
enabled goals; a name outside the set is a refusal
listing it. **`--target` and `--autostop` on `mc` are refused**, not ignored: a Monte Carlo has no target,
and a flag that silently does nothing is a run answering a different question. Settings the run itself
refuses (`lhs` with auto-stop) are refused in its own words, because the run validates the setup.

`--trial n` re-runs ONE trial — the same draws and the same evaluation as inside a full run
(`StatisticalRun.EvaluateTrial`) — and prints what it drew (`R1.R = 979.9 Ohm`) and how it scored; `-o`
then writes that trial's analysis results. `trial` needs it; `mc` and `estimate` take it too, choosing
which goals score it — and `trial` itself scores as the design's own run would: a yield when the design has a
yield goal, a Monte Carlo otherwise, so `yield trial 5` and `yield mc --trial 5` agree on a Monte Carlo design. **Nothing is written to the design's values** (D12): `--save-preset <name>` adds the
trial's values as a preset (`TuningPresets.LockIn`), and `--save-corner <name>` adds one statistical
corner, `corner <name> trial=n seed=s sampling=m trials=N`, naming the run the trial came from — both to
a `.csch` only, both with `--trial`, both after a `BeforeBatch` checkpoint exactly as `opt --save-preset`
takes one (`Optimize.CheckpointBefore`), every other byte as the file's persistence writes it (gated). A
`.cnl` is refused: the line is the caller's to add.

### 25.3 Output and exit codes

stdout: the mode and settings line (seed, sampling, trials run of the cap, the stop reason); the yield as
a percent with one decimal, its interval and the target verdict; a per-goal table (yield, interval, worst
margin and its trial); the did-not-evaluate count with each reason and its trials; a statistics table —
mean, σ, min, max, median — per goal margin (with Cpk against the margin's limit of 0) and per real scalar
measurement (in its unit); each goal's five tightest trials with their values; and the kit statistics in
use (process / mismatch stream counts). stderr: one progress line per batch
(`trials 64/500 · yield 84.4 % [75.1 %, 91.2 %] · 2 did not evaluate`), suppressed by `-q`. `--json`
carries the same as `result.yield` — a yield is a FRACTION there — plus, with `--contributions` and never
unasked, what drives each goal's and measurement's spread (R-ya4-9). The text output prints the same ranking with
each share clamped to 0–100 %; `--json` carries β·r as it stands (owner decision D-a, `yield.md`).

Exit (D13, §7): **0** finished, the yield met `--target` or there was none · **3** finished below the
target · **1** refused · **2** no trial evaluated · **130** cancelled, writing nothing — a file the run
wrote as the cancellation landed is deleted.

### 25.4 Over the protocol

`run analysis=montecarlo` is `yield mc` and `run analysis=yield` is `yield estimate` (§11.1): every flag
is an argument (`trials`, `target`, `trial`, `savePreset`, `saveCorner` …) and the result is the verb's
`result.yield`. **A progress notification per batch** goes through the existing token — the batch is the
run's natural unit and a yield run's few dozen batches are what a client wants to see, unlike `opt`'s
hundreds of iterations — with the trial count as `progress` and the cap as `total`. Progress is delivered
on the run's own thread (a `Progress<T>` would race the result frame, `RunHost`'s reason), and
`JsonRpc` takes its lock per frame, so nothing is held between notifications. Cancellation is the
existing path. The server's `instructions` carry a seven-step yield walk-through beside the optimize one.

### 25.5 `check`, `explain`, `read` and `plot`

`check` reports a statistical setup the run would refuse — nothing varies, a yield run with no
`use=yield|both` goal — in the run's own words, asking `StatisticalRun.Create` (which evaluates nothing);
a setup with a target or a yield-only goal is asked as a yield run, one with only tolerances or a
statistics line as a Monte Carlo. `explain --analysis` adds which chains a yield run evaluates under
`analyses=goals` and `analyses=all` (`OptimizationRun.AnalysesUnder` over the yield specs) and the trial
cost — **in nominal evaluations, labelled an estimate**: `explain` runs nothing, so it cannot time one;
the cost is the nominal plus ⌈trials ÷ parallelism⌉ batches at the parallelism the run would use.
`read` of a `.yield.npy` prints the `yield` summary first and puts that group first in the document;
`--at trial=417` narrows to one trial. `plot` takes the statistics functions in a trace (`cube=histogram(
trials.goal:S21:worst, 20)`): an expression calling an axis function is evaluated ONCE over the cubes it
names (`TraceExpression`, not per sample), and its one remaining axis is the X; the drawing styles a
histogram wants arrive in YA-8, until then it is a line over its `bin` axis.

### 25.6 The gate

`tests/Ui.Tests/Statistics/YieldCliTests.cs`: `YieldCliVerbTests` (on a divider: `estimate` exits 0 at a
reachable target and 3 at an unreachable one naming the goal; `mc` with no goal exits 0; `trial --trial 7`
draws the full run's values exactly; `plot` takes a histogram; `--save-corner` adds one corner line and
nothing else byte for byte), `YieldParityTests`, `YieldMcpTests` (the protocol returns the verb's object,
progress arrives per batch, a cancelled call answers 130 and writes nothing), `YieldReferenceTests` (the
page lists every schema key, flag and noun, and every MCP field is a verb flag) and
`YieldAgentWalkthroughTests` (the walk-through's MCP calls, in order, on a fresh workspace, end with a yield
and no error).

### 25.7 `yield corners` (brief-yield-6)

`yield corners <path>` runs `CornerRun` (`docs/design/yield.md` §10): the nominal and every enabled corner, one batch,
scored against the yield specs. stdout is the **corner × goal margin table** — corner, temp, each goal's margin with
`✗` on a failing cell, and a status (`passes`, `FAILS`, `did not evaluate`) — then each goal's worst corner and every
corner that did not evaluate with its reason. The result is `<design>.corners.npy` (`-o` moves it); `--json` carries
`result.corners`. Exit (D13): **0** every goal met at every corner · **3** a goal fails at a corner (or, under
`nonconverged=fail`, a corner did not evaluate) · **1** refused · **2** nothing evaluated · **130** cancelled.

- `--corners a,b` narrows to those enabled corners; an unknown name is a refusal listing the enabled ones.
- `--mc` runs a Monte Carlo at each corner instead — a yield when the design has an enabled yield goal — with the
  kit's process draws off at a corner; the table is a yield per corner and the worst corner. `mc` and `estimate`
  do the same when `--corners` is given or the statistics line says `corners=all|<names>`. The file is then
  `<design>.yield.npy` with a `corner` axis outside `trial`.
- A statistical corner replays its trial from `<design>.yield.npy` when that file is the run it names (same seed and
  sampling), naming any stream the design no longer has; otherwise it is drawn afresh, with a note saying so.
- `--generate "axis=a,b;temp=-40,25,85;Vdd=3.0,3.6"` prints the corners the cross product makes and **writes
  nothing** — `corner` lines for a `.cnl`, the tuning block's JSON for a `.csch` (a kit axis selection has no `.cnl`
  spelling). `result.corners.generated[]` carries each corner in full for both — `name`, `temp`, `values`, a
  schematic's kit `axes`, and a netlist's `line`. `--write` appends them to a `.csch` after a history checkpoint, refusing names the design already has;
  on a `.cnl` it is refused, the lines being the caller's to add (D12). More than 256 corners is a refusal naming the
  count.
- A `.csch` in a kit workspace extracts with the workspace's corner axes bound, as Simulate extracts it, so a corner's
  kit selections reach the run headlessly.

Over MCP it is `run analysis=corners` (`corners`, `mc`, `generate`, `write`, `output`); progress is one
notification per corner. Gate: `tests/Ui.Tests/Statistics/CornerTests.cs` — `CornerRunTests`,
`CornerMonteCarloTests`, `StatisticalCornerTests`, `CornerGeneratorTests`, `CornerCliTests`.

### 25.8 `yield center` (brief-yield-11)

`yield center <path>` runs `CenteringRun` (`docs/design/yield.md` §15): the `opt=1` nominals moved to maximize yield,
every candidate scored on M common trials, then the start and the best point verified on fresh trials. Flags are the
`center` line's — `--algorithm`, `--trials` (M), `--verify`, `--max-iter`, `--max-evals`, `--time`, `--width`,
`--parallel`, `--seed` — plus the statistics line's that still apply (`--target`, `--confidence`, `--nonconverged`,
`--sampling`, `--save`, the kit switches) and `--vars`/`--goals`; `--trial`, `--save-corner`, `--autostop`,
`--corners` and `--contributions` are refused as belonging to another noun, and the `center`-only flags are refused on
the others. stderr carries the estimate, then one line per iteration; stdout the verified `start [interval] →
centred [interval]` sentence, the centred nominals beside the start with railed marks, and the yield-vs-iteration
table. The file is the best point's verification, `<design>.yield.npy` (`-o` moves it); `--json` carries
`result.center`. `--save-preset <name>` adds the centred nominals as one preset to a `.csch` after a history
checkpoint. Exit (D13): **0** · **3** the verified yield is below `--target` · **1** refused · **2** no candidate
evaluated · **130** cancelled, nothing written. Over MCP it is `run analysis=center`.

`--surrogate quadratic` (brief-yield-12, `yield.md` §16) scores each candidate on a quadratic fit of its yield-goal
margins — 2k + 1 points in z-space plus the cross terms when k ≤ 12, and k + 2 common trials — and 10,000 virtual
trials, instead of M simulations. The report then states the surrogate, labels the search's yields as not verified,
adds each iteration's poorest fit R² to the progress line and the history (`history[].rSquared`), and says when three
poor fits switched the search back to simulated trials (`switchedBackAt`). The verification, the exit code and the
result file are unchanged: they are always simulated. A design whose surrogate would cost no fewer simulations than M is
refused with the counts. MCP: `surrogate`.

### 25.9 `yield doe` (brief-yield-14)

`yield doe <path>` runs `DoeRun` (`docs/design/yield.md` §17): the factors — the `opt=1` entries over their ranges, or
`--factors stat` the `stat=1` entries at nominal ± k σ — at the points of a full factorial, fraction, Plackett–Burman or
face-centred composite design, each response's effects judged against Lenth's margin. A noun on the verb, not a verb of
its own: it shares the evaluator, `--set`, `--goals`, `--parallel`, `-o`, `-q`, `--json` and the exit codes. Its own
flags are the `doe` line's — `--design`, `--resolution`, `--factors`, `--levels`, `--centre`, `--responses` — and
`--optimum`; every Monte Carlo flag (`--trials`, `--seed`, `--sampling`, `--target`, `--trial`, `--vars`, …) is refused
as belonging to another noun, and the `doe` flags are refused on the others. stderr carries the design and its
simulation count, then a line per batch; stdout the factor table, then per response its effects largest first — active
ones starred, each with its alias set — the Lenth margin, R² and the curvature. `--optimum` adds the fitted model's
best point and its confirmation: predicted vs simulated per goal. The file is `<design>.doe.npy` (`-o` moves it);
`--json` carries `result.doe` (`responses[].effects[].aliases`, `optimum`). It writes nothing to the design. Exit: **0**
· **1** refused (or the optimum refused) · **2** no run evaluated · **130** cancelled, nothing written — there is no
target, so no 3. Over MCP it is `run analysis=doe`. `--optimum` with stat factors and `--resolution` with any design
but `frac` are refused once the file's `doe` line is under the flags, before anything runs; a cancel during the optimum
is a cancel of the run, and the file the design wrote is removed.

### 25.10 No flag is silently ignored (brief-yield-16)

**`Yield.Flags` says which run honours each flag, and every other run refuses it by name** through
`cli.yield.corner-flag` ("yield: --trials belongs to yield mc, estimate, trial, corners --mc and center."). The runs are
`mc`, `estimate`, `trial`, `corners`, `corners --mc`, `corners --generate`, `center`, `doe` and `sens`; `mc` and `estimate` with
`--trial` are `trial`. `reference statistics` prints the table with each flag's runs in brackets, so the page and the
verb cannot disagree, and the old per-noun lists (`CornerFlagProblem`, `DoeFlagProblem`, `CenterFlagProblem`) are gone.
In particular: on `doe` every statistics-line flag (`--confidence`, `--nonconverged`, `--save`, `--process`,
`--mismatch`, `--sigma-scale`, `--analyses`); on `corners` without `--mc` `--trials`, `--seed`, `--sampling`,
`--target`, `--confidence`, `--autostop`, `--save` and `--contributions`; on one trial `--corners`, `--target`,
`--parallel`, `--contributions`. A few refusals say more than the table: `--target` on `mc`, `--save-*` without
`--trial`, and `--contributions` on a run at each corner, which ranks nothing.

**`--save-corner` is refused with `--vars`, `--sigma-scale`, `--process`, `--mismatch` or `--set`**
(`cli.yield.save-corner-uncarried`). A statistical corner records the trial, seed, sampling and trial count and replays
the trial under the design's own statistics line, so a flag that changed the draws would replay different values from
the ones printed. `--save-preset` keeps the values instead.

**`plot` refuses what would draw nothing** (`plot.trace.stat-refused`, with the reason): `envelope=` on a trace that is
not a family or on a Smith or polar plot (`TrialViews.EnvelopeRefusal`); `colorby=` whose cube cannot reach the trace's
members, or on a trace with no trial axis (`TrialViews.ColourByRefusal`, the resolve's own early exits); either one with
`stat=`; and a statistics option its statistic does not read — `fit=` and `percent=` are a histogram's, `param=` a yield
sensitivity's, `over=` anything's but a yield sensitivity's. **On a run at each corner** a statistic takes
`corner=<name>`; without it, it is one trace per corner, each pinned, never the first corner alone. `--spec-lines`
reads a stacked goal line's first slice (the line is the same at every corner). The yield display, the statistics
table, contributions and a yield sensitivity refuse such a result by name.

### 25.11 `yield sens` (brief-sens-1)

`yield sens <path>` runs `SensitivityRun` (`docs/design/yield.md` §20): each factor stepped + and − on its own about
the nominal — a toleranced one by ±k σ, any other by ±step % — and per goal the contributors ranked by |Δ| of the
goal's normalized margin. A seventh noun on the verb: it shares the evaluator, `--set`, `--goals` (here: rank exactly
these, whatever their `use`), `--vars` (step only these factors), `--parallel`, `-o`, `-q`, `--json` and the exit codes.
Its own flags are the `sensitivity` line's — `--factors all|stat|opt`, `--step p%`, `--sigma k`, `--ports 0|1` (step
the ports' reference impedances too; default 0), `--responses` — and
`--top n`, the text table's length (default 10; `--json` always carries every contributor). stderr carries the plan
(`8 factor(s) (2 at ±1 %, 6 at ±σ), 17 evaluations`) and a line per batch; stdout per goal
`goal  m₀  σ  [estimated pass]`, then `rank  contributor  basis  Δ  share  status`, then each scalar measure in its own
unit. The file is `<design>.sens.npy` (`-o` moves it); `--json` carries `result.sensitivity`
(`goals[].contributors[]` with `key`, `label`, `basis`, `delta`, `share`, `status`; `measures[]`; `notes[]`;
`evaluations`). It writes nothing to the design. Exit: **0** · **1** refused (also when nothing is rankable: no goal
and only swept measures) · **2** the nominal did not evaluate ·
**130** cancelled, nothing written — there is no target, so no 3. Over MCP it is `run analysis=sensitivity`.

**SnP entries (brief-sens-2, `yield.md` §20.4).** Every S-parameter of an SnP block is a factor (`SNP3.SdB_3_1`,
`SNP3.Sdeg_3_1`, labelled `SNP3 · S31 dB`). `--snp on|off` is the master switch and `--snp-exclude a,b` replaces the
line's list for the run (an empty value clears it); the excluded blocks print as one line after the tables
(`excluded: SNP4 (20 factors)`) and ride `result.sensitivity.excluded[]`. `--by key|entry|port|instance` picks the
table (default `entry`: an SnP entry's dB and phase together; with no SnP ranked it reads as the key table); a roll-up
table is `rank  <level>  factors  Δ  share`, and the port table says its shares overlap. `--json` carries every level
whatever `--by` says: `goals[].entries[]`, `ports[]` (with `instance`, `port`, and `overlapping: true` on the goal),
`instances[]` (with `factors`).

## 26. `recognize` — a board's artwork as a circuit, headless

**brief-artsch-7.** `circuitrf recognize <path>` is Create Schematic from Artwork with no display: a board's
copper becomes a circuit of native components — ground, vias, ports, parts and lines (MLIN and its
discontinuities, CPWG, SLIN, the TLIN physical form) — with an S-parameter analysis, written as a schematic,
a `.cnl`, or both. The recognition itself is `docs/design/artwork-to-schematic.md`.

### 26.1 It owns no recognition

Every decision is `ArtworkRecognition`'s (`src/Design/Layout/Recognition`), the function the GUI command
calls: `Run` (recognise → emit → draw → write, the `--into` path) or `Circuit` (recognise → emit, no write —
the `-o` path and the read-only default). `src/Cli/Recognize.cs` is argument parsing, refusals and reporting,
on `Authoring.cs`' terms. A comment-stripped source scan holds it: `src/Cli` names no public type of that
namespace but the entry point, its options (`RecognitionInput`, `RecognitionOptions`, `RecognitionScope`,
`RecognitionTarget`, `RecognitionRunOptions`, `RecognitionEmitOptions`, `ViaPolicy`, `CoplanarReading`), its
result (`RecognitionResult`/`Run`/`Circuit`/`Report`, `PartsTable`) and `PartsTableCsv`.

### 26.2 Input

A `.clay`, a cell folder (its primary layout; several layout files with no primary is a refusal listing
them), or a workspace with `--cell <name>` — the kind inferred through `DocumentKinds.Classify` as `check`
and `render` infer it. Any other kind is a refusal **by kind**. The layout is read by
`RecognitionInput.FromFile`, the walk the trace review and railRF use, so its `.ctech` and its `.cem` (whose
ports and sweep come first) resolve exactly as they do in the editor.

### 26.3 Read-only by default; the parts round trip

With neither `-o` nor `--into` **nothing is written**: stdout carries the report (one line per class) and the
parts table as CSV. That is an agent's first call. `--parts-out p.csv` writes the same table (allowed alone);
edit its `Kind`/`Value`/`Variable`/`Model`/`ModelFile` and pass it back with `--parts p.csv` — a value given
there replaces the variable that stood for it. A `Refdes` read off the silkscreen or generated may be corrected too:
the row keeps its `X`/`Y`, which is how it finds its part (`artwork-to-schematic.md` §5.3). The CSV is the contract (`PartsTableCsv`): the dialog's grid,
`--parts-out` and `--parts` all go through it.

### 26.4 Outputs and options

`-o x.cnl` writes the circuit and nothing else (a non-`.cnl` path is refused); `--into new:<name>` writes a new
cell beside the artwork's, `--into artwork` the artwork's own cell (refused when it has a schematic view,
naming `new:`). A target holding a schematic this command wrote needs **`--replace`** (the GUI asks; a build
machine cannot be asked), and the replace takes a history checkpoint first; a hand-drawn schematic is refused
whatever the flags. `-o` and `--into` together write both from one recognition. The paths written are the
result — on stdout and in `outputs`.

Each option absent is the dialog's default: `--bom`, `--placement` (with `--placement-origin
symbol|body|pin1`, `--placement-unit mm|mil|in`; an origin neither stated nor declared is the reader's own
refusal, which names the flag), `--region x0,y0,x1,y1` (**every coordinate with a unit; a bare number is a
refusal** — `render --window`'s rule), `--ground <net>` / `--ground-at x,y` (units required), `--vias
model|ground`, `--coplanar auto|microstrip|gcpw`, `--coplanar-factor k`, `--start f --stop f --npts n`
(frequencies with their unit; a flag changes only its own field of the `.cem`'s sweep, else of 100 MHz – 6 GHz
in 201 points; `--stop` is also the top frequency a TLIN and the coupled-pair check are judged at), `--digits n`
(the significant figures every number the circuit carries is written with — line widths and lengths, via sizes,
a port's Z, part values, variables and their tuning range; 1 to 15, default 6; the dialog's digits menu),
`--free-orientation` (every shunt part drawn below its line rather than on its copper's side — the GUI's "Link symbol
and footprint orientation" setting, off), `--arrange board|tidy` (brief-dfr22-2: `board`, the default, draws each
instance where the board has it; `tidy` is the main line and its hangers. `tidy` is also a schematic picture's
spelling and `drawn` is a picture's alone, so `drawn` on a layout and `board` on a picture are refusals naming the
values that kind takes).
`--json` carries `result.recognize`: the layout, technology and scope, the instance count, each report class
with its count, sentence and anchors (DBU), the parts table row for row keyed by the CSV's columns, and the
paths written.

### 26.5 Exit codes

**0** recognised (and written, when asked) · **1** refused — the recognition's own refusal (no technology, no
copper in scope, no port, a refused companion file) arrives as `recognize.refused` with its sentence, nothing
written · **130** cancelled through `RunHost`'s `RunControl`, nothing written (the targets are written last).
Never 2: nothing here solves a circuit.

### 26.6 Over the protocol, `check` and `explain`

The MCP `recognize` tool has every flag as a field (`output`, `into`, `replace`, `partsOut`, `parts`, …), the
same read-only default and the same refusals; the server's `instructions` carry a four-step walk-through.
`check` on a recognised schematic reports nothing new — its components are ordinary. (A layer name the `.cnl`
quotes for its space is stored bare in the drawn schematic, as every schematic stores one; kept quoted, the
extraction warned and bound the default layer.) `explain` on one reports the `ArtworkSource` block as plain
walk lines — the source `.clay` resolved against the schematic, the scope, the options, the parts table's hash,
the version and time — and `explain --ref <the .clay>` resolves a reference that names a FILE to that file.

### 26.7 The gate

`tests/Ui.Tests/Recognition/RecognizeCliVerbTests.cs`: the verb as a process against `ArtworkRecognition.Run`
in process on the same synthetic board (the `.csch` byte for byte but the provenance time, the `.cnl` byte for
byte), the read-only default leaving the tree's files and timestamps unchanged, the parts round trip, the
refusals (`--region` bare numbers, `--into artwork` on a cell with a schematic, `--into new:x` twice without
and then with `--replace`), the end to end (`recognize --into` then `sparam` on the schematic, no display), and
the source scan. `ServeProtocolAdapterTests.Recognize_IsListed_AndItsReadOnlyDefaultWritesNothing` holds the
tool; `NetlistToSchematicTests.AQuotedLayerName_IsStoredBare` the layer-name fix.

### 26.8 A picture (brief-img-11)

A picture path (PNG, JPEG, BMP, GIF, WebP — `DocumentKinds.Classify`'s `picture`) is accepted where a layout is.
Its kind is IM-2's reading, or `--image-kind auto|schematic|layout`'s; a picture read as **no drawing** is refused
(`picture.kind.none`, IM-2's sentence, naming `--image-kind`). Then:

- **A layout picture** is `ImageRecognition` — traced (every §27 flag: the scale, `--tech`, `--layer-map`, `--preset`,
  `--region` in px, the trace options) and recognised with every artwork flag above. `--tech` absent: the picture's
  workspace's technology, else a new workspace's default. A `--ground-at` is in the traced layout's lengths.
- **A schematic picture** is `SchematicImageRecognition`, with `--crossings never|dot|always`, `--arrange drawn|tidy`,
  `--connect x,y` / `--disconnect x,y` (repeatable; source-picture pixels, the spelling `result.recognize.crossings`
  gives — `x,y:x2,y2` joins two ends), `--threshold k`, `--underlay on|off`, the scales `--pen`/`--text-height`/
  `--symbol-scale` (IMF-2) and `--profile auto|measured|enlarged|crossings|bold` (IMF-9): `auto`, the default, reads
  the candidate readings that can differ for the picture and keeps the most plausible — exactly as the dialog and
  Paste do — and a candidate's name reads that one alone; a stated scale or a `--connect`/`--disconnect` reads once.
  A picture of no kind is refused in one sentence (*This picture does not look like a schematic: …*) before any
  reading. Its parts CSV's rows are pixels (`X (px)`); `--parts-out`/`--parts` round-trip it exactly as a board's.

A flag of the other kind is refused (`picture.args.wrong-kind`) rather than ignored, and so is a picture flag on a
layout. The read-only default, `-o`, `--into new:<name>` (a new cell in the picture's workspace, else beside the
picture) and `--replace` are AS-7's; `--into artwork` has no meaning for a picture (`picture.target.artwork`).
`--overlay out.png` writes the annotated picture (§27.3) — **even when the reading is refused**.
`result.recognize` gains `image` (kind, confidence, evidence, pixel size, reduction), for a layout picture `scale`
(chosen, evidence, every candidate) and `layers` (the map as applied, each row's `--layer-map` spelling), and for a
schematic picture `symbols`, `words` (read and unread, with boxes), `crossings` and `reading` — the candidate kept,
its plausibility, every candidate with its five terms, and the counters the time budget is held by (readings run,
pixels read, regions matched, whether the picture counted as complex). Exit codes are unchanged; a cancelled reading
is still 130.

Over the protocol the tool takes the same parameters, and its result carries the overlay as **image content** beside
the JSON whenever the path is a picture (the adapter's `overlay` argument, default true for a picture; `overlayPath`
keeps the file too). The description says how an agent corrects a reading: edit the parts CSV and pass it back, flip
a crossing, or write the `.cnl` itself. The server's instructions carry a *Picture to circuit* walk. Gates:
`tests/Ui.Tests/Cli/ImageRecognizeCliVerbTests.cs` (the `.cnl` byte for byte against both entry points in process,
the blank refusal, the overlay on a refused read, and the R-im11-6 source scan) and `McpImageToolTests`.

### 26.9 Plot pictures (brief-img-14)

A picture IM-2 reads as a **plot** (or `--image-kind plot`) — a rectangular plot against frequency, a Smith chart or a
polar chart — is digitised, not recognised, and several pictures are **one session**: `recognize s21.png s11.png -o
part.s2p` (on the protocol, `path` plus `pictures`). The reading is `PlotReading.Read`, the file
`TouchstoneAssembly.Build` and `WriteFile`, the CSV `PlotCsv`, the overlay `ImageOverlay.BuildPlot` — what Create
Touchstone from Plot calls; `src/Cli/Recognize.Plots.cs` and `PlotFlags.cs` are flags, refusals and the projection, and
`PlotCliVerbTests` scans `src/Cli` for any other type of `CircuitRF.Design.Imaging.Plots`. Plots and traces are
numbered across the session (plot 1 is the first picture's first plot; T1, T2 …), so a flag names one the same way
whichever picture holds it. The method is `image-to-circuit.md` §15.

Flags (`@<n>` names a plot; none means plot 1):

| Flag | Takes |
|---|---|
| `--plot 1,3` | read only these plots; the rest are drawn on the overlay, not read |
| `--x-axis` / `--y-axis "<px>=<value>,<px>=<value>[@n]"` | an axis whose labels did not read: two pixel positions along it and their values, with units on frequency (`120px=1GHz,900px=5GHz`) |
| `--y2-axis "<px>=<value>,<px>=<value>[@n]"` | the same for a second y axis on the right of a plot whose first is on the left (`80px=180,560px=-180`); a plot whose only y axis is on the right takes `--y-axis` |
| `--x-log`, `--y-log`, `--y2-log` | the axis is logarithmic (otherwise the better fit is taken) |
| `--trace "<T3 / #rrggbb / solid / dashed / dotted>[@n]=S21:db[,axis=left\|right]"` | an assignment: quantities `db`, `mag`, `phase`, `rad`, `re`, `im`, `complex`, `vswr`, `rl`, `il`, or `=ignore`; a chart's trace is complex whatever is named. `,axis=right` says which y axis a trace on a plot with two is read against, and `T3=axis=right` says that alone |
| `--smith-z0 50Ohm` | a Smith chart's reference (the chart's `Z0 =` word, else 50 Ω, stated) |
| `--freq T4=1GHz..5GHz` | a chart trace's start and stop; combines with its markers |
| `--phase S21=min`, `=zero`, `=delay:250ps` | a magnitude with no phase (minimum phase, an estimate, by default) |
| `--fill S12=S21,S22=S11` (`zero`, `default`, `unassigned`) | an entry nobody plotted |
| `--prefer S11=chart` (`rect`, `T3`) | which of two traces of one entry is written |
| `--grid 1GHz..5GHz/81[log]` | the Touchstone's grid (default: the traces' common range at the densest trace's resolution, a 1-2-5 step) |
| `--format db`, `ma`, `ri` | the Touchstone's format (DB) |
| `--ports 2` | the file's ports, 1-4 (default: the highest port any trace names); a trace naming a port beyond it waits, as an unassigned one does |
| `--fit "<T3 / #rrggbb / solid / dashed / dotted / all>[@n]=<model>"` | a curve fitted to a rectangular trace (brief-pdg-2): `linear`, `exp`, `poly[:<degree 1-8>]` (3), `spline[:<RMS in the trace's units>]` (one pixel), `none`; repeatable, the last naming a trace wins. The fit is written to the Touchstone in place of the raw reading and as the CSV's `y_fit`; pieces of one entry joined into one curve share one fit |
| `--probe 2.4GHz` | every rectangular trace whose range covers this x, read there by `TraceProbe.Across` — interpolated between its samples (log x on a log axis), never extrapolated, the pieces of one curve joined first; a frequency with its unit or a plain number in the axis's own units; repeatable (brief-pdg-3) |
| `--csv out.csv` | the raw digitised traces in each plot's own units — never resampled, and **never waits** |
| `--keep-sources on`, `off` | the source pictures beside the Touchstone as `<name>.source.png`, `.source-2.png` … (on) |
| `--overlay out.png` | each picture with what was read drawn over it; picture n's beside it as `out-n.png` |
| `--all-traces` | list every trace of a reading that made no Touchstone and named no trace. **By default such a reading lists the five longest and `tracesRead`, the count** — a noisy instrument screenshot read as 206 fragments returned ~150,000 characters — and each listed trace's findings with it; `refusal` leads `plots` (EMB-5 R-emb5-9). An uncalibrated axis's refusal names both answers: `--y-axis`, or reading the plot by hand (`--manual-box` with `--x-range` and `--y-range`) |

`-o` must be a Touchstone (`recognize.output.not-touchstone`) whose extension is the port count the traces make
(`recognize.output.ports` — nothing is written). The file is refused while a trace is unassigned, a chart trace has no
frequency, an axis is uncalibrated, an entry is drawn only as a phase, or a fill copies an entry that is not plotted:
`recognize.plot.refused`, exit 1, with the sentence and **the flag that answers it** — an unassigned trace's names its
colour and plot (`--trace "T1=S21:db"`), a chart trace's `--freq T1=<start>..<stop>`. The overlay and the CSV are
written whatever the Touchstone's fate, and a call that asked only for `--csv`, or only to `--probe`, is not refused for
a Touchstone it did not ask for. Several paths that are not all pictures are `recognize.args.several-pictures`; a layout, schematic or
artwork flag on a plot is `picture.args.wrong-kind`. With no `-o` nothing is written but what was asked; stdout is the
reading (a line per plot and trace), the report and the matrix — where every entry came from. `--json` carries
`result.recognize.plots`: the pictures (name, SHA-256), the plots (type, calibrations with residuals and every tick
label — a right-hand second y axis as `y2` beside `x` and `y`, with its `y2Title`, and `ySide: "right"` on a plot whose
only y axis is on the right), the traces (assignment, evidence, points, resolution, range, frequency source and
direction, a rectangular trace's `axis`, `left` or `right`, with its `axisEvidence` on a plot with two y axes, and a
fitted trace's `fit` — `model`, `degree`, `expression` in circuitRF's expression language, its `variable` (`f`, `x`, or
`log10(f)` on a log x axis) and `xUnit`, `coefficients` lowest power first, `rms` in the trace's units and `rmsPx`, a
spline's `knots` and `smoothing`, the `pieces` fitted together, or only a `refusal`), the markers, the matrix map, the
grid, the paths written, the refusal and the health line, and with `--probe` the `probes` — each one's `at` as typed, `x`
in the axis's own units, `trace`, `plot`, `y` unrounded with its `yUnit`, `xUnit`, the trace's `fit` there when one is
set, and the `text` printed on stdout (`probe T1 · 2.40 GHz · −8.1 dB`), to the picture's resolution. The CSV ends `y_axis`, `y_fit`; `y` stays what was read.
A refused fit (an exponential that does not converge or explains too little, a degree above the distinct x values, a
chart trace) leaves its trace as read, is a line of the report and the header, and never refuses the file. With a fit
set the overlay draws it thin and dashed over its trace.

Over the protocol every flag is a field (`pictures`, `plot`, `xAxis`, `yAxis`, `y2Axis`, `xLog`, `yLog`, `y2Log`, `trace`, `fit`,
`smithZ0`, `freq`, `phase`, `fill`, `prefer`, `grid`, `format`, `csv`, `keepSources`, `probe`) and the overlay comes back as image content,
so an agent can check every reading by eye and answer an unassigned trace with `trace`. Gate:
`tests/Ui.Tests/PlotRecognition/PlotCliVerbTests.cs` — two pictures to `-o x.s2p` as a process, byte for byte the
in-process assembly's but the time line TouchstoneIO writes; a Smith trace with no frequency exits 1 naming `--freq`;
`--y2-axis` calibrates the right axis and `axis=right` moves a trace (brief-pdg-1); `--fit T1=poly:2` puts a `fit` in
the JSON and a filled `y_fit` in the CSV (brief-pdg-2); the source scan. `TraceProbeTests` runs `--probe 2.4GHz` as a
process and holds the value to the round-trip bound (brief-pdg-3).

### 26.10 Digitising by hand (brief-pdg-4)

`recognize plot.png --manual-box 120px,40px,900px,560px[@3] --x-range 100MHz..10GHz[:log] --y-range -40..0
[--y2-range -180..180] --curve "S21=130,300;210,290;…[,axis=right][,is=S21:db]" [--follow S21=400,220] [--sample 101 |
--sample-step 50MHz] [--method linear|smooth] --csv out.csv [-o out.s2p]` reads the picture as the dialog's **Manual**
steps do — **no frame is found and no word is read**. The box is the plot area: its left and right edges are the x
range's low and high, its bottom and top the y range's (and the right-hand scale's, with `--y2-range`); `@deg` turns it
counter-clockwise about its centre for a skewed scan, which is read by resampling the box onto a level one
(`ManualPlot.ToBox` / `FromBox`). The flags build the same `ManualPlot` and `ManualCurve` records the dialog builds, into
the same `PlotReading.Read` (`PlotReadingOptions.Manual`, `ManualCurves`); there is no second path.

| Flag | Takes |
|---|---|
| `--manual-box x0px,y0px,x1px,y1px[@deg]` | two opposite corners of the plot area, `px` on every number as `--region`'s; `@deg` turns it |
| `--x-range <low>..<high>[:log]` | the x values at the box's left and right edges — frequencies with units, or plain numbers for an x that is not frequency |
| `--y-range`, `--y2-range <low>..<high>[:log]` | the values at the box's bottom and top edges; the second is a right-hand scale (two y scales) |
| `--curve "<name>=<px>,<py>;…[,axis=left\|right][,is=S21:db]"` | a curve's points in picture pixels (`px` optional — nothing else could be meant). The points **are** the curve; `is=` makes it an S-parameter quantity, otherwise it is data; repeatable |
| `--follow <name>=<px>,<py>[,axis=left\|right][,is=S11:db]` | one click on a curve: `ManualCurves.Follow` — the existing tracer started from the click, inside the box, matched to the clicked ink's colour — thinned to a fixpoint every 20 px plus every turning point, ahead of any `--curve` points of the same name. **Coloured ink within 4 px of the click is preferred to grey or black ink** (a plot's grid and frame), whatever their contrast; a black curve is still followed when nothing coloured is in reach. Each follow is reported as `recognize.plot.followed` (the colour followed, and any grey or black ink passed over with its distance) or `recognize.plot.follow-failed`, which adds nothing. The suffixes are `--curve`'s: `is=` makes the followed curve a quantity a Touchstone takes (EMB-5 R-emb5-10/11); a `--curve` of the same name decides both when it gives them |
| `--sample 101`, `--sample-step 50MHz` | each curve sampled at this many x values from its first to its last point, or every step |
| `--method linear`, `smooth` | straight between points (in log coordinates on a log axis), or a monotone cubic (Fritsch–Carlson) that never overshoots between two points. Nothing is extrapolated: grid points beyond a curve's points are dropped and counted in the report |

`--manual-box` without `--x-range` and `--y-range` is `recognize.plot.manual-needs`, naming the missing flags; a box or
scale that cannot calibrate (equal values, a log scale reaching zero) is `recognize.plot.manual-refused`; a flag of the
automatic reading beside them (`--x-axis`, `--x-log`, `--trace`, `--freq`, `--smith-z0` …) is
`recognize.plot.manual-conflict`, naming the by-hand flag that replaces it; a second picture is
`recognize.args.several-pictures`. A picture IM-2 reads as some other kind is read as a plot when a by-hand flag is given.
The CSV is `PlotCsv`'s table with nothing added: one row per sampled point, the curve's name in the `trace` column, its
assignment `data` unless `is=` named one, `exact` 0. `-o` is offered only by the curves `is=` names, on a frequency x;
a data curve is never waited for, and the Touchstone's grid is the sampled grid. Over the protocol the flags are the
fields `manualBox`, `xRange`, `yRange`, `y2Range`, `curve`, `follow`, `sample`, `sampleStep` and `method`. Gate:
`tests/Ui.Tests/PlotRecognition/ManualDigitiseCliTests.cs` — a box, two ranges and one `--follow` as a process, the CSV
byte for byte the in-process reading's; the reading itself is `ManualDigitiseTests` (a painted-out picture read to a
pixel's worth, a 3° box on a turned picture, log axes, two scales, Find curve, the sampling, the CSV and the `.s2p`).

## 27. A picture as `convert`'s source — the image reader, the scale, the overlay

**brief-img-11.** `convert board.png -o <target>` (or `--from image`; a picture is also recognised by its content)
traces a picture of a layout onto technology layers and writes any target: like every reader it lands on a cell
folder plus a technology, so `--to clay` stops there and every other target exports out of the scratch directory
(`--keep-cells` keeps it). The reader is `ImageTrace.Run` — the function Create Layout from Image calls — and
`src/Cli/PictureInput.cs` owns no image processing: the flags, the refusals and the projection only. A
comment-stripped source scan holds `src/Cli` to naming nothing of `CircuitRF.Design.Imaging` or the two recognition
namespaces but the entry points, their options and results, `ImageOverlay` and `PartsTableCsv` (R-im11-6).

### 27.1 Flags

`--scale <length>/px` (`25.4um/px`), `--dpi <n>`, `--scale-points x0,y0,x1,y1=<length>` (pixels), `--scale auto`;
`--corners x,y;x,y;x,y;x,y=<w>x<h>` (IM-13: a photographed board's four corners in pixels, clockwise from its
top-left, and the rectangle's size with units — the photo is read square by `BoardPhoto` and the size IS the scale, so
it is refused beside any other scale flag and beside `--region`, whose pixels are the photo's; a picture IM-2 read as
no drawing is read as a board photo when it is given);
`--tech <id|path.ctech>` (absent: a new workspace's default technology, written into the target as a `.ctech` of its
own — `convert`'s rule for every importer; an id is installed the same way, a path is referenced); `--layer-map
"#rrggbb=<layer>[+<layer>]|drill|outline|silk|background|ignore,…"` (an edited map: each picture colour takes the
nearest row within ΔE 8, a colour no row names is ignored), `--preset <name>` (a saved image-trace preset, its map and
options; a flag beside it wins); with neither, IM-3's automatic map, **printed on stderr in `--layer-map`'s spelling**
so the caller can pin it; `--region x0,y0,x1,y1` in pixels, **`px` on every number** (`render --window`'s rule — a bare
number is `picture.args.px-required`); `--min-feature` (px²), `--simplify` (px), `--edge-stroke` (px: the width of a
line the picture draws centred on every shape's edge, taken back off each traced shape — circuitRF's own layout view
draws one 2 px wide), `--snap-deg` (0 snaps nothing), `--snap45 on|off`, `--underlay on|off`. Pixel numbers and lengths per pixel are the FILE's pixels, carried onto a
reduced reading as the file's own dpi is. `--json` carries `result.convert`: `image`, `scale` and `layers`, the
objects `recognize` reports.

**Corrections by hand** (brief-dfr29-1 R-dfr29-1-6), each the `ImageCorrection` record the dialog's hand tools build,
repeatable, `px` on every point: `--via x,y[,drill]` (the drill a LENGTH with its unit, `--via 120px,80px,0.6mm`, refused
without one — a size chosen stays that size when the scale changes, brief-dfr30-1 R-dfr30-1-2), `--hole x,y` (a
non-plated hole; a technology with none gains a
`Non-plated hole` via layer in a copy written beside the cell as `<cell>.ctech`, D2), `--not-via x,y` (the hole stays an
opening), `--copper "x,y;x,y;x,y=<conductor>"`, `--paint-fill "x,y=<conductor>"` (the dialog's Paint Fill tool: the area enclosed at
the point, its edge on the drawn line's centre, `ImageTraceFill.cs`), `--clear "x,y;…"` (every layer) or `--clear "x,y;…=<conductor>"` (that
conductor only: the dialog's Remove ▸ Copper read on, R-dfr30-1-4), `--outline "x,y;…"` or `--outline corners` (the
rectangle `--corners` names). In the FILE's pixels — the rectified picture's with `--corners`, the pixels `--overlay`
draws. They are applied after the colour trace; one that lands on nothing is reported, not dropped. `result.convert`
gains `corrections`: each one's kind, its flag spelling, and whether it was applied (else its one sentence). There is
no stackup flag: a picture is read with the chosen technology as it is (owner decision, 2026-10-27).

### 27.2 The scale is never a guess (D6)

The dialog may open on an inferred scale because the user sees it and changes it with one click; a build machine sees
nothing. So **with no scale flag a picture is refused** — the dialog's own sentence (`ImageTrace.NoScaleRefusal`, which
lists the evidence found) and the flags that state one (`picture.scale.unstated`); when the land patterns DO give a
scale, the refusal names it and says `--scale auto` takes it (`picture.scale.inferred-unaccepted`). `--scale auto`
takes the parts inference only on D6's terms — at least `ImageScale.MinPartsSupport` (3) agreeing — and below that is
refused **listing every candidate with its support** (`picture.scale.auto-refused`). A stated scale's own refusal (two
points with a unitless distance) is the trace's, as `picture.refused`.

### 27.3 The overlay

`--overlay out.png` (both verbs) writes the source picture with what was read drawn over it: IM-5's overlay classes —
copper outlined in its layer's colour, drills, parts boxed and labelled with refdes and value, lines, ports with their
number, a schematic picture's wires, junctions, crossings and words — and **whatever was not read in amber**. It is
drawn by `ImageOverlay` in `src/Design/Imaging` (`ImageOverlay.Picture.cs`) with SkiaSharp, its labels in circuitRF's
own stroke font, from the same `ImageOverlay` the dialog's canvas draws live (the canvas reads the same class colours,
`ImageOverlay.Colours`); the file is every class at once. It is written **even when the run is refused after
reading**, because that is when it is most useful, and listed in `outputs` as `overlay`. A failed overlay write is a
warning, not a refusal. Exit codes: 0, 1, 130; never 2.

### 27.4 The gate

`tests/Ui.Tests/Cli/ImageConvertCliVerbTests.cs`: a generated layout picture to `.clay` at `--scale 20um/px`, byte for
byte against `ImageTrace.Run` in process but the provenance time; to `.gds`, byte for byte against `GdsiiExport` of
the in-process cell but the GDSII timestamps; no scale refused with the D6 sentence; `--scale auto` on two land
patterns refused listing the candidates; a bare-number `--region` refused.

## 28. `fields` — an EM block's pattern, SAR and B1 from the circuit around it, with no EM run

**brief-sar-9.** `circuitrf fields <file.cnl|.csch> [-a name]... [--set var=expr]... [-o out.{mat,npy,txt}]` runs a
design's `fields` analyses: the per-port fields an EM Field Data block's result record names (kept by a 3D run with
`Sar.PerPortFields`) recombined with the incident waves the circuit delivers to the block's ports, into local and averaged SAR, B1± and their scalars at one
frequency, and a record's far field into the pattern's cubes at one frequency or `freq=all`. The method, the directive and the checks are `docs/design/sar.md` §11. Several circuit ports can drive at once
(`drive=1,2 weights=1,W2`, brief-sar-10), and the field measurements (`B1pMean(F1)`, `psSAR(F1, 10)` …) read the result in a
`measure` or `goal` line; `sar.md` §12.

### 28.1 It owns no recombination

The run is `CircuitEvaluation.Evaluate`, which dispatches `FieldCosimulation` exactly as Simulate does, so a capacitor
changed with `--set` is the run the GUI makes. `src/Cli/Fields.cs` is argument parsing, reporting and the export. It
starts no openEMS process; the recombination of a four-port coil takes about a second.

### 28.2 Which analyses, and what is written

Every **enabled** `fields` analysis, unless `-a` names some; naming a disabled one, or one of another type, is a refusal
listing the design's fields analyses. Running the bench's S-parameter or HB analyses as well is not what the verb is
for, so it never does. The volumes, the SAR record and `cosim.json` are written **beside the field set**
(`<stem>.fields/cosim/<analysis>/`) by the run itself, which is what the `.c3d`'s 3D view reads them from; the run's
notes name the folder. A far field writes nothing beside the result: its cubes, `F1.farfield.U` and the rest, are the DataSet's, on any block whose record holds one
(`sar.md` §11.10). `-o` exports the DataSet grouped by analysis, and `--json` carries the same DataSet but for a cube of over 10,000 values, which is a
pattern, and stays in that file. Over the protocol it is `run analysis=fields`.
A parametric sweep around a far field runs when its analysis is named or by default, and naming the sweep runs the same chain (`sar.md` §11.12). The run's line goes to stderr before it starts, with
the size of its pattern cubes, and `explain --analysis` reports the same size, or the refusal, as `fieldsSweep`. In `plot --trace`, `cut=` over such a cube is one curve per value with a legend, and a key naming an axis pins it: `cube=F1.farfield.U,cut=0,L1=5n`.

A setup with `IncludeSchematicComponents` as well makes `<setup>_sch` from the Primary schematic of the EM document's cell in place
of either cell (brief-isc-1), and `em` prints each warning that making it found; `explain` on the `.cem` or `.c3d` names that
schematic in its walk. A run with component ports writes `<setup>_cosim.cnl`, and with `CreateSnpSchematic` draws it as a `<setup>_cosim` cell, so `em` then `fields` on that cell needs nothing authored in between (`sar.md` §11.13). `check` warns on
a part between two gap ports' nodes, by the record's port kinds.

### 28.3 Exit codes

0 every named analysis ran; 1 refused or failed (a plain SnP where an EM Field Data block belongs, a record with no field set, a result whose
files are missing, truncated or from different runs, a frequency the run kept no fields at, no fields analysis), with the analysis's own sentence; 130 cancelled, with nothing written. A
failed power check is a **warning** on stderr and still exits 0: the result is written, and the warning says which input
disagrees.

### 28.4 The gate

`tests/Ui.Tests/Sar/CosimLoopCoilTests.cs` (`CosimLoopCoilRerunTests`, `Benchmark`): `circuitrf em` on the four-port
loop coil and `circuitrf fields` on its schematic, both as processes, held to SAR-8's lumped run.
`ServeProtocolAdapterTests` holds the protocol's `run/fields` mode to the flags the verb reads.

## 29. `em --bands` — a phone SAR band sweep, headless

`circuitrf em x.c3d --bands <sweep>` runs a `.c3d`'s band sweep (`BandSweeps`, brief-sar-12): one setup per band, made
from the sweep's template by `C3dBandSweeps.Make` — the function the GUI's Band Sweep… calls before it writes the
setups — each run in turn exactly as `--setup` runs one, then the band table on stdout: per band and driven port,
psSAR1g and psSAR10g at the rated power and duty cycle, per watt, where, and each published reference value a number is
above, by name. Nothing in it says pass or fail (sar.md §14).

- **Nothing is written to the `.c3d`.** The setups are made in memory; the runs land where the same setups would land
  if Band Sweep… had written them (`<stem> <sweep> <f> GHz.openems`), so the table the GUI reads afterwards is the same.
- `--bands` takes neither `--setup` nor `-o`: every band writes its own result, where its Simulate writes it. A `.cem`
  is one setup and is refused. An unknown sweep is a refusal listing the document's sweeps.
- Exit 0 when every band ran; the first band that does not exits with its own code (1 refused or failed, 130
  cancelled), and the bands before it keep what they wrote.
- Over the protocol it is `run analysis=em bands=<sweep>`.

## 30. `import schematic` — a schematic design as a new cell (brief-schimp-5)

```
circuitrf import schematic <file> --into <workspace-or-dir> [--cell <name>] [--port <ref-or-net>]...
                                  [--symbol-cell <ref>]... [--codepage <n>] [--list] [--json]
```

File ▸ Import ▸ Schematic…, headless — a **noun on `import`**, not a verb of its own (the `new`/`import` rule). It
**owns no import logic**: `SchematicImport.Read` classifies the file by its CONTENT and reads it with its format's
reader, and `SchematicImport.Import` builds and writes the cell — the two calls the GUI dialog makes, and the ones the
drop onto an open schematic and the MCP `import what=schematic` tool reach too. `src/Cli/Authoring.cs` is argument
parsing, refusals and reporting; a comment-stripped source scan (`SchematicImportEntryPointTests`) holds that.

- **Every default is the dialog's.** The cell is named after the file's stem, every part goes where the map
  (`SchematicImportMap`) sends it, and **no port is made** — what is an RF port is the user's decision, so `--port`
  names each one (a connector's reference or a net's name, in port order). With any port, the default S-parameter
  analysis is added. `--symbol-cell <ref>` pushes a part the map would make a native R, L or C back to the source's
  own symbol. `--codepage` is the ANSI code page an EDIF file's non-UTF-8 text is read in (default 1252).
- **`--list` writes nothing.** It prints the pages, one `part` line per part (reference, symbol, value, what it
  becomes) and one `port` line per candidate the dialog's ports list would show.
- **The paths created are the result**: the cell, its `.csch` and every symbol or sheet cell written, on stdout and
  as `outputs` in `--json`. The import's report — parts mapped, cells written or reused, the connectivity verdict and
  each difference — goes to stderr and into `diagnostics`.
- **Exit 1 when the connectivity check is not `Matched`, with the cell written.** The import completes so the
  differences can be looked at (overview D8), and `import.schematic.not-matched` says so; a build machine must not
  read a mismatch as success. Any refusal (unreadable file, a name already taken, a symbol cell that exists and
  differs) writes nothing and exits 1.
- **A binary `.DSN` design** (a compound file) is read in versions 2.0 and 3.2 (SI-4, `src/Design/RESOLVED.md`),
  hierarchical designs in 3.2 — one cell per schematic, as for any hierarchical source; any other version is a refusal
  naming it, with the EDIF export as the way in. `--codepage` decodes its text too.

Gate: `tests/Ui.Tests/SchematicImport/SchematicImportEntryPointTests.cs` — the CLI as a process against the in-process
`SchematicImport.Import` on one committed fixture, byte for byte except the provenance timestamp.

## 31. `model` — the Model Composer, headless (brief-modelcomposer-13)

```
circuitrf model new|import|deembed|fit|check-charge|explain|export|validate|report|sweep|scale <doc.cmc> [flags]
```

The Model Composer with no display — **one verb with nouns** (the `new`/`history` rule: `new` is a noun of `model`,
never a verb). `src/Cli/Model.cs` owns argument parsing, refusals and reporting only.

### 31.1 It owns no modelling

Every noun calls the `src/Design/Modeling` function the window's command calls: `ModelCommands.New`, `.Import`,
`.Deembed`, `.Fit`, `.Explain` and `.ExportCell` (written for this phase, because no single step function was the
whole operation), and the steps' own `CmodelExport.Export`, `ModelValidation.RunFile`, `ModelValidationReport.Generate`/
`.Write`, `ConservationCheck.RunFile`/`.RunDevice`. Each reads the `.cmc` from disk and writes it back, so the verb and
the window produce the same bytes from the same file. Flag values the documents spell (a data set's conditions, a
validation tolerance, a report option) are turned into the document's own JSON and parsed by the document's own reader
(`CmcFile.ParseDataSet`, `ValidationSettings.Parse`, `ReportOptions.Parse`), so a refusal names the field as a
`check` of the file would. `ModelCliNoLogicTests` scans `Model.cs` and the window's folders, comments stripped, for the
calls a flow is made of.

### 31.2 Every default is the window's

A choice the window would ask for is a refusal naming the flag that answers it (`cli.model.missing`): `--kind` for
`new`; `--as` for `import`, and `--pattern` for a Touchstone set or `--map` for a CSV or array set; `--step` for `fit`,
and `--fingers` for an Active document with no N0; `-o` for an Active export and `--cell` for a passive one; `--cmc` to
validate a bare `.cmodel`; `--device` and `--bias` to check a device in a `.cnl`. A folder source is every importable
file directly in it, in ordinal order; a data set is named after its first source unless `--name` says. `--method`,
`--seed`, `--topology` and `--fingers`/`--unit-width` on `fit` are written into the document's settings first, as the
window's step panel writes them, and put back if the fit is refused or cancelled before a step finishes.

### 31.3 Output and exit codes

One line per item on stdout; `--json` gives the same lines as `result.model.items` (`kind`, `name`, `line`, and for a
check or a validation item `passed` and its numbers). Progress goes to stderr through a `RunControl` — a changed line
only, `-q` silences it — and to a `serve` client through `RunHost`. D16: **0** done · **1** refused · **3** finished,
but a check failed — `check-charge`'s spurious gate DC above `--threshold` (`ConservationCheck.DefaultThreshold`,
0.1 % of the fundamental gate current), or a `validate` tolerance missed · **130** cancelled, nothing written.
`fit --step all` commits each step as it finishes, as the window's step rail does: a cancellation keeps the steps
before it.

`export --created` sets the provenance timestamp, so a build can reproduce a `.cmodel` byte for byte. `report` also
writes the report's Data Display document, `<folder>.cdd` beside the folder (one tab per section that holds data), and
`report --pdf out.pdf` draws every tab of it as one page each — `ModelReportDisplayPreset.WriteDocument` and `.WritePdf`,
the functions the window's Model Validation Report dialog calls, so the two PDFs are the same bytes.

### 31.4 `check`, `explain` and the protocol

`check` already reads a `.cmc` and a `.cmodel` through their validators (MC-1, MC-3). `explain --ref x.cmodel` resolves
the file by `Elaborator.ResolveFileReference`, the rule a `ComposedFET`'s `File` is resolved by at elaboration.
Over MCP the verb is the `model` tool, one mode per noun; `reference cmc` and `reference cmodel` serve the file-formats
page's own sections (the `.cmc` adds the walk of its step settings), and the server's instructions carry the
new → import → deembed → fit → check-charge → export → validate recipe.

### 31.5 `export`: `-o`'s extension picks the format (brief-modelcomposer-28)

`render`'s rule: `-o x.cmodel` writes a `.cmodel` through `CmodelExport.Export`; `-o x.va` or `x.vams` writes Verilog-A
source through `CmodelVerilogA.Export`, the function the window's **Export Verilog-A…** calls; any other extension is
refused, listing the three. The input may be a `.cmc` (assembled as the `.cmodel` export assembles it) or a `.cmodel`,
which needs no document; a `.cmodel` to `.cmodel` is refused, there being nothing to do. `--module <name>` names the
Verilog-A module (default: the input's file name made an identifier) and is refused for a `.cmodel`; `--created` and
`--symbol` are a `.cmodel`'s and are refused for a `.va`, which records the model's own `Created`. The writer's refusals —
every table constituent, an illegal module name, a network or equation it cannot translate — arrive as one
`cli.model.refused` diagnostic, one line each, exit 1. `--json` adds `result.model.verilogA` (`path`, `module`,
`parameters`, `inertSwitches`), and the written file's output kind is `veriloga`. The MCP `model` tool's `export` takes
the same `output`, `module` and a `.cmodel` `path`. Gates: `ModelExportVerilogACliTests`, `ModelMcpToolTests`.

### 31.5a `scale`: the periphery rules from several sizes (brief-pk-6 R-pk6-1)

`model scale <base.cmc> --sizes a.cmc,b.cmc [--dry-run]` calls `PeripheryScalingFit.Scale` (`src/Design/Modeling`) and
reports one line per network variable: the rule chosen, its RMS error across the sizes in log space, the next best,
and the rules the sizes cannot tell apart. Without `--dry-run` it writes the changed rules into the base document and
nothing else; the model is exported again by `export`. Every document must be Active, with its base periphery and a
network; two documents of one size are a refusal naming both. Over MCP it is the `model` tool's `scale` mode. Gate:
`Pk6TransistorFamiliesTests`.

### 31.5b `laws`: the rules written as laws (MC-SIZE R-mcsize-6)

`model laws <doc.cmc> [--make-cell]` calls `NetworkLawRewrite.RunFile` (`src/Design/Modeling`), the function the Network panel's
*fx* button calls. One line per law, one per rule that stays a rule, and one per other document on the same network cell; the
files written follow. A loose `.csch` is a refusal naming the choice the window asks for, which `--make-cell` answers. Any refusal leaves
every file as it was. Over MCP it is the `model` tool's `laws` mode. Gate: `NetworkLawTests`.

### 31.6 The gate

`tests/Ui.Tests/ModelComposer/`: `ModelCliVerbTests` (the verb as a process against the in-process functions, byte for
byte, for `new`, `import`, `fit --step all --seed 1`, `export` and `check-charge` on `SyntheticFetData`'s raw files; exit
3 on a planted non-conservative device; 130 on a cancel, nothing written), `ModelCliNoLogicTests`,
`ModelAgentEndToEndTests` (raw files to a `circuitrf hb` run of the exported model, held within 1 dB of the truth's
output) and `ModelMcpToolTests` (the tool's export is the CLI's bytes; `reference cmodel` serves the field table).

## 32. `review` — the Layout Review, headless (brief-review-2)

`circuitrf review <layout> [--cell <name>] [--checks id,id] [--skip id,id] [--set <check>.<threshold>=<value>]… [--defaults] [--ignore-accepted] [--as pcb|mmic] [--all] [--severity warning|none]`
· `circuitrf review [<layout>] [--as pcb|mmic] --list-checks`

### 32.1 It owns no check

Every finding is `LayoutReview.Run` (`src/Design/Layout/Review`), the function the Review panel calls, over the
`TraceImpedanceAnalysis.LayoutSource` that `LoadLayout` reads once. `src/Cli/Review.cs` is argument parsing,
refusals and reporting; acceptances are applied by `ReviewAcceptance.Apply`, the panel's own call. A review is
**not DRC** and is not a mode of `check`: DRC is pass/fail against the technology's rules, a review is a
person's aid whose findings are advice, and the two stay two runs.

### 32.2 Input, settings, units

- **Input** by kind through `DocumentKinds.Classify`: a `.clay`, a cell folder's primary layout, or a workspace
  with `--cell` (resolved by `CellLookup`, `render`'s rule). Anything else is refused by kind.
- **The saved review applies** (`LayoutView.Review`): checks off and thresholds changed. `--checks`/`--skip`
  then `--set` override it for this run; `--defaults` starts from the defaults instead. Every check id is
  validated before the layout is read, so a typo does not cost a large board's read.
- **A length `--set` carries its unit**; a bare number is `review.args.set-needs-unit`, `render --window`'s rule.
  It is parsed against the layout's own `DbuPerMicron`, which is why `--set` is applied after the read.
- **Units.** Sentences and stdout speak the layout's `DisplayUnit`; `--json` markers are µm.
- **A board or a die** (brief-review-6). `ReviewSettings.Target` (saved; null is PCB) picks the checks: each
  `ReviewCheckDef.Targets` says which it belongs to, and `LayoutReview.Run` runs only those. `--as pcb|mmic`
  overrides the saved target for this run. A check of the other target named in `--checks`, `--skip` or `--set`
  is `review.args.check-not-for-target` — it would otherwise silently not run. `--list-checks` lists the
  target's checks; `--json` carries `target`.

### 32.3 Output and exit codes

stdout: per check its count (accepted separately) and its findings grouped by layer, at most
`Review.ListedPerLayer` (20) per check per layer without `--all`; a check not run prints its reason. `--json`
carries every finding (`result.review`), and `--list-checks` answers `result.reviewChecks` without running.
The findings are the report, not diagnostics: every `review.` id is a refusal of the verb's own. Exit **0** when
it ran, **1** on a refusal or with `--severity warning` while an unaccepted warning remains, **130** cancelled
(the checks that finished are reported). Never 2. It writes nothing but `-o`'s PDF (§32.9).

### 32.4 The protocol and the gate

The MCP `review` tool is the verb with its arguments (`ToolCatalog`). Gates:
`tests/Ui.Tests/Review/ReviewCliVerbTests.cs` (the verb as a process against `LayoutReview.Run` in process, the
findings identical in order; a bare-number `--set` refused; exit 0 / 1) and `ReviewRunTests.cs` (roles by role,
not run with its sentence, the edge-copper check firing and silent, acceptance by key and stale, settings
round-trip).

### 32.5 The pad checks (brief-review-3)

`via-in-pad`, `ground-via-distance`, `shared-ground-via` and `thermal-vias` share one `ReviewPads`, built once per
run on the run's regions, partition and evaluator: pads are `and(outer copper, soldermask)` per side, vias the
plated drill layers' polygons (one via per polygon however many stackup entries claim its layer, spanning their
union), ground is `on_ground`'s. On a DRAWN ground reference `on_ground` reads the net of the largest piece on the
reference conductor (`DrcRegionEval.GroundNets`) — the artwork reader's `ReferenceConductor` rule — and states it;
an undrawn one keeps the partition's via walk. The per-pad via lists are `near`'s own routine with identities kept
(`DrcRegionEval.WithinEach`), asked once per distance and shared by the two ground-via checks. `thermal-pad-area` is a
new threshold kind, `ReviewThresholdKind.Area`: stored in mm², shown, edited and said in the layout's unit squared
(`ReviewText.Area`/`TryParseArea`), and on `--set` with its unit squared, a bare number refused as for a length. How
dense a via farm is, is a PITCH (`max-via-pitch`, a length): a density has no readable spelling in µm or mil. Gate:
`tests/Ui.Tests/Review/PadViaChecksTests.cs`.

### 32.6 Copper and the board edge (brief-review-4)

`stacked-traces` and `edge-trace` read their traces from ONE internal entry point,
`TraceImpedanceAnalysis.FindTraces`: the analysis's own `Prepare` and `FindLayer`, pours, short chains and
declared pads excluded as a run with no scope excludes them, nothing cut or solved. A trace's region is its
pieces' strips, each lengthened by half its width at a joint so a bend is covered and never at the trace's two
ends. It is found once per run (`ReviewContext.Traces`) and shared. `stacked-traces` compares consecutive
conductors only, reads nets through the partition (`DrcRegionEval.NetsOf`, the routine `same_net` asks), counts
only the overlap of pieces running the same way (a wide trace's crossing is otherwise a millimetre "run"), and
measures it as its area over the narrower width plus twice the lateral margin. `edge-stitching` measures
along the band's MIDDLE LINE (`ReviewBoard.MidLine`), not by area over width — a pour pulled back by the pullback
would otherwise leave a strip of "no ground" round the whole board — and sizes each via's disc so it covers
max-gap / 2 of that line either side of the via at any depth; a gap between two vias is then the uncovered stretch
plus max-gap. Its stitching gaps carry no layer. The vias are the pad checks' (`ReviewContext.Vias`, factored out
of `ReviewPads`), so a through-hole pin's hole stitches nothing. Its ground copper is the partition's ground pieces on the layer, not `on_ground(layer)`, which touch-tests a pour
against every piece on its layer. An outline whose strokes do not close is refused
with the largest gap's location: `BoardRegions` keeps a hole-less strip as a region, and the review drops one as
thin as a line. Gate: `tests/Ui.Tests/Review/CopperEdgeChecksTests.cs`.

### 32.7 Impedance in the review (brief-review-5)

`impedance` is a reading, not a rule: it builds its options with `TraceImpedanceReview.OptionsFor` — the
function `circuitrf impedance` now starts from before its flags override it, factored out of `src/Cli/Impedance.cs`
so the two cannot build different options from one saved review — and calls `TraceImpedanceAnalysis.Analyze` on
the run's `LayoutSource`. **No saved scope (or an empty one) is not run**, and nothing is solved: a whole-board
impedance run is minutes on a large board. One finding per trace that is not PASS; its sentence uses the report's
own helpers (`VerdictText`, `OhmsText`, `TypeSummary`/`ShortType`, and `IssueKindText`, which moved from the PDF
writer into `TraceImpedanceReport` so the review could use it), its key is `TraceImpedanceAcceptance.TraceKeyOf`.
`TraceImpedanceAcceptance.Apply` runs first; a trace whose every finding is accepted is reported accepted with
the reasons, carried on `ReviewFinding.RunAccepted`. `ReviewCheckDef.SettingsOwner` marks a check whose settings
and acceptances live elsewhere: `ReviewAcceptance.Apply` keeps its run's acceptance and matches no review
acceptance against it, and `--set impedance.*` is `review.args.settings-elsewhere`. The row's `Summary` says the
scope (`ScopeText`) and how many traces passed. The analysis gets its own `RunControl` on the review's token whose
stages are forwarded, prefixed, as the review's progress; a cancelled analysis keeps its finished layers, so the
row is `cancelled` WITH those findings. `LayoutReviewResult.Impedance` keeps the report for the Review panel's
Accept, which writes a `TraceImpedanceAcceptance`. Gate: `tests/Ui.Tests/Review/ImpedanceCheckTests.cs`.

### 32.8 A die: the MMIC review, and the RF checks (brief-review-6)

A PCB check asked of a die says nothing useful, and its not-run sentence (add a soldermask, a board outline) is
wrong advice there, so a review has a target and runs only its checks. A review check is one a person checks by
eye and DRC does not: a die-edge metal check was built and removed because the foundry's DRC already has it.

- `ground-pin-via` (MMIC): ground-via-distance's question on a die, whose terminals are placed parts' PINS
  (`PlacedPins.Of`) since a die has no soldermask. A pin is judged when its copper is ground (on_ground); distance
  pin to via edge, the vias `ReviewContext.Vias` (a backside via is a plated drill reaching the flagged reference).
- `coupled-lines` (PCB and MMIC): same-layer, different nets, parallel pieces measured exactly in the first
  piece's frame (overlap along, edge gap across), summed per trace pair. Thresholds are `ReviewThresholdKind.Heights`,
  h being the dielectric to the nearest flagged ground reference (`CoupledLinesCheck.HeightOf`), so one default
  suits a die and a board.
- `probe-pads` (MMIC): placed GSGPADs found by `LayoutView.PCellSnapshots` (generator `GSGPAD`) and read through
  `GsgPadPCell.Resolve`, the geometry the cell draws: the probe's pitch (`probe-pitch`, the lab's on-wafer probe,
  within 0.5 µm), ground pads on ground, and a clear approach on the pads' metal and above.

Gates: `tests/Ui.Tests/Review/MmicReviewTests.cs`, `RfReviewChecksTests.cs`.

### 32.9 The report (brief-review-7)

`-o report.pdf` writes `LayoutReviewReportDocument.Pdf` (`src/Render/Renderers`) of the result the run printed —
the call the Review panel's Export PDF makes on the result it holds, so the two cannot compose different documents.
A path not ending in `.pdf` is refused before anything is read (`review.args.output-not-pdf`); a write failure is
`review.output.write-failed`. A cancelled run still writes, its first page saying so, and exits 130.

The PDF has one style and it is the summary: page 1, then per check with findings one map page — a panel per layer
it found something on, up to `PanelsPerPage` (12) — and one findings page listing at most 20
(`LayoutReviewReportDocument.Listed`), so its length is `1 + Σ (⌈layers / 12⌉ + 1)` whatever the finding counts, and
`PageCount` lays it out without drawing a map. A page per layer was built first and made a 10-layer board's
edge-copper (two findings on each layer) eleven pages and the whole review 39; panels make it 19. Copper is drawn at
the page's resolution (a vertex within 0.2 pt of the last, or a ring under a third of a point, is skipped), which took
that board's PDF from 198 MB to 26 MB. What the maps
draw comes from the result too: `LayoutReviewResult.Artwork` (`ReviewArtwork`, `src/Design/Layout/Review`), built
on request from the run's own unions where the run made them. The page furniture — header, footer, tables,
markers, badges, scale bar — is `ReportFurniture`, shared with the Impedance report; the clustering is
`MarkerSeats`, shared with the Impedance report's maps and the canvas.

Gate: `tests/Ui.Tests/Review/ReviewReportTests.cs` — page counts on seeded results (two checks with findings, a
clean one and a not-run one is 1 + 2 + 2; 500 findings in one check is still two pages, "… and 480 more"), page 1's
TEXT read back from the PDF, and the verb as a process writing the in-process call's bytes but the PDF's dates.

## 33. `snp` — the S-Parameter Viewer, with no display

`docs/design/sparameter-viewer.md`.

```
circuitrf snp amp.s2p                                          # the file pane
circuitrf snp coupler.s4p --params reflections,S21             # chosen terms
circuitrf snp amp.s2p -o amp.svg                               # the four plots
circuitrf snp amp.s2p -o amp.cdd                               # the Data Display the window saves
circuitrf snp filter.s2p --fit                                 # the rational fit's lines
circuitrf snp filter.s2p -o filter.cir                         # the passive fit as a SPICE subcircuit
```

### 33.1 It owns no reading, and no rendering either

`src/Cli/Snp.cs` is argument parsing, refusals and reporting. The file is read through
`TouchstoneSource`, which the window reads it through; what the file states, and the wording of every
line, is `SParameterViewerPreset.FileFacts`; the plots are `SParameterViewerPreset.Compose`, loaded by
`PlotConfigLoader` against that same source and drawn by `RenderDataDisplay.Emit`. A Y- or Z-parameter
file is converted to S inside the source, so the verb and the window cannot draw one differently.

The report's lines and the window's file pane are one list for the same reason `smith`'s reading and
its status strip are: a terminal and a window spelling one file differently is two answers.

### 33.2 What it takes

The kind is inferred through `DocumentKinds.Classify`, and any other kind is a refusal BY KIND.

| Option | Meaning |
|---|---|
| `--params <list>` | The terms drawn: `S21`, `S(2,1)` from ten ports up, comma-separated, plus the words `all`, `reflections` and `default`. The default is the window's own opening selection — every term up to four ports, else the reflections and each forward neighbour of the first eight ports. A term the file does not have is `touchstone.no-such-parameter`, naming the port count. |
| `-o out.{svg,pdf,png}` | The four plots. |
| `-o out.cdd` | The plots as a Data Display — `SParameterViewerPreset.Build`, which is what the window's Save as Data Display writes, so the two are the same bytes. |
| `--fit` | The rational fit's lines (§33.5). |
| `-o out.{cir,sp,sub,…}` | The passive fit as a SPICE subcircuit; implies `--fit`. Any extension `ModelCardCellBuilder.IsSpiceCellFile` takes that is not a model card's. |
| `--size`, `--scale`/`--dpi`, `--background`, `--dark` | `plot`'s picture options, spelling for spelling and refusal for refusal. |

### 33.3 Exit codes

0 when the file was read and it has no structural defect. **1** when it has one — a name that
contradicts the data, frequencies that are not strictly increasing, a reference no renormalisation can
use — reported as `TouchstoneFacts.Findings`' diagnostics, which are the sentences the window's
Findings card shows. The picture or the `.cdd` is written FIRST: a picture of a broken file is the
picture the window shows of it, and refusing to write it would hide the defect. **130** on a
cancellation, which writes nothing.

A fit that is refused (§33.5) exits **1** and writes no subcircuit. Its info and warning exit 0.

The data's passivity, reciprocity and causality are not here. `check` measures them, and a viewer
that also did would be a second judgement of the same numbers. The fit's passivity is a different
quantity — the model's, between the points and above the band — and §33.5 keeps the two apart.

### 33.4 The gate

`tests/Ui.Tests/SParameters/SnpCliVerbTests.cs`. The report, as a process, prints
`SParameterViewerPreset.FileFacts`' lines; `--json` carries `result.snp`; `-o x.cdd` run in process is
byte for byte what `SParameterViewerPreset.Build` writes for the same file, which is what the window
saves. Beside them: a term the file lacks, an extension the verb does not write, and a refusal by kind.
The fit has its own gate, `tests/Ui.Tests/SParameters/RationalFitExportTests.cs` (§33.5).

### 33.5 `--fit` and the subcircuit

`RationalFileFit.Of` is the fit; the verb prints `SParameterViewerPreset.FitFacts`' lines under
"Rational fit", which are the lines the window's Fit lists, reports the fit's diagnostics
(`snp.fit.*`, `sparameter-viewer.md` "The rational fit"), and carries the numbers in `--json` as
`result.snp.fit`: `order`, `points`, `topHz`, `relativeError`, `tolerance`, `maxError`, `maxErrorHz`,
`sigmaFitted`, `sigmaFittedHz`, `sigmaPassive`, `sigmaPassiveHz`, `change` and `exportable`. A peak at
infinite frequency is a null Hz, since JSON has no infinity.

The fit is `TransientRealization`'s own, through `TransientRealization.FitFile` and its cache, so a
file fitted here and the same file stepped by a transient run over DC to its top are one fit. The
verb adds no knob to it.

`-o x.cir` writes `RationalFileFit.ToSubcircuit`, which is `SpiceDeckWriter.WriteSubcircuit` under a
five-line header: the file's name and the version, the pins and Z0, the order and the band, the error,
and the passivity before and after. No path is written. The subcircuit is written only when the fit is
`Exportable` — within its tolerance and passive after enforcement. Otherwise the refusal is the
diagnostic, nothing is written, and the exit is 1: a model is written exactly or refused.

The gate, `RationalFitExportTests`: every reported number recomputed from the file and the model,
and equal to a transient run's report of the same file; a file with S21 and S12 2 % too large reported
as not passive and made passive on the check grid and on a denser grid of the test's own; the
subcircuit read back through `SpiceNetlistReader.ReadDeck` and `SpiceModelNetlist.DeckBench` and run as
an S-parameter analysis against the fit; each refusal by code; and the verb as a process.

## 34. `import pdk` — File ▸ Import PDK, headless (brief-gdf-1)

```
circuitrf import pdk <kit-folder | kit.zip> --into <workspace> [--name <n>] [--allow-code] [--json]
```

A **noun on `import`**, and it **owns no import logic**. `PdkWorkspaceImport.Import` in `src/Design` is
File ▸ Import PDK after its picker closes — `Read` (the importer), `Install` (the parts, translated in
memory, against the model libraries the workspace references) and `Commit` (the `.cws` kit reference, and
the kit's parametric-cell declaration) — and since brief-gdf-6 **both callers make that one call**: the
GUI on a worker thread with its stages on a live row (the `progress` callback), the verb with none.
`WorkspaceViewModel` no longer calls the three steps itself; what it does after an import (the palette,
the registry, the report dialog, the technology offer) consumes the result. A referenced kit read on a
workspace OPEN goes through the same class (`ReadReferenced`).

- **A folder is routed once, inside `Import`** (brief-gdf-6 D2). A folder holding a gdsfactory kit's
  source tree anywhere inside it is TWO kits when the reader also finds anything of an ordinary kit in it
  (a part, a symbol, a model, a netlist): the ordinary import runs, its report says that a second kit
  follows and from where, and the gdsfactory import of the package runs after it (§34.1). A folder holding
  only the package is the gdsfactory kit alone. Until brief-gdf-6 each caller decided this for itself, and
  the ordinary half of a folder holding both was skipped with nothing said. The exit code is the worse of
  the two halves.
- **An archive** (`.zip`) is unpacked into `<workspace>/kits/<archive name>/` by `KitArchive` — the code
  the GUI unpacks with, in `src/Design` since brief-gdf-6 — and imported as the folder it became. The
  folder is the first stdout line (`unpacked<TAB><dir>`) and a `kit` output in `--json`. **Never over an
  existing folder**: nothing headless can ask, and someone may have edited it, so that is a refusal naming
  the folder to import instead. An archive holding a circuitRF process kit is found by `ProcessKitArchive.Find`
  and unpacks into the same `kits/`, under the kit's own folder name; then it is added as a process kit folder is.
- **A name taken from the folder is checked like `--name`** (brief-gdf-6 R-gdf6-5): a folder can be called
  anything, and a character that splits a part reference splits it however the name arrived. The refusal
  names `--name`; in the GUI the report says so (rename the folder) and nothing is recorded.

- **A circuitRF process kit folder** (`ProcessKits.IsKit`) is not read by the importer at all: it goes to
  `ProcessKits.AddTo`, the call Manage Libraries ▸ Add, File ▸ Import ▸ PDK and Add Vendor Library make, which
  adds the kit's published devices as a part library under the kit's name and, when asked, points the
  workspace's default technology at the kit's `.ctech`. The one question the GUI asks — whether the kit's
  technology replaces a DIFFERENT one the workspace already has — is a refusal naming `--technology` (take it)
  and `--keep-technology` (devices only). A workspace with no technology, or already on the kit's, has nothing
  to ask. `--name` cannot rename a process kit: its devices are placed under the kit's own name. Stdout is the
  kit's name and folder, the device count, and `technology: <ref>` when it changed.
- **Stdout** is the kit's name and folder, the import's tally, the "can anything be placed" sentence, the
  corner axes it declares and the layer technology it found. **Stderr** carries every finding of the
  import report and every note and diagnostic of the install, each at its own level
  (`import.pdk.note` / `.warning` / `.blocker`).
- **`--name`** is the name the kit's parts are referenced by; a workspace open reads the kit back under
  the recorded name, so a renamed kit resolves the same as one imported under its own.
- **Kit code runs only with consent.** The kit's generators are DECLARED (the declaration is a file and
  runs nothing) and started only with a decision recorded at the keyboard, `--trust-kit`, or
  `--allow-code`, which grants it for this one process and is never recorded. Without any of them the
  import exits 0 and says the generators were not started and why (`import.pdk.generators-not-started`).
  **The MCP `import what=pdk` mode offers no `allowCode`**: a client granting itself consent to run a kit's
  code is what consent exists to stop — the same rule as `--trust-kit`, which only the operator passes to
  `serve`.
- **Exit 1** when the kit could not be read at all, its parts could not be installed, or the `.cws` could
  not be written — nothing usable was recorded. A kit with no placeable parts is recorded, as the GUI
  records it, with the warning that says why.

**A schematic or netlist inside a workspace runs against that workspace's kits, each loaded the first
time the run needs it** (brief-gdf-6 R-gdf6-1). `WorkspaceKits` installs a per-workspace LOADER on
`PdkKitRegistry` — asked on a lookup that misses, for a kit not yet asked about — and a provider resolver
on `ExternalDeviceRegistry`, which a netlist's `Provider=` asks. Each loads one referenced kit
(`PdkWorkspaceImport.LoadReferencedKit`), at most once per process, and registers that kit's
device-worker resolver with it. It used to load EVERY referenced kit before every run, seconds on a large
kit added to a run that used none of its parts; it cannot be skipped by looking at the top schematic,
because a child cell can reach a kit part and only the extraction finds out — so the decision lives at
the registry every reader already asks. `check` and `explain` follow from the same seam. It writes
nothing. A kit that cannot be loaded is `run.kit.not-loaded`, raised when a run needed it — a run that
uses no kit says nothing about kits. **The application still loads every kit at workspace open**: its
palette needs every kit's parts whether a design uses them or not.

**An extraction's conflicts are said** (`run.extraction.conflict`) by `netlist` and the run verbs — the
sentences the GUI posts after Simulate, an instance the extraction SKIPPED above all, which was otherwise
simply absent from the netlist.

### 34.1 A gdsfactory kit (brief-gdf-2)

```
circuitrf import pdk --module <m> --python <interp> --into <workspace> [--allow-code] [--technology]
circuitrf import pdk <folder holding a gdsfactory source tree> --python <interp> --into <workspace> [--allow-code] [--technology]
circuitrf explain --pdk <kit> [<workspace>] [--python <interp>]
```

A gdsfactory kit is an installed Python package, so it is named by **module**. Every step is
`GdsfactoryKitImport`'s in `src/Design`, which File ▸ Import PDK's "A Python package (gdsfactory)…" source
calls too: the kit is found by reading `*.dist-info/METADATA` files in the interpreter's site-packages
(the one process started is the interpreter answering its version — no kit code), the declaration is
written (`<module>-pcells/`, `Module` + `ModuleVersion`, `Interpreter` null), and — only with consent —
the kit is described once so the tally can say what it offers. A folder that holds a gdsfactory
**source tree** (a package whose `__init__.py` imports gdsfactory and constructs `Pdk(`) takes the same
road. `docs/design/pcell-gdsfactory-bridge.md` is the full account.

- **The interpreter is per user.** `--python` names it for this run; otherwise the one recorded in the
  application for that module. Neither is a refusal naming `--python`. `--python` is taken before
  dispatch (like `--trust-kit`), so every geometry verb that rebuilds a gdsfactory kit's cells honours it.
  **Two forms, and the flag repeats** (brief-gdf-6 R-gdf6-4): `--python <interp>` for every module,
  `--python <module>=<interp>` for one; a module's own entry beats the bare one. `=` cannot occur in a
  module name, so the forms cannot be confused (a value whose text before `=` is not a dotted identifier is
  an interpreter path). A per-module entry no kit in the run asked about is a warning,
  `cli.python.module-unused`, never a refusal: a script that passes it for a kit it only sometimes uses
  must not fail.
- **Consent** keys on the kit's installed directory with links resolved; `--allow-code` grants it for this
  one import and is never recorded. Without it the kit is declared, not run, and the import exits 0
  saying so.
- **Refusals** are discovery's sentences: not a Python, older than 3.12 or the kit's own
  `Requires-Python`, gdsfactory missing (a `--no-deps` install), no such module.
- **`--technology`** (brief-gdf-3 R-gdf3-3b) also builds the kit's technology from its layer stack and
  material cards — `GdsfactoryKitImport.ReadTechnology`, `GdsfactoryStackConverter` through the one
  `ProcessTechnologyBuilder`, `KitTechnologyInstall`, every step the application's own "Also build the
  kit's technology" takes — and writes `tech/<module>.ctech`. The first stdout line after the tally is the
  report's counted line (`Technology built: N conductors, M vias, K filled values (see notes)`); every
  note follows on stderr at its own level, a WARNING for each value circuitRF had to choose with nothing
  to go on. **It is never written over an existing file** (nothing headless can ask; the refusal names the
  file and exits 1), it becomes the workspace's default only when the workspace has none, and it needs
  consent like everything else that runs the kit — asked for without consent it exits 1 having written
  nothing. Without the flag nothing is written. On a kit folder that holds no gdsfactory source tree it
  is a refusal: that folder's process files are File ▸ Import ▸ Technology's.
- **The kit's own drawings** (brief-gdf-4) become `<module>-pcells/symbols/<cell>.csym` once the kit has
  been described — `KitGlyphSymbol.Install`, the step Import PDK runs — a kit `.csym` copied, an SVG glyph
  built with its pins placed from the cell's ports. stdout gets the tally line; each written file is a
  `symbol` output; what a glyph could not carry (a dropped construct, a pin not on a lead) follows on
  stderr, and so does the note that a symbol gives the cell no circuit model. An existing `.csym` is kept.
- **`explain --pdk`** reads the declaration and the installed version from files and reports which
  interpreter resolves and whether it came from `--python` or the user's preference
  (`explain.pdk.interpreter` / `explain.pdk.no-interpreter` / `explain.pdk.note`).

Gate: `tests/Ui.Tests/Cli/ImportPdkCliVerbTests.cs` — the verb as a process against the in-process
`PdkWorkspaceImport.Import` AND against the GUI's own command path driven with no window
(`WorkspaceViewModel.ImportPdkPathAsync`; the `.cws` reference and both declaration files, byte for byte),
the comment-stripped source scan proving the view model calls `Import` and none of its steps, the
two-kit folder (routine: the ordinary half recorded and the gdsfactory half reached; tier B: both
imported), an archive against its unpacked folder, a folder name that would split a reference, the
consent seam (`ImportPdk.InterpreterFinder` is never asked for an interpreter without consent), and a
placed kit part netlisted with no window. On-demand loading: `tests/Ui.Tests/Cli/KitsLoadedOnDemandTests.cs`
(counts, never timings).

## 35. `export part` — Export to Library, headless (brief vendorlib-10)

`circuitrf export part <cell folder> --library <dir> [...]` is **File ▸ Export to Library…** with no display. It
is a verb with a noun, as `new` and `import` are, so a later export is a noun rather than another verb. It owns
no export: `ModelLibraryExport.Plan` and `.Export` in `src/Design/VendorLibraries/ModelLibrary` are the functions
the dialog calls, and `src/Cli/ExportPart.cs` is argument parsing, refusals and reporting. A comment-stripped
source scan holds both shells to that.

- **Every default is the dialog's**; what the dialog ASKS is a refusal naming its flag: `--replace` (a part number
  already exported; the replacement's `Revision` is the old one plus one) and `--include-vendor-parts` (the
  dialog lists each vendor part with its library, which is its way of asking).
- **Nothing is written on a refusal or a cancel** (exit 1 / 130): the model is built in
  `<category>/.<part>.tmp-<id>/<part>` and renamed into place only after `check` and the self-check pass.
- **The created paths are the result**, on stdout and in `--json` (`model`, `library`, `file`).
- Over MCP it is a mode of `create` (`what=libraryPart`), not an eighteenth tool.
- **`--sweep start=… stop=… npts=…|step=… [unit=GHz] [log]`** (brief vendorlib-11) is one segment of the plan the
  technology-bound parts are sampled over, repeatable. It is read by the `sparam` directive's OWN parser, so its
  keys and its `unit=` (Hz when absent, as there) cannot drift from the directive's; start, stop and npts-or-step
  are required, because the directive's fallbacks are not a plan anyone wrote. The default is the dialog's
  (0-20 GHz, 1001 points). With no part to convert it is refused rather than ignored. Over MCP it is `sweep`, a
  list, one segment per item.

Gate: `tests/Ui.Tests/VendorLibraries/ModelLibraryExportTests.cs` — the CLI as a process against the in-process
call, byte for byte over the whole library folder, `part.cpart` included.

**`--refresh` and `import model` (brief vendorlib-12).** `export part <model folder> --refresh` is Edit Vendor
Model's save with no display: `ModelLibraryExport.Refresh`, the function the GUI's save hook calls, run on a model
folder whose `.csch` was edited by writing it. It takes no other option, prints every file written, and exits 1
with "`<part>` still runs its previous netlist: …" on a refusal, which writes nothing. `import model <model folder>
--into <dir>` is Copy to Workspace…: `VendorModelAuthoring.CopyToWorkspace`, built on `CrossWorkspaceCellCopy` (Add
Cell to Workspace's copy step, moved to `src/Design/Workspace` for it). **A noun of its own, not `import part`**:
`import part` is `ComponentImport`'s contract — a symbol or footprint file read into a new cell, its layers
reconciled against a technology — and its `--cell`, `--variant`, `--tech`, `--add-layers` and `--list-parts`
mean nothing for a folder that is already a cell. `import part` handed a model folder refuses and names `import
model`. The GUI's re-point question has no headless spelling; a caller rewrites the `CellRef`. Over MCP: `import
what=model`, and `create what=libraryPart refresh=true`. Gate: `tests/Ui.Tests/VendorLibraries/VendorModelEditTests.cs`,
including a source scan of both shells.

**Compiled models and `sign` (brief vendorlib-15).** `export part --compile-models` is the dialog's **Compile
Verilog-A models** checkbox, off unless given; `--build <rid>=<path>` (repeatable) is one row of **Builds for other
platforms…**. Both are `ExportOptions` fields read by `ModelLibraryExport.Plan`, which refuses an unknown runtime
identifier, this platform's own, a missing file, and a file whose header names another platform. `circuitrf sign
<library> --key <pem>` and `sign --new-key <pem>` are a verb of their own, not a noun of `export`: they change a
library rather than make a part. `src/Cli/Sign.cs` is argument parsing and reporting; `LibrarySignature` in
`src/Design/VendorLibraries/ModelLibrary` is the signing, and `check` and the GUI's library rows verify with the
same class. No GUI command signs. `check` on a library adds the signature's findings, judged against the per-user
trust store read-only (`PublisherTrust`, the `trusted_publishers` preference); a headless run never prompts. Over MCP
the two export options are `create what=libraryPart`'s `compileModels` (a flag) and `builds`, an object of runtime
identifier to file emitted as one `--build` per entry; it is the `PathMap` option kind, a `StrMap` whose values are
confined to the server root like any other path. Gate:
`tests/Ui.Tests/VendorLibraries/ProtectedModelTests.cs`.

**Compile netlist (brief vendorlib-16).** `export part --compile-netlist` is the dialog's **Compile netlist (protected
model)** checkbox, off unless given; `--source-out <file.va>` moves the generated source (never into the library) and
each `--check-bias "pin=V …"` is one row of **Proof bias**. All three are `ExportOptions` fields; the partition, the
module, every compile and the proof are `ModelLibraryExport` and `src/Design/VendorLibraries/ModelLibrary/Protect/`.
`--build` is refused with it, because the export builds every platform the compiler can reach itself. The Builds
table goes to stderr one row per platform, after the "unavailable on" warning, and to `--json` as `exportPart`
(`source`, `compiledFrom`, `proof`, `builds[]` of `rid`/`state`/`reason`/`fix`); a missing platform leaves the exit
code 0, so a CI job that requires every platform tests the JSON. Over MCP the three are `create what=libraryPart`'s
`compileNetlist`, `sourceOut` and `checkBias`. Gate: `tests/Ui.Tests/VendorLibraries/CompileNetlistTests.cs`.

**Encapsulated netlist (brief vendorlib-19).** `export part --protect encapsulate|compile` is the dialog's **Protect the
model** checkbox with its two choices; `compile` is the old `--compile-netlist`, which stays, and the two are refused
together. Encapsulate is `ExportOptions.Encapsulate`: the partition (`ProtectPartition` under `ProtectRule.Encapsulate`,
sorted by `ProtectClassify` from the elaborated cell's own `ModelKind`s), the block's sampling, the wrapper and the
proof are all `ModelLibraryExport.Encapsulate.cs`; `src/Cli` only parses. `--sweep` is the block's plan and
`--check-bias` the proof's points. `--json`'s `exportPart` is written for an encapsulated export too (its `builds[]`
empty, `proof` set). Over MCP it is `create what=libraryPart`'s `protect`. Gate:
`tests/Ui.Tests/VendorLibraries/EncapsulatedNetlistTests.cs`.

## 36. Simulating by EM of a schematic's own layout: `model=`, `--em`, `--em-max-solves` (brief-sdl-6)

Every `analysis` directive takes `model=circuit|em` (default `circuit`) and, when the layout has several setups,
`emSetup=` (a `.cem` path or a setup name). The writer emits them only when not the default, so every netlist
written before them is unchanged. A `.csch` names its own cell; a `.cnl` names one only through `emSetup=`.

The run verbs `sparam`, `dc`, `hb`, `lp` and `lpp` take `--em on` (every chain and every EM-capable instance by EM),
`--em off` (everything by circuit models) and `--em-max-solves N` (default 20) — all through `EmModelRun`, which owns no
decision: the bench is `EmModelSwitch.Apply`'s and the count is `EmSolveCount`'s. **Solves are counted before any
starts**, every point of a sweep included, and printed (`em.solve-count`); a run needing more uncached solves than the
limit stops there with `cli.em.too-many-solves`, solving nothing. A chain that cannot run by EM is
`cli.em.model-refused`; a variable that does not reach the copper is `em.variable-unreached` (a warning). The CLI asks
nobody; the GUI asks once when more than one solve is needed. MCP `run` passes `em` and `emMaxSolves`.

`check` reports every chain run by EM through the same two functions: `check.em.model-refused` (error),
`check.em.unreached` (warning), `check.em.count` (info). `explain --analysis` adds an `em` object per root chain —
the model, cell and setup, the counts, every evaluation in run order with its cache key and whether the cache holds it,
and the unreached variables. Neither solves. Counting a geometry not yet generated may write its PCell into the
workspace's generated-cell store, as Update Layout would; nothing a user authored is written.

Gates: `tests/Ui.Tests/SchematicSync/ParametricEmStubTests.cs` (no solver) and `ParametricEmCellTests.cs` (one coarse
real solve, Benchmark tier), `tests/Core.Tests/Elaboration/ParametricModelSeamTests.cs`.

## 37. Optimising geometry by EM: `--em`, `--em-budget`, `--apply` on `opt` (brief-sdl-7)

The `optimize` line takes `em=off|correct|direct` and `emBudget=N`; `opt` overrides them for one run with `--em` and
`--em-budget` (MCP `run analysis=optimize`: `emMode`, `emBudget`). With neither, a run whose goals read an analysis
run by EM (or that places a part set to EM) uses `correct`, and any other uses `off`. Everything is
`OptimizationRun`'s; the verb only reads flags and reports. `correct` searches the circuit model (every evaluation
`CircuitEvaluationRequest.Em = false`), solves EM at the proposed point, and adds each goal's offset EM − circuit to the
next search, in goal space, inside `GoalResiduals`' scoring, never in the goal text. `direct` makes every evaluation an
EM solve and accepts pattern, simplex, trust_region and bayes (`tuning.optimize.em-direct-algorithm`; auto runs
pattern). The budget counts uncached solves; a run at it stops and keeps its best **EM-verified** point
(`result.optimize.em.stoppedByBudget`).

Before the first solve the run checks its start (`opt.em.start`, `opt.em.start-connectivity`), refuses a value that
cannot reach the copper (`opt.em.unreached`, `opt.em.not-variable`, `opt.em.no-effect`) and scans each variable's
range for connectivity (`opt.em.connected-range`, `result.optimize.em.connectedRanges`). Every candidate is planned and
its `ConnectivitySignature` compared with the start's; a different one is an infeasible point with no solve, its
reason in `EvaluationRecord.Why`. `result.optimize.em.solves` is one row per EM evaluation: its values, geometry
key, whether the cache held it, cost and per-goal margins. The `.npy` history adds them over axis `em_solve`, labelled
by key.

`--apply` (MCP `apply`) on a `.csch` writes the best values into the VAR block as Push spells them, runs Update Layout
from Schematic headlessly (`EmApply`, the planner, hand edits kept), and compares the saved layout's EM cache key with
the best point's (`result.optimize.em.applied`). A mismatch, or a refusal, exits 1. A history checkpoint is taken
first. A run by circuit models applies nothing and says so (`cli.opt.apply-not-em`).

`yield` (mc, estimate, trial) and `yield sens` refuse a run whose analyses go through EM, giving the trial count
(`yield.run.em`). `--em off` (MCP `em=off`) runs them by circuit models.

Gate: `tests/Ui.Tests/SchematicSync/EmOptimizationTests.cs`, every solve a stub (the circuit model with a known
error) written where a real solve writes.

## 38. A 3D view's setup as the EM view (brief-sdl-8)

`emSetup=` (and an instance's `EmSetup`) names a `.cem` or a driven setup embedded in the cell's 3D view, spelled
`<view stem>#<setup>` — `EmCapability.SetupLabel`, the spelling the Analysis dialog's picker writes — or by the `.c3d`'s
path when the netlist is not the cell's own. With no name, one EM view in all is used and several are a refusal listing
them. Nothing else in the run verbs changes: the 3D evaluation is `EmEvaluation`'s, the solve `EmRunService.RunThreeDView`
on the point's document with the regenerated layout in memory (`C3dElaborator.LayoutsInMemory`).

What a 3D view says of its evaluations — each group flattened from the layout, what the held mesh holds — is
`em.3d-note` on a run's stderr and in `--json`, `check.em.note` from `check`, and `analysis[].em.notes` in
`explain --analysis`. `explain --tunables` adds `threeDOnly`: the 3D view's VARs the schematic does not define. An
optimisation's default budgets for a 3D view are 6 (`correct`) and 15 (`direct`), said in `opt.em.budget-3d`; its
length step floor is raised to the held mesh's smallest element (`opt.em.mesh-step`). MCP `run` with a 3D EM view takes
`async=true`; nothing makes it a job on its own.

Gate: `tests/Ui.Tests/SchematicSync/EmThreeDCellTests.cs`, no solve: geometry, keys, signatures and solver input.

## 39. `trl` — fixture files from TRL standards (brief-de-4)

`circuitrf trl <bench.cnl|.csch>` runs a bench's `type=trl` analyses. It follows §9's steps 1, 2, 4, 5, 6, 7 and 8, and
**owns no calibration**: the run is `CircuitEvaluation.Execute`, which dispatches `TrlRun.Run` (`src/Design/Circuit`) exactly
as Simulate does, so a `--set` reaches the SnP blocks' files as it would reach any run. `--fixture-a`/`--fixture-b` REPLACE the
directive (§5) and name one analysis's files, so they are refused when more than one runs. There is no `-o` for the fixtures:
they are the directive's two files, listed in `--json`'s `outputs` as `touchstone`; `-o` exports the DataSet. Exit 0 when it
ran (the usable-band warning is a warning), 1 on a refusal, 130 on a cancellation. No new diagnostic ids. Gate:
`tests/Ui.Tests/TrlAnalysisTests.cs`, which compares the verb run as a process with the in-process run byte for byte.

## 41. `osc` — a free-running oscillator (brief NZ-9)

`circuitrf osc <design.cnl|.csch>` runs a design's `type=osc` analysis. It follows §9's steps and **owns no solve**: the run
is `CircuitEvaluation.Execute`, which dispatches `OscEngine.Run` (`src/Engine/HarmonicBalance`) exactly as Simulate does.
The chain is chosen as `hb` chooses one (`ChainSelector`), so a `parametric_sweep` wrapping the oscillator is dispatched at
the sweep and a named inner analysis is promoted to it. `--fguess`, `--maxharm`, `--tol`, `--aguess` and `--probe` REPLACE
the directive (§5); `--set` overrides a global. It prints the run's grouped DataSet, measurements included, and `-o`
exports it. Exit 0 found, 1 refused or failed (`osc.no-startup`, `osc.no-probe`, `osc.several-probes`,
`osc.unknown-probe`, `osc.bad-span`, `osc.no-limit`, `osc.solve-failed`, `osc.not-converged`), 130 cancelled. `explain
--analysis` runs the start-up search alone (`OscEngine.Startup`), and `check` reports a missing or ambiguous OscProbe
(`check.osc.probe`). Gate: `tests/Ui.Tests/OscillatorSurfaceTests.cs`.

**Phase noise (brief NZ-10).** `--phase-noise` turns the directive's `PhaseNoise` on (an override like the others: the
rest of its `Pn*` keys are kept). `explain --analysis` adds the offsets and the instance the noise is read at, and `check`
reports keys that do not resolve or name nowhere to read (`check.osc.phase-noise`, the run's own `osc.pn.*` sentence). The
engine's half is `docs/design/hb-noise.md` §10.

**A transient start (brief TRN-8).** `InitialGuess=transient` on an `osc` makes `Fguess` optional (blank, it is not written,
and a missing one without the seed is `osc.no-fguess`); a seed that settles into no oscillation is `osc.seed-no-oscillation`,
quoting the start-up search. On an `hb` or `osc` whose `InitialGuess` is not `dc`, `explain --analysis` prints `Seed:` lines
(`seed` in `--json`): the settings, the step T/(8(K+1)) and the longest the seed can run, an oscillator's kick and the
frequency its step follows, and the chokes and blocks fast bias would scale (`HbTransientSeed.FastBiasPlan`, which the run
calls) — or the run's refusal of a malformed key. Nothing is solved. `docs/design/transient.md` §10.

## 40. The shipped examples: `reference examples` and `new example`

`circuitrf reference examples [name]` is a generated reference topic, so it is also the MCP resource
`circuitrf://reference/examples` and a `reference` tool call, and the surface gains no tool (R-aut5-4). The list is the
index File ▸ New ▸ Examples reads (`ExampleWorkspaces.All`, from `examples/examples.json`), read at every call; nothing
lists the examples a second time, and `ExampleWorkspacesTests` already refuses a workspace folder nobody indexed, so an
example added to the menu reaches an agent with no other edit. Each row is the folder name, the menu title, the summary
and the shipped directory. A name (the folder or the title, ignoring case, exact) adds the example's `README.md`
verbatim, every file a copy carries, and the cells with their analyses as `find` describes a workspace (`Find.Describe`).
An unknown name is `reference.example.unknown`, listing the real ones.

The shipped directory is reported but is outside a serve root and may be inside an application bundle, so it is for
reading. `circuitrf new example <dir> <name>` (MCP `create what=example path=<dir> name=<name>`) copies it to
`<dir>/<name>`: positional like `new cell`, a missing parent made as `new workspace` makes one, an existing folder refused
with the GUI's sentence (`ExampleWorkspaces.InstallRefusal`, which `ExampleWorkspaceInstall.Refusal` now forwards to).
Outputs are `workspace`, `cws` and `readme`. A file that did not arrive is `new.example.not-copied`, exit 1, never rolled
back.

**The copy owns no rules.** The skip list and the walk Save Workspace As copies by moved from
`WorkspaceArchiveScanner`/`WorkspaceCopy` (src/Ui) to `WorkspaceTree` (src/Design), and both GUI classes forward to it.
What could not move is `WorkspaceCopy`'s reference repair, which needs the GUI's reference registry. For a shipped example
that repair must write nothing, and `ExamplesCliTests` installs every example both ways and compares the trees byte for
byte; an example that fails it stores a reference in a spelling the repair rewrites. Gate: `ExamplesCliTests`.


## 42. `plugin` — a plugin with no display (brief-plg-5)

`circuitrf plugin list | describe <id> | run <id> | deny <id> | install | uninstall | update | rollback` is `plugins.md` §11 and P-7: anything a panel
plugin does in its window, a script, a build machine or an agent can do here. ONE verb with nouns, on `Authoring.cs`' terms,
and it **owns no plugin logic**: the catalogue is `PluginCatalog.Discover`, the settings `PluginPreferences` (the keys the
window's Settings write), and a run is `PluginHeadless.RunAsync` in `src/Design/Plugins` — the process host, the
parameters resolved as the panel resolves them (`PluginParams`, the panel's starting values for anything not `--set`), and
with `--place`, `commit` and then `PluginPlacement.Place` with the layout view read through `PluginPlacement.LayoutViewFor`,
which the panel's Place in workspace calls too. A comment-stripped source scan of `src/Cli/Plugin.cs` holds that.

- **`list`** reads manifests only (series gate 2): id, version, kind, `installed` or `linked`, `allowed` / `denied` /
  `not asked`, and why a dimmed one cannot run. A policy that turns plugins off is reported beside the list.
- **`describe`** is the manifest normalised (`--json` `result.plugin.manifest`): every parameter with kind, unit, default,
  range and options; the panel's views by name and kind; `run` per platform; and how it runs on this machine.
- **`run`** sends `hello` (`mode: "headless"`) and one `update`. `-o <dir>` writes each view as the document the panel
  draws it from (`PluginViewFiles`): a plot or Smith chart as its data — the staged `.sNp`, or inline data as
  `<view>.npy` — and the `.cdd` Open in Data Display writes, which `render --data` draws; a layout as the `.clay`
  placement writes, its technology always named (there is no workspace default beside it); a schematic as its staged
  `.cnl`; a table as CSV in base SI with each unit in its heading; an image as itself; and the readouts as the plugin sent
  them in `readouts.json`. The plugin's messages go to stderr at their own severity. `--place <workspace>` places what
  `commit` stages; an existing cell is `cli.plugin.cell-exists`, naming `--replace` and `--new-name <name>` (the question
  the window's dialog asks). `--workspace` is the workspace parameters resolve against (it defaults to `--place`'s), and
  `--context <path>` is `hello`'s `context` — a folder is a cell, a `.clay` a layout, a `.ctech` a technology, a Touchstone
  file or `.npy` a result. `--instance <schematic>#<instance>` opens the plugin on a schematic instance instead (S2L-1): `context` carries the
  instance exactly as the schematic's right-click gives it (`plugins.md` §6.2), after circuitRF's own refusals of the instance (a de-embedding
  block, S-parameter entry offsets, an unreadable file, an active file with its σ_max) and a refusal when the plugin does not claim the type.
  It excludes `--context`. `--replace-instance <schematic>#<instance>` (with `--place`) makes the placed cell take that instance's place (S2L-2, `plugins.md`
  §6.3): one restore point, a symbol derived from the instance's, every net kept, a port count that is not the instance's pin count refused with nothing
  written. `circuitrf history` restores it like any placement. It implies `--instance` for the same instance unless one is given.
- **`--set name=value`** is the panel's text: a quantity with an SI prefix or an expression, a `choice` option, and a
  substrate, technology, cell or result by its picker text or its short name (a conductor, a folder) when that names one
  choice. An unknown name lists the parameters; a value out of range states the range; a picker value that names nothing
  lists what the workspace offers.
- **`--force`** and **`--memory-limit <GB>`** are for the 3D EM runs a plugin asks for (`simulate` on a `.cem` or `.c3d`). Past the computer's memory, or past the limit, the run is refused before it is solved, and the
  refusal names both `--force` and the plugin's own way out when it gave one (`otherwise`). `--force` is the window's *Run Anyway*.
- **A plugin document** (DOH-3). `run <file>` — a positional that is an existing file, or `--document <file>` — opens a
  plugin document: `PluginDocument.Read` and `.Against`, the plugin the file names (a stated id that differs is a
  refusal), its texts the starting values and its `state` sent with the update. After a successful run the document is
  written back by `PluginDocument.Write` — the panel's Save — with the values sent and the state the plugin returned,
  or to `--save-as <file>` (which with no document makes a new one; on a plugin with no document type it is a refusal).
  The path is printed and is an output of kind `document`. `--set name[row].column=value` sets one table cell (rows
  1-based; one past the last appends a row with the columns' defaults; any other row is a refusal naming the count),
  and `--set name=[[…],…]` a whole table. A reference loop is the parameter's refusal, naming every document in it.
- **There is no `allow`, on purpose** (owner decision, 2026-11-10). Permission to run someone else's program with the
  user's own permissions is granted only by the person, in the window — the prompt when they open the plugin from
  Tools ▸ Plugins, or Settings ▸ Plugins. Anything that can type a command line can be an agent, so the command line can
  only take permission away: `plugin allow` is `plugin.permission.window-only`, and writes nothing. Below the window the
  trust store is read-only (`PluginPreferences.Trust`), and `PluginPreferences.RecordDenial` is the one write.
- **`deny`** records a refusal in `preferences.json`'s `plugin_trust` — the store the window's prompt writes — merged so
  every other setting is kept, and read back so a denial that could not be written is a refusal, not a success. A plugin
  is named by its id only: a path is not an id, so nothing reaches a plugin that is not installed or linked.
  `CRF_NO_PLUGINS=1`, a `no-plugins` file beside the install (`CliEntry.InstallRoot`, set by the installed executable from
  its own install-site detection) and the Settings switch turn every plugin off.
- **Refusals before anything starts**, in the process host's order: policy, permission, the contract version and a build
  for this machine; then a `window` plugin with no headless form; then the parameters. The permission refusal is
  `plugin.permission.needs-user` (arguments `id`, `name`, `decision` = `not-asked` or `denied`, `directory`), a sentence
  written for an agent to relay: only the person can grant it, and where. **Exit codes:** 0; 1 for a refusal, a plugin `error` message or a failure (with its
  sentence and the last five stderr lines); 130 cancelled.
- **`install <folder | link | id> [--tag t] [--link]`** (brief-plg-6 §5) calls `PluginInstaller` and nothing else — the
  functions Settings ▸ Plugins calls. The source is inferred: an existing folder is copied in (`--link` runs it in place
  instead, recorded in `plugin_links`); a GitHub or GitLab link — the repository's page, an `https://…git` or `git@host:`
  clone address, or a link to one release, tag or tree, which names the tag — installs that tag's release asset whose
  name holds this platform's RID or `any`, else its source archive (`--tag`, else the tag the link names, else the latest
  release, else the newest tag; when the versions cannot be read, a refusal naming `--tag`, never a guess); anything else
  is an id on the vetted list, downloaded and checked against its SHA-256 before anything is unpacked. Every install
  unpacks into `<id>/<version>.partial/` and renames only when the manifest says what was asked for, so a failure or a
  cancel leaves nothing and the previous version active. **An install never allows, and outside the window it runs
  nothing**: no Python environment is made — `pip` can run a package's build scripts — and `active.json` records the
  origin (`cli`, or `mcp` under `serve`) and time. Output: the folder, then id and version; `--json` as `list`'s row;
  and the warning `plugin.permission.needs-user`, saying only the person can allow it. Exit 0, 1 refused, 130 cancelled.
- **`uninstall <id> [--version v]`** removes the folder (or one version), its `plugin_trust` rows and what was remembered
  for it — dialog width, window, last parameters. A linked plugin is unlinked and its folder kept.
- **`update <id>`** installs the newer version from where the active one came from (the list, or the same repository's
  latest release); the replaced version stays on disk until the new one answers `hello` once. **`rollback <id>`** makes
  it active again and deletes the newer one.

**MCP.** The `plugin` tool has `action: list | describe | run | install | uninstall` with the same arguments, through the
same verb. `install`'s `source` is a folder under the root (confined as any path is), a GitHub or GitLab link, or a list
id; `--link`, `update` and `rollback` are not offered — an update runs new code, and a link runs a folder that keeps
changing. The tool carries the annotations `destructiveHint` and `openWorldHint`, so a client that confirms calls asks the
person. No tool grants permission; `deny` stays off the tool. Gate: `tests/Ui.Tests/Plugins/PluginInstallCliTests.cs`.

**`check` and `reference`.** A plugin folder or its `plugin.json` classifies as `plugin` (`DocumentKinds`); `check` reports
every diagnostic `PluginManifestReader` returns — which reads the panel's layout tree against the parameters that did
read, so a duplicate parameter and a layout naming an undeclared one come back together — then a summary, and an info line
when the plugin cannot run on this machine. `reference plugins` is `docs/design/plugins.md` §3–§8, embedded from the note
itself (`PluginReference`). Gate: `tests/Ui.Tests/Plugins/PluginCliVerbTests.cs`, which drives the built CLI with a state
directory and plugin path of its own.

## 43. `em <file.hzn> --solver hertzon` — a project solved by Hertzon itself (HZN-8)

`em` on a Hertzon project runs `hertzon-cli solve` and reads its Touchstone back; `HznRunVerb` is argument parsing, refusals and reporting, and the call is
`HertzonRun.Solve` (`src/Design/Interchange/Hzn`), the one the window's Run in Hertzon makes. `--solver hertzon` is what claims the arguments (any other `em` of a
`.hzn` is brief 7's); `--design` is required when the project holds several 3D designs (the refusal lists them), `--setup`/`--sweep` pass through (a sweep
may be `LastAdaptive`), `--set var=value` is repeatable and a project variable keeps its `$`, `-o` names the Touchstone. Hertzon solves the FILE: nothing is run
from a window's memory. The solve is started with `--validate` and `--require-convergence`, which is what give exit codes 4 and 5 their meaning.

- **Finding it** is `HertzonDiscovery`: Settings > Solvers, then `CIRCUITRF_HERTZON` (the program), `CIRCUITRF_HERTZON_HOME` (the install folder), `PATH`,
  the installer's own folders. A named program that does not work is reported, never replaced. `version --json` is asked once per program per process; a
  `cli_schema` other than 1 is a refusal naming both versions. `solver list` (and the MCP `solver` tool) lists Hertzon last, with `cliSchema`.
- **Results.** The Touchstone defaults to `<results>/<design>_hertzon.s<rows>p` (the nearest workspace's `results/`, else beside the project), with the grouped
  `.npy` beside it (`<design>_hertzon_em.npy`; `-o` moves the Touchstone only). The `.npy` holds S, Z0 and a `hertzon` group (Passes, Tetrahedra, Seconds, Converged,
  Cached). Hertzon's own summary fields are the result document's `hertzon` object (version, cliSchema, setup, solution, variables, converged, passes, tetrahedra,
  seconds, cached, touchstone). Nothing is written to `<project>.hznresults/`.
- **Exit codes.** 0 done; 1 a refusal or any failed run, **including one that did not converge** (its Touchstone is still written and read, and `converged` is
  false); 130 cancelled (the process is interrupted, then killed if it has not stopped in 8 s). Hertzon's message is quoted for exits 1, 3 and 4.
- Options that belong to circuitRF's own solvers (`--device`, `--cores`, `--memory-limit`, `--force`, ...) are refused rather than ignored.

Gate: `tests/Ui.Tests/Hzn/HertzonCliTests.cs` (a stub `hertzon-cli`, and a real solve when `CIRCUITRF_HERTZON_HOME` names an installation). Detail: `src/Design/RESOLVED.md` §HZN-8.

## 44. A `.hzn` as a document: `check`, `explain`, `find` and `em` on EMerge (HZN-2, HZN-7, HZN-9)

A Hertzon project is a document kind (`DocumentKind.Hertzon`, recognised by its `format` key, not its extension), and every verb that reads one is argument
parsing around `HznCli` and `HznEmergeRun` in `src/Design/Interchange/Hzn`; none holds a rule of its own.
- `check x.hzn [--design D]` reports the translation's refusal as one list (every unsupported item, grouped), for every 3D design or the named one. `explain x.hzn
  [--design D] [--setup S]` names what each design became and, per setup, the Hertzon setting that made it and what `em` would run with and where it writes.
  `explain --ref` resolves a `.hzn` reference of a `.c3d` instance (either spelling) and says whether it leaves the workspace. `find` lists Hertzon projects, with
  their designs, inside workspaces and loose.
- `em x.hzn --design D [--setup S]` is the default for a project: the translated design runs on EMerge through `EmRunService.RunThreeDView`, the door a native
  `.c3d` runs through, with the project's own materials attached to the elaborator and the results in `<project>.circuitrf/results/` (never Hertzon's
  `<project>.hznresults`). The run note lists every Hertzon setting circuitRF does not use. Another `--solver` is a refusal (`hertzon` is section 43), and
  `--dry-run`, `--bands`, `--component-ports` and `--reference` are refusals naming the option. The window's Simulate on an opened design is the same run.
- Gates: `tests/Ui.Tests/Hzn/HznCliTests.cs`, `HznEmergeRunTests.cs`, `HznIntegrationTests.cs`.

## 45. `tran` — the transient analysis (brief-trn-1)

`circuitrf tran <file.cnl|.csch> [-a name]... [--set var=expr]... [--stop t] [--step t] [--method trap|gear2] [--solver native|ngspice]
[--all] [-o out.{mat,npy,txt}]` runs a bench's `type=tran` analyses (`docs/design/transient.md`). It owns no simulation: the run is
`CircuitEvaluation.Execute`, which dispatches `TransientRunner` exactly as Simulate does, and a named analysis inside a `parametric_sweep`
is promoted to the sweep by the plan's own rule. `--stop`, `--step`, `--method` and `--solver` REPLACE the directive (§5); `--set` overrides
a global before elaboration.

- **stdout** is a summary per recorded net and IProbe (the value at Stop, the least and the most) and the run's counters (`Tran.*`); the
  waveforms are in `-o`'s file and, under `--json`, inline up to `JsonRun.InlineCubeLimit` values unless `--all`.
- **Refusals** are the engine's, by name: an element a transient cannot step, one refused by what it is (a MOD_Source names the
  envelope analysis), a run whose Stop/MaxStep exceeds MaxSteps.
- **`--solver ngspice`** (or `Solver=ngspice` on the directive; brief TRN-7, `transient.md` §9.3) writes the bench with `netlist`'s
  translation (§46) into `results/ngspice/<analysis>-<time>/` beside the design (the deck, `names.txt`, ngspice's `ngspice.log` and
  its rawfile), runs the ngspice `solver list` finds (`ngspice -b -n -r out.raw deck.cir`) and reads it back as the same cubes on the
  same grid, its version and the deck's path in `__Ngspice`. Its messages are relayed prefixed `ngspice <version>:`. With no usable
  ngspice the run is refused with the sentence naming Settings ▸ Solvers and `circuitrf solver install ngspice`, never run native; an
  element the deck cannot write exactly, a non-zero exit, a missing rawfile or vector are refusals carrying ngspice's last message.
  Ctrl-C kills ngspice and everything it started (exit 130).
- **Exit codes:** 0 reached Stop · 1 refused or failed · 2 stopped before Stop · 130 cancelled. A run the step floor stopped prints and
  writes what it has, `Tran.StoppedAt_s` (s) included, and then exits 2; under `--json` its status is `not-converged`.
- `explain --analysis` adds the solver, the step bound and its reason, the steps that bound implies over Stop, and the circuit's slowest time
  constant against Stop (`TransientEngine.Plan`: the run's own setup with nothing solved, so a refusal there is the run's word for word).
- MCP: `run analysis=tran` (`ToolCatalog`'s `tran` sub-verb, the same options).

Gate: `tests/Ui.Tests/Transient/TransientCliTests.cs` (the verb as a process exports the same bytes as the in-process run; promotion inside
a sweep; the directive through `.cnl` and `.csch`; the refusal with no ngspice discovered). The live ngspice gates are
`tests/Ui.Tests/Transient/NgspiceSolverTests.cs`, skipped with a reason where no ngspice is discovered.

## 46. `netlist -o out.cir` — the bench as a SPICE deck (brief-trn-6)

`circuitrf netlist <path.csch | path.cnl | cell-folder | workspace --cell N> -o out.cir [--analysis TRAN]` writes the bench's transient
analysis as one flat deck in the SPICE dialect, for ngspice (`docs/design/transient.md` §9.2, `docs/design/spice-models.md` §15). The
format comes from the extension, as `plot` and `render` take theirs; `.cir` is the only one that takes a `.cnl` as input, because a
netlist is a bench here rather than something to re-emit. `--analysis` names the transient analysis when the bench has several; one is
taken without it, none is a refusal.

- **It owns no translation.** Every byte is `SpiceDeckWriter.Write`'s, on the bench elaborated as `check` elaborates it
  (`SpiceDeckVerb.Deck`). The writer is exact or it refuses (D7): **any refusal exits 1 and writes nothing**, and every refusal is listed
  at once (`netlist.deck.untranslatable`), never the first alone.
- **stdout** is the path written; **stderr** carries one line per line written as `TXL`/`CPL` (`SpiceLines=rlgc`, with its largest
  |ΔS|) and per element written as circuitRF's fit (`SpiceFit=yes`).
- **`check`** under `Solver=ngspice` reports each element the writer would refuse as `check.tran.untranslatable` (an error) and each
  fitted line's |ΔS| as `check.tran.line-fit` (info), before any run.
- MCP: `netlist` with an `output` ending `.cir`, and `analysis`.

Gate: `tests/Ui.Tests/Transient/SpiceDeckWriterTests.cs` (the verb as a process writes the in-process writer's bytes; a refusal exits 1
and writes nothing; the round trip through circuitRF's own reader; the refusals; names; the TXL/CPL extraction; the discontinuity table;
a comment-stripped scan finding the dialect written only by `SpiceDeckWriter`).

### 46a. `netlist -o out.sim` — the bench as a VACASK deck (brief-vck-2)

`circuitrf netlist <bench> -o out.sim [--dialect vacask|ngspice] [--analysis A1,A2]` writes the bench as one flat deck in VACASK's
netlist dialect (`docs/design/vacask-and-snp2le.md` §2.5, §2.8). `.sim` picks VACASK and `.cir` picks ngspice; **`--dialect` says it
outright and overrides the extension** (and needs `-o`). `VacaskDeckVerb` is argument handling and reporting; every byte is
`VacaskDeckWriter.Write`'s, on the bench elaborated as `check` elaborates it, and **Generate Netlist writes the same bytes**
(`ExternalDecks.WriteBeside`, in `src/Design`, which the GUI command calls and which holds the one rule for which analysis belongs to
which solver).

- **Every analysis VACASK can run is written by default, whatever its card's solver** — a user exporting a deck wants the deck:
  DC as `op`, S-parameters as `acsp` (each top-level Port, Term or P1Tone a 0 V `vsource` plus its series resistor; a complex or
  frequency-dependent Z is refused), transient as `tran`. One `control` block holds them all, each writing `<analysis>.raw`.
  `--analysis` limits them. An analysis the dialect cannot run is **listed on stderr as skipped**; a bench with none is a refusal
  (`netlist.deck.vacask-no-analysis`).
- **A `parametric_sweep` is written as its inner analysis at the bench's own values**, with a stderr note: the sweep re-elaborates the
  bench at each point and the deck holds resolved values, so there is nothing for VACASK's own `sweep` to vary. circuitRF runs a sweep
  one VACASK process per point (VCK-3), which is why this is not a limitation of the run.
- **Beside the deck:** the Verilog-A sources it loads (a circuitRF Verilog-A device is loaded from its `.va`, found beside the
  compiled model; one with no source is refused by device) and a one-line `README` naming the bench and circuitRF's version. An existing
  `README` that is not circuitRF's is left alone.
- **Exact or refused (D7), every refusal at once, nothing written** (`netlist.deck.vacask-untranslatable`). A placed SPICE file is
  refused (VACASK reads its own dialect), as is IC on an inductor, a negative coupling, a zero rise or fall on a pulse, a repeating
  PWL that does not start at 0 and return to its first value, a coupled line, and — because VACASK has no TXL or CPL —
  `SpiceLines=rlgc`. `SpiceFit=yes` is written for VACASK as it is for ngspice, with the same notes.
- **S-parameter blocks follow `SnpAs`** (`snp2le`, `fit`, `refuse`; `vacask-and-snp2le.md` §5) in both dialects, and `file` in ngspice's DC, S-parameter and AC decks: the include of each converted
  file is written beside the deck. `check` says `check.touchstone` per block (converted when it runs, already converted, or the refusal) and converts
  nothing; `explain --analysis` names each block's route.
- **`check`** reports the same refusals as `check.vacask.untranslatable` for each analysis whose `Solver` is `vacask`.
- MCP: `netlist` takes `dialect` and `analysis` (comma-separated for `.sim`); `output` may end `.sim`.

Gate: `tests/Ui.Tests/Vacask/VacaskDeckWriterTests.cs` (a golden deck per element-table row under `testdata/vacask/`; the refusals; the
verb as a process; Generate Netlist's extra file) and, unchanged, `SpiceDeckWriterTests` for ngspice. Regenerate the goldens with
`CRF_REGEN_VACASK=1`, and read the diff: the decks are the contract. The live gate runs every golden under VACASK and skips when none is
found (`CRF_VACASK` names one).

### 46b. `dc`, `sparam` and `tran` on VACASK (brief-vck-3)

`circuitrf dc|sparam|tran <bench>` runs each analysis on the solver its directive names: `Solver=native|vacask` on `dc` and `sparam`,
`native|ngspice|vacask` on `tran`, absent meaning native. `dc` and `sparam` have no flag for it: the key is the bench's, so a bench runs
the same in the GUI, on the CLI and on another machine. `sparam --freq` replaces the directive's sweep and leaves its solver as it is. With `Solver=vacask` the verb writes the deck `netlist -o x.sim` writes, runs VACASK on it and prints
and exports the cubes it always does; stderr says `solved by VACASK 0.3.4 (<program>); its deck: <path>`. **With none found the run
is refused, naming `circuitrf solver install vacask`, and is never run natively.** A value the type cannot use (`Solver=ngspice` on
`sparam`) is refused by name. A `parametric_sweep` around a VACASK analysis runs one VACASK process per point, each on that point's own
netlist. Cancelling exits 130 and leaves no process.

- **`check`** reports `check.solver.invalid` for a value the type cannot use, `check.vacask.found` or `check.vacask.not-found` for
  the VACASK a run would use, and `check.vacask.untranslatable` for each element the writer would refuse.
- **`explain --analysis`** adds `Solver: vacask 0.3.4 at <path>, method acsp`, or that none is found with the install verb, or the
  refusal. A native analysis adds no line.
- **MCP `run`** takes the same benches; `host=` sends a bench that names VACASK to a host that has one, and refuses before anything is
  sent to one that has none.

Gate: `tests/Ui.Tests/Vacask/VacaskRunnerTests.cs`, whose live tests run against the VACASK discovery finds and skip with their reason
when there is none.

### 46c. `ac` — the small-signal response (brief-vck-4)

`circuitrf ac <bench>` runs the bench's AC analyses (`analysis AC1 type=ac Start=1k Stop=10G Points=201 Log=yes`), on the five-step
anatomy of a run verb. It owns no simulation: the run is `CircuitEvaluation`'s, as Simulate's. `-a`, `--set`, `-o`, `--all` are the
other run verbs'; `--start`, `--stop`, `--points`, `--log`/`--linear` and `--solver` **replace the directive** (§5), so every point of a
wrapping `parametric_sweep` re-resolves them. A sweep names its band as the S-parameter directive does (`Unit=`, `startUnit=`, inline
units), because both read it through one function.

- **The stimulus** is each independent source's `AcMag` (V or A, default 0) and `AcPhase` (degrees, default 0), on `Vdc`, `Idc`, the
  tone sources and the waveform sources. They are taken off the instance line at elaboration (`ElaboratedComponent.AcStimulus`), so no
  model reads them and **no other analysis changes**. In an AC run every source plays only its stimulus: its DC value, a tone or a
  waveform is not excitation, so a source with `AcMag=0` is off (a short, or an open).
- **Native**: the DC operating point (refused when it does not converge: the response is about it), then the S-parameter engine's
  assembly with every nonlinear device linearised there, ports as their `1/Z0` terminations and the sources' AC values as the
  right-hand side. Cubes `V[freq, node]` and `I[freq, branch]` (complex; every labelled net, every IProbe, as a transient records
  them) and `OP.V[node]`. A bench with no stimulus is refused, naming `AcMag`; exit 1.
- **`Solver=ngspice|vacask`**: the decks gain `.op` + `.ac` / `analysis ... op` + `analysis ... ac`, and each stimulus is a second source
  in series (a current source's, beside it), so it holds whatever form the source's own line takes. **ngspice's `.ac` has no list**: a
  grid no one linear, per-decade or per-octave line reproduces to 1e-9 is written as several `.ac` lines, which come back as several plots. The cubes are the native run's.
- **`check`** reports `check.ac.refused` (no stimulus, or the writer's refusal for the solver the directive names). **`explain
  --analysis`** names the verb that dispatches it.

Gates: `tests/Engine.Tests/AcAnalysisTests.cs` (closed forms to 1e-9; a BJT stage's gain against the S-parameter run's S21/2 to 1e-9) and
`tests/Ui.Tests/Ac/` (the RLC against ngspice and VACASK to 1e-6, each skipped with its reason where not discovered; the decks; the verb
as a process against Simulate's bytes).

### 46d. `hb` and `osc` on VACASK (brief-vck-5)

`circuitrf hb|osc <bench>` runs on the solver the directive names: `Solver=native|vacask` on both, `Method=hb|shooting` on `hb` and
`TStab=` on both, with `--solver`, `--method` and `--tstab` replacing the directive (§5). **`Method` and `TStab` are VACASK's keys:
with `Solver=native` they are refused by name**, and `Method=hb` with a `TStab` is refused (hb has no stabilisation). Shown by `check`
(`check.solver.invalid`), by `explain --analysis` (`method hb`, `pss (shooting)` or `pss (shooting, free-running)`) and by a run.

- **`Method=hb`** writes `hb` with the bench's tones, `MaxHarm` as `nharm` (one tone, `samplefac=1 shift=0`: the colocation points a plain
  FFT has) or the diamond order `MaxMixOrder` as `immax` (several). Its phasors land in the native cubes by frequency: a frequency
  the two grids do not share is a refusal naming it, never an interpolation.
- **`Method=shooting`** writes `pss driven=1` with `tper` the fundamental's period and `tstab` (default ten periods). One period has
  to contain the drive: tones must be whole multiples of one fundamental (the HB engine's own rule, 1 Hz), else it is refused; the
  retained products may reach at most harmonic 1000 of it. The waveform's harmonics 0…K (K = `MaxHarm`, or the highest retained
  product's for several tones) are taken by the trapezoid rule over VACASK's own points and written as `V[node, harmonic]`; several
  commensurate tones are read onto the mixing indices as the native run reads such a set. The period itself is `Period.V` [time, node]
  and `Period.I`.
- **`osc`** writes `pss` with the period of `Fguess`, `TStab` (default a hundred periods) and an initial condition at the OscProbe's net
  (`KickV`, as the native seed's). `Fosc` is the converged period's reciprocal, `Aosc` the fundamental across a shunt probe (the loop
  current through a series one), and the phase reference is the probe's fundamental, as the native run's. A run that converges to the
  circuit's own DC solution (no oscillation) is refused.
- **Tolerances.** hb and pss decks carry `reltol=1e-6 vntol=1e-9 abstol=1e-12` and `pss_minpts` of at least 2000: under the transient's
  1e-3 a shooting run's harmonics are good to 0.02 dB, under these to 0.002 dB.
- **Not here**: the small-signal sweep, noise, S-parameters under drive and phase noise are refused by name (the noise brief); loadpull
  and pursuit are native only. The result has no `INl` and no device-port currents: those are circuitRF's own internals.

Gate: `tests/Ui.Tests/Vacask/VacaskPeriodicTests.cs`, live against VACASK where one is discovered (and skipped with its reason where not).

## 47. `pcell` — the PCell Designer, headless (brief-pcd-7)

`circuitrf pcell new | check | render | export | import` is the PCell Designer with no window
(`docs/briefs/brief-pcd-0-overview-and-contract.md`). ONE verb with nouns, on `Authoring.cs`' terms, and it **owns no
designing**: every noun calls the `src/Design/PCellDesigner` (or `SchematicSync`) function the window's own command
calls, so the two write the same bytes.

| Noun | Calls | stdout | Exit 1 |
|---|---|---|---|
| `new <workspace-or-dir> <name>` | `PCellDesign.Create` | the created paths, cell folder first | an invalid name, an existing folder |
| `check <cell> [--severity warning\|error]` | `PCellDesignCheck.Run` | one summary line; each finding on stderr as `check` prints one | an error, or a warning under `--severity warning` |
| `render <cell> -o <out> [--set name=value]…` | `DesignedCellLayout.At`, then `Render.RunLayout` | as `render` | as `render` (130 cancelled) |
| `export <cell> -o <file.cpcell>` | `PCellPackage.Export` (the check first) | the package written | a refusal in its findings |
| `import <file.cpcell> --into <dir>` | `PCellPackage.Import` | the cell folder written | a refusal (another package by that name) |

- **A designed cell only.** `check`, `render` and `export` refuse a cell whose `.ccell` has no `PCellDesign`
  (`pcell.cell.not-designed`); `render` and `check` take any cell.
- **`render` is `render`.** A designed cell's layout at values exists only in memory, so `Render.RunLayout(args,
  documentPath, view)` runs the `render` verb unchanged on that view as the `.clay` at `documentPath` (the cell's primary
  `.clay`, else `layout/<Name>.clay`): its instance references, technology walk and generated cells resolve from there,
  and every viewport, layer and theme flag is `render`'s. Nothing is written but the picture and the planner's generated
  cells. A `--set` value is an expression evaluated to base SI (`Lpad=200um`); a name the cell does not have is ignored
  as `EmEvaluation.Apply` ignores it. The planner's report lines arrive as `pcell.render.plan`, a warning as a warning.
- **The technology** is what `TechnologyResolver.ResolveForDocument` gives that `.clay`; none is `pcell.cell.no-technology`.
- **Findings pass through.** PCD-5's `pcell.*` ids from the check, export and import reach stderr and `--json`
  unchanged. The verb's own ids: `pcell.args.noun-required`, `.unknown-noun`, `.unknown-option`, `.required`,
  `.extra-argument`, `.set-malformed`, `.unknown-severity`; `pcell.cell.not-found`, `.not-designed`, `.invalid-name`,
  `.exists`, `.no-workspace`, `.no-technology`; `pcell.new.refused`, `pcell.render.refused`, `pcell.render.plan`.
- **A filter as a designed cell.** `filter … --realiser R --pcell <name>` (MCP `create what=filter pcell=<name>`) makes one
  through `PCellFilter.Make` (brief-pcd-12); every noun above then takes it.
- **MCP:** the `pcell` tool, `what=` the noun; `render` advertises `render`'s picture options (`ToolCatalog`'s
  `LayoutPictureOptions`, one list for both tools).

Gate: `tests/Ui.Tests/PCellDesigner/Pcd7PCellVerbTests.cs` (each noun as a process against the in-process call, byte
for byte; a comment-stripped scan that `PCellVerb.cs` holds no logic), and `ServeProtocolAdapterTests`' tool list and
argument probe.

## 48. `simulate`, `remote`, and `--host` — runs on a remote host (brief-em3d-145, 146)

`circuitrf remote check|status|config|runs|mesh|collect|stop|later|remove [--host <host>] …`, `em --host <host>|local` and
`solver list --host <host>`. `em-3d.md` §7.5 is the design.

- **The verb owns nothing.** `src/Cli/Remote.cs` parses, refuses and reports. `check` is `Em3dHostSolvers.CheckHost`, `status` and `config`
  are `HostReport` and `HostConf`, `runs`/`stop`/`later`/`remove` are `RemoteRuns`, `mesh` is `HostMesh` and `collect` is `Em3dCollect.Run`: the functions
  Settings ▸ Remote calls.
- **Which host.** `--host` is a saved host's name or an ssh destination, and an unsaved one works. With none, the host 3D EM runs use, then the only one
  saved. `check` alone takes none to mean this computer, since that is how a host's own administrator runs it.
- **`em` follows the saved choice with no flag**, as Simulate does, and `--host local` overrides it. A planar or thermal run follows the
  choice for its own kind. Ctrl-C cancels on the host too. A process killed any other way leaves the run going, and its record is what `collect` finds. Ctrl-C during `remote collect`
  stops the following and not the run, which can be collected again; `remote stop` ends it.
- **`--dry-run` sends nothing.** It asks the host for its memory and queue and judges the estimate against them.
- **`check` exits 1 only for a required step.** Its steps are the sections of the page *Setting up a remote host*, in order, with the same ids; a test
  holds the two together.
- **An administrator's command is printed, never run.**
- **MCP:** the `remote` tool, `action=` the noun, and `host` on `run analysis=em` and `solver`. `--set key=value` is `config`'s positional in the
  spelling a repeated tool option needs.

### 48.1 `simulate`

Every other run verb runs one analysis. This one is the window's Simulate: `CircuitEvaluation`'s plan and execute, and `ResultsWriter.WriteRun` for the
file. `--dry-run` is `CircuitRunEstimate`: nodes, points and memory, or no memory where only the solve can tell. Exit 0, 1, 2 and 130 as the other run
verbs have them.

### 48.2 What a host runs

One call of `serve` in the host's own circuitRF (`HostServe`), started by the same supervisor as a 3D solver's step and with its input and output
kept as files. So it has its place in the queue, outlives the connection, and is read again from any line. `HostCircuitRun`, `HostEmRun` and `HostStudy` say
what is sent for each kind.

### 48.3 `--host` on a circuit verb

`src/Cli/HostVerb.cs` knows no verb: it sends the file the command names with everything it reads (`RunInputs`), runs the same arguments there, and
prints what that printed with this computer's paths in it. A flag that changes the design is refused.

- **Versions.** `HostFit` looks up what the design uses in the tables the host's `reference` and `tools/list` give. A key at its default is dropped. One that is set is
  a refusal, unless `--host-ignore-unknown`. An unknown analysis or component is always one.
- **`--send-kit <name>`** answers the question the window asks before a kit's files are copied.

### 48.4 `job action=stop|pause|resume`

`stop` ends after the batch in flight and keeps the best point or the finished trials; on a planar EM sweep it keeps the solved points. `pause` and `resume` are for
an optimization and a yield run. A corner run has none of them, here as in the panel. A run offers its `RunHold` through `RunHost.Offer`, and the panels use the
same call for a run on a host. `circuitrf.data` in a progress notification is the run's own progress record, which is what a panel reads.

Gate: `tests/Ui.Tests/Remote/RemoteCliTests.cs`, `RemoteAgentTests.cs`, `HostCircuitTests.cs`, `HostEmTests.cs` and `HostStudyTests.cs`.

## 49. `new layout --from-schematic --place` and `new schematic --from-layout` (brief DOH-8)

Both are the GUI's update commands, run on files: `LayoutFromSchematic.Run` and `SchematicFromLayout.Run` in `src/Design`, which
Design ▸ Update Layout from Schematic and Update Schematic from Layout call through their undoable wrappers. `new schematic` is the
mirror noun of `new layout`, not a new verb.

`--place U1=-4.445mm,-1.302mm,0` puts a part the schematic draws inside a package at a pose in that package's frame (mm offset from
its origin, degrees; units required, as on a layout everywhere). It is a flag of Update Layout rather than a `place-instance` verb
because it edits nothing the schematic does not already hold: the part, its cell and its package all come from the schematic, the
instance is linked to its part like every other one Update Layout draws, and a part that is not inside a package is a warning, not
a placement. Repeat it per part; a second run moves a placed part. MCP: `create what=layout place=[...]`, `create what=schematic
fromLayout=true`.

Gate: `tests/Ui.Tests/SchematicSync/PackageAndPinPlacementTests.cs`, `AuthoringCliVerbTests`' source scan.

## 50. `line` — the Line Calculator, headless

`circuitrf line <type>` answers what Tools ▸ Line Calculator answers and writes the pictures it shows. It takes no document, like `filter`.

- **It owns no calculation and no drawing.** The numbers are `LineCalcElement`'s and `LineCalcSweep`'s (`src/Design`), the cross-section and its fields
  `LineCrossSectionRenderer`'s and the curves `LineCalcPlot`'s (`src/Render`). The sweep, the CSV and Touchstone text, the curves and the field map were
  the view model's; they moved so that both call one copy.
- **One `--set` for every number given**, by key. `LineCalcElement`'s boxes are the keys, so a box added to an element is a key here with nothing written. The
  board's details are a table in `LineVerb.cs`, each with the `LineDetailUse` that gives a cross-section a place for it.
- **`--target` is apart from `--set`** because the same letters mean two things: `S` is a gap to give, `Zd` an impedance to reach. A key on the wrong one is
  refused with the right flag. With no `Phase` asked for, the length given stands; the window always solves for both, since both boxes are on screen.
- **`Zd` alone varies `W`.** The window opens on W and S, for which Ze must also be asked. On a command line that default would answer `Zd=150` with a refusal
  about a Ze nobody typed.
- **A shield is in the synthesis.** `--target` solves the section with every detail set, so `--set Shield=1mm --target Z0=50` sizes the line under its lid.
  `--solver formula` cannot, and says so as a warning (`LineBoardDetails.FormulaHasNoShield`, the window's own words).
- **What would be ignored is refused**: a shield on a coax, a cover's εr with no cover, a finish under a mask, `--plot` with no `--sweep`.
- **Every file is built before the first is written**, so a refusal or a cancellation leaves none.
- **`result.line`** holds SI values by key. A sweep shows at most 11 rows there, and says so (`pointsShown`); the file holds all.
- **`impedance --tech`** stays: it compares the circuit model with what Trace Impedance Analysis reports of a line drawn at that width, a question about that analysis.

Gate: `tests/Ui.Tests/Cli/LineCliTests.cs`.

## 51. `report` — a design review as slides

`circuitrf report <deck.json> -o review.pdf` writes landscape slides, every picture vector. The Doherty Designer's Report button is one deck handed to it
through the `report` host call (`plugins.md` §7).

- **It draws no picture of its own.** A picture is a `plot` or `render` command without its `-o`, run by that verb and taken before it is encoded. The verb is
  given the slot's size, and `plot` is given `--fill`, unless the command states a `--size`. A picture that can only be a bitmap is refused by its own verb.
- **What a picture leaves out is written under it**, from its `--hide` and `--hide-layers`.
- **A picture that fails stops the report**, named with its command. No file is left half written.
- Relative paths are the deck's folder's.
- **`mark` is a few words at the right of a slide's title**, small, for what its numbers were simulated on.
- **Items marked `"level": true` start at one height** across their columns, the lowest of them, so two plots side by side line up whatever stands above.
- **A title or heading too long for its place is set smaller** before it is cut. A table's head and a figure's `goal` may have more than one line, with `\n`.

```json
{"title": "…", "subtitle": "…", "footer": "…", "note": "on every slide, such as the unit", "slides": [
  {"title": "…", "takeaway": "one line; a longer one is set smaller, on two", "large": false, "mark": "what its numbers stand on", "columns": [1, 1], "items": [
    {"column": 0, "heading": "…", "picture": ["plot", "run.npy", "--trace", "cube=S,i=2,j=1,y=db"], "caption": "…"},
    {"column": 1, "table": {"columns": ["", "2110 MHz"], "rows": [["Peak power", "57.6 dBm"]]}},
    {"column": 1, "figures": [{"value": "60 %", "label": "Efficiency", "goal": "60 %", "met": true}, {"value": "59.7 %", "label": "missed by a little, in orange", "met": false, "near": true}]},
    {"column": 1, "bullets": ["…"]}, {"column": 1, "text": "…"}]}]}
```

For the 3D pictures, `render <view>.c3d` takes `--filled` (flat faces with their edges, in vector), `--hide <part,…>`, `--focus <part,…>` (frames the
picture on those parts) and `--transparency <part=0..1,…>`. A part is an object's name, a material's, or a wire array's.
Bond wires are drawn as they are in the view, also where a setup solves them as ribbons; `--setup <name>` draws what that setup solves.

`--heat <temps.json>`, with `--filled`, paints temperatures already solved along the bond wires and the placed layout's lines, in 64 colour bands with a
legend above the picture. Nothing is solved here.

```json
{"title": "Wire temperature, °C", "min": 125, "max": 181, "wires": {"MD1/1": [125, 160, 131]}, "traces": {"TLM1": [101, 104]}}
```

A wire is its array and number, a line its instance in the layout (`XP.TLDM` inside an instance), each a list equally spaced from its first end to its other.
They are the `WireTempAlong` and `TraceTempAlong` cubes of a harmonic-balance run. A name that is not in the view is a refusal. Other parts are paled.

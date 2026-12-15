# Data Display — Phase 7 Plan

Roadmap for the circuitRF Data Display. This is the **plan** document: it locks the decisions made in
the Phase 7 kickoff, fixes the architecture spine, and breaks the work into sub-phases. Finer design of
each sub-phase happens when we arrive at it. Sub-phase 7.4 (contours) now has its own detailed design note,
`docs/design/loadpull-contours.md` (reference materials in hand).

Read with: `data-model.md` and `src/Core/Data/CLAUDE.md` (the DataSet/DataCube contract — the splotRF
seam), `data-export.md` + `src/RfCore/Export/CLAUDE.md` (`.npy` native format, exporter/importer),
`npy-data-consumer-guide.md`, `loadpull.md` (loadpull result shape), `ui-architecture.md` (Dock layout +
tear-off), `ui-design.md` / HIG, and `project-file-formats.md` (where the display-config format is registered).

The Data Display reuses **splotRF's proven Data Display** (its plot/trace/marker model, renderers, and
plot inspector) ported into circuitRF, with the modifications below.

---

## 1. Locked decisions (Phase 7 kickoff)

1. **Surface = a tear-off document tab.** The Data Display is a docked **document** in the workspace,
   consistent with the Schematic and Symbol Editor tabs, and **tears off** into its own window using the
   same mechanism those documents already use.
2. **Free-floating, file-addressed data.** A Data Display is **not** bound to one schematic or one run.
   It plots from **files**: `.npy` (circuitRF native) and Touchstone (`.sNp`). It can pull traces from
   *any* `.npy`, including files produced by other schematics or sessions. (See the data spine, §2.)
3. **Per-run `.npy`, overwritten, in a workspace-level `results/`.** A simulation run writes the
   canonical results `.npy` for that schematic and **overwrites it each run** (the "VendorA dataset on
   disk" model), in a workspace-level `results/` directory kept **external to the cell's on-disk folder
   structure** (results are never written inside the cell folder). **Path = `results/<schematicKey>.npy`**
   (flat — see `results-dataset-layout.md`'s own resolved Open Question 1; the per-schematic-
   subdirectory form `results/<schematicKey>/run.npy` that had shipped here was a documented-vs-
   implemented divergence, fixed by brief-results-storage-and-data-display.md, R-res-1)
   — **one grouped DataSet for the whole testbench** (a group per analysis + a `measurements` group),
   superseding the original one-file-per-analysis decision. The grouped layout, `Analysis.Cube`
   addressing, and the storage format are specified in **`results-dataset-layout.md`** (naming rule +
   collision handling still in §3/7.0). This file *is* the address the display uses for "this schematic's
   latest results." Strict overwrite (no N-run history for now). Alpha "no back-compat / break the format
   freely" applies (`src/Core/Data/CLAUDE.md`): overwrite in place, never migrate.
4. **Starts empty; user authors it.** A new Data Display is a blank canvas the user populates. No
   auto-plot on run.
5. **Full layout persistence.** The authored display (tabs, plots, traces, markers, axes, data-source
   references) is saved to disk and reloads faithfully. **Templates are deferred** (a later, separate
   feature — a saved display reused as a starting point with re-pointed data sources).
6. **Performance is a first-class requirement.** The display must feel snappy and responsive. This
   constrains family-sweep expansion, contour fitting, and redraw (see §4).
7. **Multi-dimensional traces** are authored by **axis-role assignment** over a cube's named axes (X /
   pinned / family) — see §2 and sub-phase 7.3. A **family sweep is ONE trace object** that renders N
   curves; the user never adds/removes a trace per sweep point (see 7.3). The family system as shipped —
   roles, the `~` shorthand marker, auto-recognition, and rendering — is documented in `family-curves.md`.
8. **Contours are first-class and fully user-controlled.** Form: *"Metric at constant value of a
   different metric"* — e.g. Pout at constant 3 dB compression, Efficiency at constant Pout = 45 dBm,
   Gain at constant back-off. Plottable in the **Γ-plane (Smith)** *or* the **Z-plane (Rect)**. Detailed
   design gated on the white paper + Python (sub-phase 7.4).

---

## 2. Architecture spine

### 2.1 One data model: DataSet / DataCube (already built)
Everything plotted is a `DataCube` from a `DataSet` (RfCore). This is already true of every engine
result (S-param, HB, parametric sweep, **and loadpull** — `LoadpullEngine.BuildLoadpullDataSet` emits
cubes). A **1-D slice of a cube is a trace**; the cube's named, unit-bearing axes carry the x-axis and
its units. `DataSetBuilder.FromSnp` already lifts a Touchstone file into an `S {freq,i,j}` cube, so
Touchstone overlay is the same machinery, not a parallel path.

splotRF today binds a trace to `(SourcePath, MatrixType, row, col)` → `S(i,j)` vs freq. That is exactly
the special case "slice `S {freq,i,j}` with `i,j` pinned, `freq` kept, apply a Y-format transform." The
Phase-7 generalization is to bind a trace to **(data source, cube name, per-axis slice spec, transform)**.

### 2.2 File-addressed data sources
The display owns a **data-source library** (the generalization of splotRF's `SnpLibrary`). Each source
is a file resolved to a `DataSet`:
- **`.npy`** → `DataSetImporter` → `DataSet` (the native path; includes simulation results).
- **Touchstone `.sNp`** → `TouchstoneIO` → `SNP` → `DataSetBuilder.FromSnp` → `DataSet`.

A source is addressed by **path**. Sources reload on change (splotRF already does file reload + broken-
entry handling). "This schematic's latest results" is the well-known per-run `.npy` (§1.3); when a run
overwrites it, bound traces refresh — no special in-memory coupling.

> **Why file-addressed (not in-memory handle):** it makes free-floating, cross-file overlay, persistence,
> and the VendorA-style on-disk dataset all fall out of one mechanism. The file address stays the
> canonical, persistable identity of a trace's data.

**In-memory results under a file's path (built, brief-tuneopt-3).** A live tuning session or an optimizer
plots its results with no write→read round trip: it **publishes** a `DataSet` under the schematic's own
results path (`DataSourceLibraryViewModel.Publish`), and every trace bound to that path re-resolves
against it with no change to the trace — the path is still the identity, only the bytes come from
memory. A publication is a newer version of the source until the session drops it (the display returns
to the file as it was) or the file changes on disk (the file wins). On Stop the last displayed result is
written to the file with a `__TunedValues` cube listing the tuned values. Only a source the display
already holds, from a `.npy` that exists, can be published over.
- **Frames coalesce:** a publication arriving while the display is still drawing the previous one
  replaces whatever was waiting, so the display redraws once more, for the newest; the library counts
  redraws and skipped frames.
- **Chip:** while a source shows published data the toolbar carries a small **Tuning** (or
  **Optimizing**) chip.
- **Snapshot ghosts:** a snapshot freezes what a source shows; every trace bound to it draws a faded
  copy of itself (same colour, reduced opacity, no markers) under the live curve — `Plot.GhostTraces`,
  which nothing that saves, autoscales, lists the legend or hit-tests reads. The GUI's copy and export
  draw them, because they draw the live plot; `circuitrf render` never does, because it builds its plots
  from the `.cdd`. A Table draws no ghosts.

### 2.3 Trace = source + cube + slice + transform
A trace references: data source (path), cube name, a **slice spec** (per named axis: pin-to-index /
keep-as-X / family-iterate), and a value transform (`dB20`/`dB10`/`mag`/`phase`/`real`/`imag`/`conj` or
none). The existing splotRF trace fields (line/marker style, secondary axis, Z0, table formatting,
per-trace markers) are retained.

**Store trace identity as separate components, never a pre-joined string.** The identity is roughly
`<source> · <analysis> · <cube/quantity> · <slice> · <transform>`, and each must be a distinct field on
the trace. This is what makes the minimal display-name policy (§2.7) cheap; a pre-joined label makes it
painful. (The source is the run's one `run.npy`; the **analysis** component is the cube's **group** within
that file — addressed `Analysis.Cube`, e.g. `HB1.V` — see `results-dataset-layout.md`.)

### 2.4 Plot types
Reuse splotRF's set: **Rect** (X vs Y), **Smith**, **Polar**, **Table**. Phase 7 adds **contour** as a
rendering capability **on the Γ-plane (Smith) and Z-plane (Rect)** substrates (7.4), not a fifth bare
type. Overlay rules (locked): a contour plot may overlay 1-port Touchstone (`.s1p`) reflection data;
it does **not** mix with power-sweep line traces (e.g. Gain vs Pin) — those are a different plot.

### 2.4a Axis scale — the X axis is Linear or Log (LOGX, 2026-09-14)
`Axes.XScale` is `Linear` (the default, and every axis the display drew before this) or base-10
`Log`, and it is a property of the **axis**, never of a trace: two traces on one axis cannot disagree
about its scale. It applies to **X only, and to Rect only** — the Y axis is already logarithmic where
it matters (`YAxis: Db`), and a Smith or Polar X carries Re(Γ), which is signed, so
`PlotRenderer.BuildTransforms` engages the log map on Rect alone.

It exists because circuitRF's own EM kernel writes log-spaced sweeps by default (a `.cem` whose
`Frequency.Kind` is `Log`), and a decade-spanning sweep drawn on an affine axis is unreadable: an
11-point run from 1 MHz to 2 GHz put five of its points inside the first seven pixels.

**One map, so every consumer follows.** `TransformSet` carries an `XLog` flag and maps
`log10(x)` when it is set — `XScale` is then px per decade — and `PrimaryFromCanvas` inverts it
exactly, which is what marker placement and hit-testing rest on. The grid, the ticks, the traces, the
marker glyphs, the drag, the VSWR locus, the contour renderer and the `render` verb's composer all
obtain their mapping there. The three pieces of axis arithmetic the transform does **not** own —
`Axes.Window`'s left-edge repair, `Axes.Translate` (pan) and `PlotControl.ZoomedWindow` (wheel) —
each carry their own log arm, because a log axis pans and zooms in the RATIO, not the difference.

- **Ticks.** Majors are decades and minors the 2…9 within each, down to two decades in view; inside
  that, majors become `{1,2,5}·10ⁿ`; narrower still, the linear lattice. The mapping stays
  logarithmic in every tier — only the choice of where to put the marks changes — and the tiers exist
  because a decade lattice produces no tick at all on a window of 1…2 GHz.
- **Labels keep ONE SI prefix per axis**, the rule every other axis follows, because the tick numbers
  are read against one stated unit in the X label and the Axes Limits Min/Max are typed in that same
  unit. A decade-spanning frequency axis reads `0.001 / 0.01 / 0.1 / 1 / 10` under `(GHz)`.
- **Autoscale frames the enclosing decades**, from the smallest positive X rather than from a
  bounding box — a legal 0 Hz point puts that box's left edge at exactly zero.
- **A point a log axis cannot place (X ≤ 0) is dropped VISIBLY.** The polyline breaks rather than
  bridging, and `Plot.LogXHiddenPointNote` states the count beside the X-axis label. A DC point is
  legal and ordinary; a point that vanishes without a sentence is the defect this mode exists to stop.
- **Entry point:** the Axes Limits flyout's X Axis block (`AxesLimitsView.axaml`), a `Linear | Log`
  selector beside the Autoscale checkbox. Those fields apply per keystroke, so a non-positive minimum
  is **rejected, never coerced** — a typed `0.001` passes through `0` on the way.
- **Persistence:** `AxesConfig.XScale`, written as a name and defaulting to `Linear`, so a `.cdd`
  written before the field existed reads back as the picture it was saved as. `render <path.cdd>`
  needs no flag of its own; `render --window` is unaffected, because it names world coordinates.

Detail, the decisions and the traps: `src/Render/DataDisplay/RESOLVED.md` §LOGX.

**The left Y axis can be Log too (discussion #52).** `Axes.YScale` already mapped a log left axis for
code that built a plot for one purpose (the Signal Designer's CCDF); it is now a user setting —
`Plot.SetYScale`, from the Axes section of the Plot Inspector and from Axes Limits, Rect only, one undo
step. It follows the X rules above: Autoscale frames enclosing decades (the "y" autoscale no longer rounds
them to a linear step), the ticks are the same lattice, a non-positive typed limit is refused, `Translate`
and `ZoomedWindow` work in the ratio, and a point at Y ≤ 0 is dropped VISIBLY —
`TransformSet.IsPlottable` breaks the polyline there and `Plot.LogYHiddenPointNote` joins the X note on the
X-label row (no other row fits). The secondary axis stays linear. `AxesConfig.YScale` is written only
when Log, so a display that never used it saves the bytes it saved before.

### 2.5 Persistence
The authored display serializes to a circuitRF display-config file with extension **`.cdd`** ("circuitRF
data display", locked). splotRF's `.splot` is the structural template: tabs → plot containers → traces →
markers + axes windows. Open item: whether/how to register `.cdd` in `project-file-formats.md` and the
workspace (a 7.1 detail). Data is **not** embedded; only source paths + slice/style state are stored, and
sources reload on open (matches splotRF). Templates (a display reused with re-pointed sources) are
deferred.

### 2.7 Trace display name — minimal-label policy
The `.npy` **path** is a fully-qualified, stable machine address (verbose is fine). The trace's **display
name** in the plot is the opposite: show the **least** that still disambiguates. The label is computed at
the **plot/legend level** (across the traces sharing that plot), not baked into each trace — it is a
function of *what varies in this plot right now*:
- Any identity component (§2.3) that is **constant across all traces in the plot is dropped**; the label
  is the shortest suffix that still tells the traces apart. One analysis in the plot → analysis name
  dropped (`S21 (dB)`, not `SP1·S21`). Add a second analysis → it reappears only where needed
  (`SP1·S21`, `HB1·V(drain)`). One source → source prefix dropped; two sources → it returns.
- This is the same idea splotRF already ships in `SnpLibraryViewModel.UpdateDisplayNames` (shortest unique
  filename suffix), lifted from file paths up to trace-identity components.
- A **family** factors its shared part into the legend title; each curve is labelled by its family-axis
  value (`Pin = −10 dBm`, …).
- **Auto by default, with a per-trace user override** (an explicit custom name always wins).
- The label **recomputes when traces are added/removed** from the plot.
Detailed in sub-phase 7.2 (it is a 7.2 concern; recorded here so the trace identity model carries the
components separately from the start).

### 2.8 Plot Inspector — the AnalysisEditor × splotRF-PlotInspector merge
The Data Display's property editor **merges two existing UIs** (locked direction):
- **Function + panel-feel from splotRF's `PlotInspectorView`:** a **live, docked, per-plot properties
  inspector** (not a modal dialog). Plot-level row (plot Type / Freq unit / table Font), an **Add Trace**
  action, a scrollable **trace-card list**, per-card add/remove, **immediate redraw on every edit**,
  color-swatch combos and Material-icon combos (secondary-axis arrow, trash). Every change
  re-renders the plot at once — the inspector is always-available, not an OK/Cancel modal. The marker
  shape picker is the one that is NOT a Material icon: its options are drawn from `MarkerGlyph`, the
  same outline table `TraceRenderer` draws a sample with, so the popup cannot offer a shape the plot
  will not draw. It opens as a grid (`IconSelectButton.PopupColumns`) because there are fourteen.
- **Visual language from circuitRF's `AnalysisEditorDialog` + body views:** circuitRF theme brushes
  (`SystemRegion`/`SystemChrome*`/`SystemBase*`, `CrfWarningBrush`), **opacity-tiered labels** (~0.6 field
  labels, ~0.55 secondary/preview text), **segmented `.active` toggle buttons** for mode-like choices
  (in place of plain combos where a 2–3-way toggle reads better), **rounded section/row borders** (the
  splotRF `traceCard` becomes a circuitRF rounded row), an **Advanced expander** for less-common controls,
  **live `≈` preview** under any field that takes an expression, compact dense spacing, IBM Plex, HIG.
- **Per-trace-kind card bodies (locked).** A trace card is to a plot what an analysis body is to the
  Analyses editor: the card's body is **swapped by trace kind**. A normal line/marker/table trace today;
  a **contour trace** (7.4) is just another card kind with its own body (metric @ constant other-metric,
  level set, Γ/Z). Build the inspector so trace-kind → card-body is the extension point — this is the
  AnalysisEditorDialog typed-body pattern applied to traces, and it is what makes 7.4 additive rather than
  a rewrite.
- **Net:** keep splotRF's *interaction model and trace-card density*; restyle it in circuitRF's *visual
  idiom* so it sits next to the Analyses editor as a sibling. The trace **data picker** inside each card is
  the DataSet/cube seam (becomes axis-role assignment in 7.2/7.3); 7.1 ports the inspector chrome with the
  picker still SNP/Touchstone-backed.
- **Surface = dual, like Analyses (locked).** The inspector content is **one reusable view** hosted in
  **both** (a) a **per-plot fly-out** on the plot container (splotRF's feel — the primary, always-at-hand
  affordance) **and** (b) the docked **Properties** tool, which shows the selected plot's inspector — exactly
  mirroring how the Analyses editor is available both docked and as its own window. Author the inspector as a
  self-contained `UserControl` + VM so neither host owns it; both just present it.

### 2.6 Architectural firewall (revised by RND-4, 2026-09-07)
`DataSet`/`DataCube`/`DataSetImporter` are RfCore (no Avalonia). Any contour/spline **math** is
framework-free and belongs in RfCore or `src/Engine`. The in-process `DataSet`/`DataCube` API remains
lockstep with splotRF (`src/Core/Data/CLAUDE.md` → "Change carefully").

**What changed:** the Data Display is no longer wholly UI. `brief-render-4-data-display.md` moved its
MODELS and its RENDERERS to `src/Render`, namespace `CircuitRF.Render.DataDisplay`, so `circuitrf
render` can draw a `.cdd` — see §2.9. Its VIEW MODELS, controls and undo stack stayed in `src/Ui` and
are still the only half that may name Avalonia.

### 2.9 Where the resolution lives (RND-4, 2026-09-07)

**The rule: a trace resolves the same way whether a window or a build machine asked.** A `.cdd` holds no
data — its traces name a source and every curve is re-derived on open — so a headless render that
resolved traces its own way would produce a plot that is *plausible* and different from the one on
screen, which nobody can see is wrong. So the resolution moved rather than being re-implemented.

**In `CircuitRF.Render.DataDisplay`** (`src/Render/DataDisplay/`):

| | was | why it had to come |
|---|---|---|
| `Models/*` (14 files) | `src/Ui/DataDisplay/Models` | `Plot`, `Trace`, `Axes`, `Marker`, `ContourData`, `DataDisplayConfig`, `TraceProperties`, `TraceLabeler`, `SummaryColumn*`, `AppSettings` — the whole document model |
| `Renderers/*` (8 files) | `src/Ui/DataDisplay/Renderers` | every pixel a plot draws |
| `CubeTraceSpecParser`, `SliceTokenParser`, `TraceExpression`, `VersusResolver`, `VersusSpec`, `DbFloor`, `DataSourceRef`, `ComplexStringHelper` | beside them | the spec grammar a trace is authored in |
| `TraceResolve` | `PlotInspectorViewModel` | spec → cube → points, including the versus X side and the network-parameter substitution |
| `ContourResolve` | `TraceRowViewModel.RebuildContour` | the fit, the grid, the levels, MXP/MXE and the marker hooks |
| `SummaryResolve` | `PlotInspectorViewModel.RebuildSummary` | every cell of a loadpull summary table |
| `PlotConfigLoader` | `DataDisplayViewModel.LoadPlotContainerConfigAsync` | a saved `PlotContainerConfig` → a live `Plot` |
| `DataSourceView` | `DataSourceEntryViewModel` | the virtual Z/Y cubes, and the SNP view a derived trace needs |
| `PlotComposer`, `PlotDocumentWriter`, `PlotCanvasGeometry`, `PlotLabelStrips` | `PlotExporter`, `PlotContainerViewModel` | the page layout and the three encoders |
| `DataDisplayJson` | `DataDisplayViewModel.JsonOpts` | without the enum converter every `PlotType` in a `.cdd` defaults — a Smith plot opens as a Rect one |

**Still in `src/Ui`, deliberately:** every view model, every control and converter, the undo stack,
`DataDisplayDocument` (a Dock document), `PlotExporter`'s file dialog and clipboard plumbing,
`PlotAccentColor` (it reads `Application.Current`'s resources — and no renderer ever called it), and
`AppSettingsViewModel`, which now wraps the `AppSettings` that came down.

**The seam a headless caller implements is `IPlotDataSources`** — resolve a reference to a path, and a
path to a `DataSet` or an `SNP`. `src/Ui` implements it over the library
(`LibraryDataSources`); `src/Cli` implements it over the files a caller named (`CddSources`).

**Two things that were view-model-only and had to move, both found by the per-kind gate rather than by
reading:** the virtual `Z`/`Y` cubes (materialized on first read of a source's `DataSet`, so a trace on
`SP1.Z` resolved to nothing without them) and the `NetworkView` SNP (built from a grouped run's S cube,
so every *derived* trace — Max Gain, µ, a stability circle — was dropped as the display opened without
it). Both are `DataSourceView` now. Each was a plot that drew, exported cleanly, and was missing a curve.

**Avalonia's `Rect` and `Point` became `PlotRect` and `PlotPoint`**, with Avalonia's exact semantics —
including `Union`'s empty-operand behaviour, which `Plot.Autoscale` depends on and which
`tests/Ui.Tests/Render/PlotGeometryParityTests.cs` holds. `TraceProperties`' colours became `SKColor`,
with the palette written out as explicit ARGB: Avalonia's `Transparent` is `#00FFFFFF` and Skia's is
`#00000000`, and `RenderTheme.ToSKColor` overrides the alpha with the trace's own opacity — so the same
stored choice would have rendered white on one and black on the other.

### 2.10 Links — a plot that follows a marker (DDL-1, 2026-11-24)

A pinned slice axis can take its index from a **link source** instead of a typed integer:
`Pout[@m1, :]` draws the row of `Pout` at whatever load marker m1 sits on. The code is
`src/Render/DataDisplay/Links/`; the decisions are below.

**The model.** A *source* (in DDL-1, a marker; display controls join it in DDL-5) resolves to a
`LinkValue`: one `LinkCoordinate` per axis its trace keeps — X, and the family axis when there is one —
each with the axis name, the index into the source cube's own axis, the value, the unit and the whole
axis; a `LinkPosition` (Γ, its reference impedance, snapped or free) when the marker is on a Smith
chart; a `LinkScalar` for a control. A *consumer* is a pinned `AxisSlice` whose `Link` holds the
source's id. A marker's coordinates come from the SAMPLE it sits on (`Trace.MarkerSampleOf`): the
nearest frequency index of a network trace, the position-resolved sample of a cube trace, the curve
index of a family. Nothing re-derives a sample by comparing doubles with `==`.

**A marker at another marker's frequency** (`Marker.FreqFrom`, saved only when set) is resolved in the same pass, by
`MarkerFollow.Apply`, before the trace links and again after them. It is one-way, and a marker the user moves stops
following. `LinkDocument.FollowedMarkers` lists what moved; it is kept apart from the returned traces because the
window must take only those markers into the undo checkpoint, not their plots (`src/Ui/RESOLVED.md`).

**Identity: links are by id, shown by name.** `Marker.Id` is saved (`MarkerConfig.Id`, always written;
a file without one gets fresh ids, since nothing could have linked to them). The copy constructor and
re-pointing a marker at another trace keep it; a paste makes a new marker and a fresh id. A link stores
the id (`AxisSliceConfig.Link`) and the name as last seen (`LinkName`), which is for a person reading
the file and for the note — resolution never matches on it. Renaming a marker keeps its links and the
spec text follows the new name. A deleted marker cannot hand its links to a later marker that happens
to reuse the name.

**Names are the document's.** New markers take the lowest `m<n>` free across every tab
(`DisplayWindowViewModel.GetNextMarkerIndex`); duplicates already in a file keep their names. A typed
`@m1` is bound to an id when the spec is committed (`LinkCommit`): the consumer's own tab first, then the
document. An unknown name is refused naming the markers there are; a name on two other tabs is refused
naming the tabs.

**The token.** `@name` is one more `SliceTokenParser` form, so `CubeTraceSpecParser` and
`TraceExpression` accept it identically. A label axis (`node`, `branch`, `i`, `j`, a category axis) cannot
be linked: "the nearest node" has no answer. A picker spec writes a linked pin back as `@name`; the
expression handed to a goal writes the resolved index, because a goal cannot follow a marker. An operand
of a multi-cube expression asks the trace's resolver through `LinkScope`; with no display behind it, it is
an error that says so, never a silent 0.

**Matching (overview D3) — same axis is an index, anything else is a value.**
1. A coordinate on an axis of the same name, length and values (the same run, or the same sweep written
   twice): its index, exactly.
2. Else a coordinate in the consumer axis's unit: the consumer's sample nearest that value. A value
   past the end takes the end sample and the trace's note says so ("m1 is 3.1 GHz; this axis ends at
   3 GHz"). **A unitless axis matches by value only an axis of the same name** — `gridPoint` 17 is not
   `pinStep` 17, and reading one as the other would draw a plausible, wrong curve.
3. Else, for a control's scalar, the same as 2.
4. Else unresolved: drawn at the stored index, with a note naming both sides ("m1 gives freq (Hz); this
   axis is gridPoint").

**Frozen.** A link whose source is not in the document draws at its stored `Index` — which is always the
last index it resolved to, since resolution writes it back — with `Trace.LinkFrozen` set and the note
"m1 is gone — showing gridPoint 17, where m1 last was". The `.cdd` keeps the link and the index, so it
reopens static until someone relinks it, and an older circuitRF that ignores `Link` draws the same frozen
picture.

**Order and cycles.** `LinkGraph` has one node per trace and an edge from a consumer to the trace its
source marker sits on; resolution runs in topological order, so a marker is read after its own trace
has followed whatever it follows. A cycle — including a marker whose own trace it pins — is refused at
commit with the chain named ("Pout pinned by m1 on Gt, pinned by m2 on Pout"). A file that already holds
one draws the cycle's members frozen, with that chain as the note.

**One resolution path.** `LinkResolve.Resolve(LinkDocument, IPlotDataSources)` runs once every plot
of every tab has loaded at its stored indices, and re-resolves each consumer through
`TraceResolve.ResolveCubeTrace`. The window calls it when a display opens and when a link is committed;
`circuitrf render` calls it over the plots it loaded (`cli.md` §13.7, which also covers
`--marker`). It also autoscales each followed plot, respecting its axis flags, so both frame the new case
the same way.

**In the window (DDL-2).** A linkable pin row has a link toggle in a column of its own (reserved, so
turning it on moves nothing). On, the index picker becomes a source picker (`LinkCatalog.For`): sources
that fit the axis, then the ones that do not with what they supply, then — greyed, the chain as tooltip
— the ones that would close a cycle. Under it the row reads `@m1 → 17 (Γ 0.48∠127°)`. A marker's
context menu has **Link plots ▸** (`LinkCatalog.TargetsFor`): every pin elsewhere in the display it fits
without a cycle, ticked when linked. The legend and axis label carry the link as part of the quantity:
`Pout @ m1 (gridPoint 17)`.

**Live follow is coalesced per frame, never per event.** Every source move — a drag, an arrow step, the
info box's frequency, an undo — asks the window for a follow; the first ask in a frame posts one, which
reads the latest position. A consumer that is slow by KIND (a contour; an off-grid loadpull read in
DDL-3) is left during a drag and resolved on release, and its card says "Updates on release". A follow
re-resolves, refreshes the cards' link rows and the labels, and redraws; it never rebuilds marker info
boxes.

**A dependent is derived and records nothing.** Making, changing or removing a link is the card edit
the display's edit recorder already turns into one undo step. A follow takes each consumer plot's new
saved form as its edit checkpoint BEFORE redrawing it, because the redraw itself is what reports a content
change. Deleting a marker freezes its dependents; undo restores the same object, id included, so they
are live again with nothing to choose.

**Dangling and mended.** A frozen pin shows a chip ("m1 is gone") with the picker prompting "Link to…",
and the card's note says where it is drawn. When a marker of that name exists again the chip offers
**Use the new m1** — one click, never automatic. The legend strikes the name through (U+0336 on each
character, so every place the label is drawn shows it without a renderer of its own). Deleting a plot or
trace that carried a source names its newly frozen dependents once in Messages ("Pout on Rect 1 no
longer follows m1; it shows gridPoint 17").

**A loadpull read at any load (DDL-3).** A marker on a loadpull's contours, or on its GammaLoad Smith trace, gives a
loadpull `LinkPosition`: the load in the loadpull's stored Γ basis (50 Ω), the file, group and frequency index it
was read against, and whether it is snapped to a measured load. A GammaLoad marker is snapped by default; its
context menu's **Snap to Point** unties it, after which it is dragged anywhere, draws the free-marker ring, and
Shift-drag puts it back on a MEASURED load (never on the line drawn between two). A trace on the same loadpull whose
`gridPoint` pin follows such a position reads (`LoadpullLinks.Read`):
- **snapped** → that node's index — the measured curve, exactly;
- **free, Nearest** → the nearest load's index, measured, with the card naming the load and its distance;
- **free, Interp** (the default) → `LoadpullSurface.GetPowerSweep` at the load, with the plot's compression and the
  source contour's kernel and smoothing. Y and the versus X map to surface metrics through `LoadpullFomDialect`; with
  no versus X the X is the sweep key `PavlDbm`, labelled "available input power". A quantity the surface cannot fit
  is refused by name on the card and that trace takes the nearest load.
The read mode and compression are the plot's own `TableReadMode` and `TableCompression` — the summary table's — and
the inspector shows them on any plot holding such a trace. The consumer also reads at the position's frequency
index unless its own frequency pin follows a link.

**A synthesised curve is drawn as a model.** It is dashed (`Trace.DrawnLineType`), its label reads `Pout @ m1
(interpolated, Γ 0.42∠151°)`, and the pin row says "→ interpolated" rather than an index. Outside the convex hull of the
measured loads (`LoadpullSurface.IsInsideMeasured` / `DistanceOutsideMeasured`) the card says it is extrapolated and
by how much. The replacement rides on `Trace.AfterResolve`, run at the end of every `TraceResolve` of that trace, so a
card edit or a re-run re-resolves the trace without dropping the model back to a stored index.

**Cost.** One surface per (DataSet, group) is cached (`LoadpullLinks.Surface`), so the first read at a frequency builds
the three RBF stacks and every later read only evaluates. Until they are built, a drag leaves the consumer as it was
and it updates on release (`LoadpullSurface.HasPowerSweepStacks`); after that it follows the drag. Measured figures are
in `src/Render/DataDisplay/RESOLVED.md`.

**Paste.** Every pasted marker takes a new id, and a link inside the pasted set that followed one of
them follows its copy (`LinkRemap.Renew`), so a pasted overview and detail pair drives itself; a link to
a marker outside the set keeps following the original. Pasted names are made unique across the whole
document.

**A case described by companion cubes (DDL-4).** Model data lists its bias points as an axis (`Y[point, freq, 2, 2]`)
with 1-D cubes over it saying where each point is (`vgs[point]`, `vds[point]`). When rules 1–3 find nothing for a
pinned axis, `LinkMatch` looks in the consumer's own file for real 1-D cubes whose only axis is that axis (its name
and grid), pairs each source coordinate with the companion of its name (case-insensitively), else with the one
companion left in its unit, and takes the case nearest the source's values with each dimension scaled by its
companion's span. The note always says which case it took and how far it was: "point 10 (vds 6.1 V, vgs -380 mV;
m1 at 6 V, -400 mV)". It is a nearest match by design: interpolating between bias points is a model question.

**Family and versus sources.** A marker on a family supplies X and the family axis (DDL-1). A marker on a versus
trace supplies the trace's own kept axis (`point`) and the X operand's value, named by the operand and in its cube's
unit. **A versus marker resolves in two dimensions** (`Trace.MarkersResolve2D` includes `IsVersus`): its X is another
cube's values, which repeat (a bias plane has every point at one Vds on one X), so a marker keyed by X alone could sit
only on the first of them. A versus marker saved as (X, 0) before this is put, on load, on the point the X-only rule
gave (`Trace.AdoptLegacyVersusMarkers`), so it reads what it read then. Versus markers are not re-anchored by X
value across new data either, for the same reason.

**A contour's frequency and an expression's frequency follow a source too.** They are fields, not slice axes:
`ContourData.FreqLink`/`FreqLinkName` (`ContourTraceConfig`, omitted when unlinked) and `Trace.ExpressionFreqLink`/
`ExpressionFreqLinkName` (`TraceConfig`). Each resolves by the same rules against its own frequency list — the
loadpull surface's leading axis (name and unit as the surface reports it), and the frequency axis the expression's
last evaluation pinned. A contour is slow by kind, so it refits on release; the contour card shows the note. In
`LinkGraph` they are slots with negative slice indices (`ContourFreqSlot`, `ExpressionFreqSlot`), so ordering,
cycles, freezing and the picker (`LinkCatalog.For`, `WouldCycle`) are the pinned axis's own. A toggle beside each
frequency picker swaps it for a source picker (`FreqLinkViewModel`), reading `@m1 → 2 GHz`.

**The selected trial (`@selected`).** The trial selection (`TrialSelection.Shared`, per source file) is a link
source with the reserved id and name `selected` (`LinkDocument.SelectionId`); `@selected` always means it, never a
marker. It resolves per consumer: the lowest trial selected in the consumer's OWN source, by value on its `trial`
axis. Several selected: "3 trials selected; showing trial 12, the lowest". None: the pin stays where it was, "No
trial is selected; showing trial 12, the last one selected" — not frozen, since the source is not gone. The window
hands the selection in through `LinkDocument.SelectedTrials` and follows on every selection change;
`circuitrf render` has no selection, so a pin following it draws where it was saved. The picker offers it on a
`trial` axis only. A marker on a scatter over trials still works through DDL-1; this covers a histogram, whose bars
are not samples.

**Display controls (DDL-5).** A control is an input placed on the canvas, and a link source of its own kind
(overview D6): `DisplayControl` in `src/Render/DataDisplay/Controls/`, persisted as `TabConfig.Controls` with a
`Kind` discriminator so later kinds are additive. It has an id (links name it), a name unique across the
document (`slider1`; markers and controls share one name space), a label, a frame in display logical units, a
size preset (S, M, L, or Custom once the gripper has been used), an optional accent and `Locked`. The
**slider** is either BOUND — a source, a cube and one of its axes, whose samples are its stops, so it supplies
exactly the coordinate a marker on that axis would (rule 1 for the same run) — or a RANGE of its own (start,
stop, step or a point count, a unit, linear or log), whose value it supplies as a scalar in base SI: a range in
MHz supplies Hz, and a consumer on a GHz axis takes the nearest sample (rule 3). Its value is always one of its
stops and is saved. A bound slider keeps the axis it last read (`BoundValues`, `BoundUnit`), so a source that
has gone keeps its range and value, and the inspector says so.

*Drawing.* `ControlRenderer` draws every control, for the canvas, Copy/Export and `render` alike, with no blur or
image filter (D7). Everything scales with the frame's short side, capped by the long side so a frame made tall
for its width does not grow text its track has no room for. The window's chrome — the selection outline, the
gripper, and a lock glyph on a locked selected control — is drawn by `DrawChrome` and never exported. **Label**
(`ShowLabel`, on by default) can be turned off: the label strip is given up and the track moves into it; a value
readout then sits between the end labels, or — where the widest value it can show would not fit there — in a slim
row above the track, decided from that widest value so it never moves during a drag.

*Operate and arrange.* The face (track and thumb) operates: a press jumps the thumb there and a drag slides it;
the frame (label strip and border) selects on a click and moves on a drag, with the rest of the selection;
Alt-drag moves from anywhere; the bottom-right gripper resizes and makes the size Custom. A selected control
steps with the arrow keys. Each gesture is one undo step recorded when it ends; links follow live while the
value is dragged, and slow consumers on release. **Lock Position** (the control's context menu, the plot
menu's checkbox style) keeps it from every move and resize — a group drag moves the others — while it still
operates (a locked frame drag slides the value). Several selected: ticked only when all are locked, and
choosing it then unlocks them all. It is saved, undoable and pasted with the control. A pasted control takes a
new id and, when its name is taken, the next free name.

*Editing a range in place.* A double-click on a range slider's start or end label opens a text box over it, in
the application's inline-edit manner: the end in the slider's own unit with only the number selected, Return or
leaving the box commits as one undo step, Escape reverts. A value in another unit of the same quantity is
converted (`0.8 GHz` into a MHz slider); another quantity, or an end equal to the other end, is dropped. A bound
slider's ends are its axis's samples and are not edited there. The editor sits on the label's own box
(`ControlRenderer.EndLabels`, which the drawing uses too).

*The card.* Controls, marker info boxes and — when **Card** is ticked in the plot inspector's Labels section, off
by default and saved as `PlotContainerConfig.Card` — whole plots sit on one panel style (`CardStyle`): a shade off
the background, a hairline border, rounded corners. One style in one place, so the three never drift apart.

**The knob, the button and the readout (DDL-6).** Every control takes the frame rules above (operate versus
arrange, S/M/L and the gripper, Lock Position).

*The knob* (`KnobControl`) shares the slider's two domains and value rules through their common base,
`SteppedControl`. Its face is a dial over a 270° sweep, open at the bottom — the first stop at lower left, the last
at lower right — with ticks outside it, an accent arc for the value run, an indicator line on the body and the
value under it. A drag turns it, up or right increasing (right is clockwise across the dial's top): upward one full sweep
per 200 px, sideways one sweep across the dial's outer diameter (so dragging across the knob sweeps its arc at any size),
a diagonal adding the two; a tenth of either rate with Ctrl
(or Cmd); pressing or releasing Ctrl mid-drag changes the rate from where the pointer is, without a jump. The
wheel over the dial steps it one stop a notch. On a BOUND knob a press on a tick sets that stop. A locked knob's
frame drag turns it, as its face does.

*The button* (`ButtonControl`) is `Toggle` (a click flips it; one undo step, saved) or `Momentary` (1 while
pressed; neither recorded nor saved — a gesture, not a setting). Its illumination colour is the control's accent,
picked from eight presets or any colour; its label sits under the face or on it. Dark, the face is the colour at
low saturation; lit, it is the colour with a soft glow past its edge and a tighter bloom at its heart. **Both
falloffs are graded vector discs, not gradient shaders**: Skia's SVG writer has no radial gradient — it leaves an
empty `<defs/>` and an unfilled circle, which every viewer paints black — so each falloff is concentric circles
whose alphas compose to it exactly (`ControlRenderer.GradedDisc`). They are plain vector in SVG and PDF and look
the same on the canvas. Its value is 0 or 1 with no unit; a pinned axis linked to it takes that as an INDEX
(`LinkScalar.IsIndex`, R-ddl6-6), so a button flips between the two cases of a two-element axis; on a longer
axis the note says only the first two are reachable.

*The readout* (`ReadoutControl`) is an indicator, not a source: it names a marker, a control or `selected`
(by id, as a link does) and shows its VALUE, one COORDINATE it supplies (`m1 · Vgs`), or a marker's READING. A
marker's value and reading are lines of its own info box (`Trace.BuildMarkerBoxLines`: the X line, and the last
line), so a readout says what the box says, unit and prefix included; a control's value is written as the control
writes it, and a button reads On or Off. What it shows is worked out at the end of `LinkResolve`
(`ReadoutResolve`), so the window, Copy/Export and `render` agree; it is not saved. Its digits fill the frame and
shrink to its width; the name line above them is optional.

*Display values in expressions.* An `@name` outside a slice is a scalar operand (R-ddl6-4): the source's value in
base SI — a control's value, a marker's X, the lowest trial selected — injected through
`Evaluator.InjectResolved` as a placeholder (`__l0`), never written into the text. **A button enters as a Bool**,
because the expression language takes only a Bool as a condition: `if(@button1, dB(SP1.S(2,1)), dB(SP1.S(1,1)))`,
`!@button1` and `&&` read it as the switch it is; arithmetic on it is written `if(@button1, 1, 0)`. The link graph
already counts these operands, so a cycle through one is refused. A source with no number (a free point on the
Smith chart, a readout) is an error on the trace that says so.

*Shown by a control.* A trace's card has an eye whose menu binds the trace to a control: shown while its value is
non-zero, or zero when inverted (`TraceConfig.ShownBy` holds the control's id, `ShownByInverted`). A hidden
trace still resolves, so showing it is instant; it is not drawn (nor its markers), and the legend keeps its row,
dimmed, with "(hidden)". A control that is gone leaves the trace shown. Resolved in `LinkResolve`, so `render`
draws the same set.

**Display variables (DDL-7, the seam).** `DisplayVariables` (`src/Render/DataDisplay/Links/`) is the one API over a
display's variables — its markers, its input controls (a readout shows a variable and is not one) and `selected`:
`List`, `Get` (by id, else by a name used once), `Set` (the `--marker` grammar: `2.4GHz`, a bare number in the
variable's own unit, or `#5`), and `Subscribe`. Each variable is reported with its value in base SI, its sample or
stop, and its text as the display writes it. A set applies the value with the code the canvas uses
(`Trace.PlaceMarkerAtSample`, `ControlLinkSource.SetFromText`) inside the host's `IDisplayVariableWriter`: headless
there is nothing around it; the window's (`DisplayWindowViewModel.Variables`) records a control through
`EditControlCommand` and a marker through the plot edit recorder an arrow step ends in — one undo step, a dirty mark,
and the links follow. `render --marker/--control` set through it, so there is no second write path. Subscribers are
told, after every link follow, of each variable whose value, sample or text moved, whoever moved it. A plugin session
would be handed this object, never the window (`plugins.md` §8).

**The example and the user page (DDL-8).** The shipped Loadpull example's `Linked Plots.cdd` exercises the series:
a free marker between the measured loads driving an interpolated detail and an At-marker table (Load); a marker on
the Pursuit run's optimum loads against frequency driving its contours' frequency (Frequency); and a locked panel of
a knob bound to frequency, a slider bound to the drive, a button showing the measured curves beside the
interpolated ones, and readouts (Panel). It reads the example's two benches and simulates nothing. It was authored
through the application's own load and save, so it ships in the form the application writes. The user page is
`docs/user/src/reference/linked-plots.md`; its figures are the example's display captured over a fresh run
(`DocDataDisplayFixtures.Linked`), in a results folder of their own because the docs' shared one already holds another
fixture's `Loadpull.npy`. Two defects the example surfaced are fixed: a synthesised drive-up compares as the drive
axis it stands for (`Trace.SynthesisXAxisOf`), so beside a measured read of the same loadpull it is not flagged
"dimension mismatch"; and a `harmonic` X is labelled a frequency only where the trace places orders at their
frequencies (`Trace.HarmonicXIsFrequency`) — a loadpull's `V[…, harmonic]` has no tone, and read "freq (GHz)" over 0…5.

**HB drive.** In the shipped power amplifier example's HB sweep, the node voltages, currents and every measurement
carry the same sweep axis (name, length, values, unitless), so a marker on Pout against Pin drives
`V[@m1, node, :]` by index (rule 1). Recorded in `src/Render/DataDisplay/RESOLVED.md`.

---

## 3. Sub-phases

Each sub-phase is independently shippable and gets its own detailed design + Sonnet briefs when we reach
it. Gates are concrete acceptance checks.

### 7.0 — Data path spine + per-run `.npy` (small, no display UI)
**Goal:** make simulation results reachable on disk in the canonical, addressable form the display will
consume.

> **SUPERSEDED (grouped-dataset layout), then FLATTENED (brief-results-storage-and-data-display.md).**
> 7.0 originally wrote **one `.npy` per analysis** (`results/<schematicKey>/<analysisName>.npy`). That
> was superseded by one grouped `run.npy` per run — but it shipped as
> `results/<schematicKey>/run.npy` (a per-schematic SUBDIRECTORY), diverging from this document's own
> stated intent. The current, corrected model writes **flat**: `results/<schematicKey>.npy` — one file,
> directly in the shared `results/` directory alongside every other schematic's results and any
> user-named baseline (R-res-2), containing every analysis as a group plus a `measurements` group,
> addressed `Analysis.Cube`. The per-schematic-directory `.source` collision marker is **gone, not
> rehomed** (R-res-0a) — `<schematicKey>` already disambiguates `cell` from `cell.view`. See
> **`results-dataset-layout.md`** for the current spec; the `<schematicKey>` derivation and
> scratch-results rules below are unchanged.

**`<schematicKey>` rule (LOCKED):**
- `<schematicKey>` = the **cell name**, or `<Cell>.<View>` **only when the schematic view stem differs
  from the cell name** (a pure function of the schematic's own identity → stable as sibling views are
  added). Derive from the active `SchematicDocument.FilePath` matching `…/<Cell>/schematic/<View>.csch`
  (cell = folder above `schematic/`, view = file stem). For a **loose** schematic not under a
  `…/<Cell>/schematic/` layout, `<schematicKey>` = the file stem.
- **Collision handling = detect-and-warn (Option A):** if a `results/<schematicKey>/` directory is
  already owned by a *different* cell path (two same-named cells from different libraries), do **not**
  silently rename/suffix — surface a `Message` telling the user to rename one cell. Keeps names pristine
  and stable so saved `.cdd` references never break.
- **Scratch / no-workspace:** no workspace `results/` exists → write to the per-session recovery working
  dir: `<recovery-session>/results/<TabTitle>/run.npy`, discarded on clean exit. On materialization, later
  runs write to the real workspace `results/`.
**Deliverables:** on a successful run, assemble the run's analyses into one grouped DataSet and
write/overwrite `results/<schematicKey>.npy` via `DataSetExporter`, deleting only that one file first
(never a wildcard clear of the shared `results/` directory, R-res-0). Confirm the `export → import`
round-trip holds (flat and grouped) for every analysis type.
**Gate:** run a schematic with ≥1 analysis → `results/<schematicKey>.npy` appears/updates;
`DataSetImporter` reconstructs an equivalent grouped DataSet; running one schematic never touches any
other schematic's results file or a user-named baseline sitting in the same directory.
**Note:** no display UI in 7.0 — this is the data-path spine only.

### 7.1 — Data Display document shell (the splotRF port)
Port splotRF's Data Display into circuitRF as a tear-off Dock **document**. **Porting substrate (confirmed
— the port is low-risk):** both apps are on **Avalonia 12.0.3** (circuitRF csproj: "match splotRF versions"
— no 11→12 migration); **Material.Icons.Avalonia 3.0.2** is already referenced (splotRF's inspector icons
port as-is); **Dock.Avalonia 12** tear-off is already wired (`DefaultHostWindowLocator`/`HostWindow`);
`CircuitRfDockFactory.OpenDocument(Document)` adds any document to the center DocumentDock; a document's
view resolves via an explicit `<DataTemplate DataType=...>` in `App.axaml` (as `SchematicDocument` →
`SchematicView`); `StubKind.DataDisplay` is already reserved. The port is: copy splotRF files → rename
namespace `splotRF` → `CircuitRF.Ui.DataDisplay` (views under `CircuitRF.Ui.Views.DataDisplay`) → retarget
fonts (DejaVu → IBM Plex) + colors (RenderTheme → circuitRF ColorTheme) → integrate as a Dock document →
swap data source (7.2). Firewall: it is all UI (`src/Ui`), may use Avalonia/Skia.

**This is large — build in steps, brief one at a time:**

#### 7.1a — Dock document shell + empty canvas (de-risk the integration first)
New `DataDisplayDocument : Document` (clone `SymbolEditorDocument`'s `FilePath?`/`IsScratch`/`IsDirty`/
`Materialize` surface) wrapping a new `DataDisplayViewModel`; a **New Data Display** command in
`WorkspaceViewModel` (next to New Schematic/New Symbol) that constructs it and calls
`_factory.OpenDocument`; a placeholder `DataDisplayView` (empty canvas, "add a plot" affordance); the
`App.axaml` DataTemplate mapping; track open displays for save/close participation. No plots/renderers yet.
**Gate:** New Data Display opens a tab, tears off into its own window, re-docks, closes cleanly.

#### 7.1b — Plot model + renderers (Rect first), Touchstone-sourced, fonts→Plex
Port `Plot`/`Trace`/`Axes`/`Marker`/`Misc` + renderers (`PlotRenderer`/`AxesRenderer`/`TableRenderer`/
trace+marker renderers/`RenderTheme`/`SkiaFonts`) and a `PlotControl`. Render ONE Rect plot from a loaded
Touchstone/`.npy` onto the canvas. Retarget `SkiaFonts` to IBM Plex and `RenderTheme` to circuitRF colors.
(This is the heaviest step.) **Gate:** a Rect S21(dB) trace from a file renders correctly in a plot.

#### 7.1c — Port the splotRF Data Display engine into the document (P1: faithful-first)
**Strategy (locked — P1).** splotRF's canvas/container/`PlotControl`/inspector are one tightly-coupled
engine: the container (`PlotContainerViewModel`) *owns* its `PlotInspectorViewModel`; the full `PlotControl`
bundles pan/zoom + markers + the inspector flyout; the container view subscribes to all of it; pan/zoom
lives up in `DataDisplayViewModel`; move/resize push undo commands; and the container geometry carries
subtle complex-plot viewport / label-strip math (`TopLabelExtraLogical`/`BottomLabelExtraLogical` mirror
the renderer formulas). Stripping it to a skeleton would re-derive that math and invite bugs, so port it
**as intact as possible, splotRF-styled** — get a working multi-plot / multi-tab canvas first, *then*
restyle the inspector (7.1d). **Markers and `.cdd` persistence are the only deferrals** (markers → 7.1d;
persistence → 7.1e). Build in compile-and-run-gated slices:
- **7.1c-1 — VM layer.** Port the view-model stack → namespace `CircuitRF.Ui.DataDisplay.ViewModels`:
  `PlotViewModel`, `PlotContainerViewModel`, `DataDisplayViewModel` (the canvas VM — distinct from the
  7.1a *document* VM), `TabViewModel`, `DisplayWindowViewModel`, `PlotInspectorViewModel`,
  `TraceRowViewModel`, `SnpLibraryViewModel`, `LabelStripViewModel`, the item VMs
  (`ColorItem`/`MarkerTypeItem`/`YAxisItem`/`TraceDataItem`/combo-item/`ComplexStringHelper`), plus
  `UndoRedo` and `AppSettings(ViewModel)`. Keep SNP-backed data (DataSet seam is 7.2). Marker-VM members
  may be ported but left unwired until 7.1d. **Gate:** builds green; design-instance/smoke coverage where
  practical.
- **7.1c-2 — the interactive control + its flyout views.** Grow the 7.1b render-only `PlotControl` into
  splotRF's interactive control (pan, right-drag secondary pan, scroll-zoom, context menu,
  double-tap-to-inspect). **Its flyout views travel with it** (the flyouts host them, so they're needed to
  compile): port `PlotInspectorView` (splotRF-styled — restyle is 7.1d), `AxesLimitsView`, `AxesLabelsFlyout`
  + their converters; also `AxisLabelControl` + `DragSelectOverlay`. **Fix the `canvas.Clear()` from 7.1b**
  — adopt splotRF's no-Clear discipline (the Skia lease is the shared scene canvas; clearing wipes sibling
  plots). **Marker views ride along (compile deps):** `PlotControl`'s context-menu / double-tap hard-reference
  `MarkerEditorView` + `MarkerInfoBoxView.PopulateMarkerMenu` (and `PlotExporter` for Export/Copy), so those
  port here too. Marker *code* ships in this slice; the marker **runtime wiring** (container providers + the
  canvas info-box overlay) completes in 7.1c-3, and splotRF's null-guards keep the single-plot harness safe.
  Verify on a temporary single-`PlotControl` harness (extend the 7.1b one; `EnablePanning=True`, wire
  `DoubleTapped`→`HandleDoubleTapAt`). **Gate:** one plot pans/zooms;
  double-click opens the (splotRF-styled) inspector flyout and edits redraw live; multiple stacked plots
  composite without wiping each other.
- **7.1c-3 — the canvas + containers, wired into the document (replace the harness).** Split into two:
  - **7.1c-3a — the real canvas + containers + provider wiring (single tab).** Port the splotRF per-tab
    canvas (`DataDisplayView` → **rename `PlotCanvasView`** to avoid colliding with circuitRF's document-level
    `DataDisplayView`) + its interaction code-behind (middle-pan / drag-select / scroll-zoom / background-
    deselect) + `PlotContainerView` (move/resize/select code-behind + label strips). **Reconcile the VM:**
    `DataDisplayDocumentViewModel` **owns** a ported `DisplayWindowViewModel` (`Window`) — wrap, don't merge;
    expose `IsDirty`; remove the 7.1b demo harness. The document view hosts the **active tab's** `PlotCanvasView`
    (no tab strip yet). **Wire the container providers** (`NextMarkerIndexProvider`/`FindMarkerInfoBoxVmProvider`/
    `ContainerProvider`/`SelectedMarkersProvider`) to each `PlotControl` so markers + the canvas info-box overlay
    come alive. **Gate:** add/move/resize/select/delete plots of each type (Rect/Smith/Polar/Table) on one canvas;
    pan/zoom/drag-select; markers add/move/show info boxes; the (splotRF-styled) inspector flyout edits live.
  - **7.1c-3b — chrome: tabs + toolbar + library + Load Touchstone + docked inspector.** Port `TabHeaderView`
    + a `TabControl` (tabs → `PlotCanvasView`); an **in-document toolbar** (Add Plot / New Tab / Zoom / Fit /
    Undo-Redo — splotRF's View menu re-homed as a toolbar like the Schematic toolbar; the splotRF app menu is
    dropped, circuitRF's workspace owns it) + the document view's `KeyBindings`; the `SnpLibraryView` panel and
    **re-enable `OpenFileCommand` (Load Touchstone)** (the file dialog stubbed in 7.1c-1) so plots can be authored
    from files; and the splotRF docked inspector panel (right column, faithful — §2.8 Properties-dock unification
    is 7.1d). Save/Open Display (`.cdd`) stays 7.1e. **Gate:** multiple tabs; load a `.sNp` and author plots from
    it across tabs; toolbar + shortcuts work; behavior matches splotRF.

#### 7.1d — Restyle the inspector to the §2.8 merge (+ dual surface, marker polish)
Most of the **marker system** lands in 7.1c (code in `PlotControl`/7.1c-2; overlay + provider wiring in
7.1c-3). 7.1d is the circuitRF **visual restyle** of the inspector + the **dual surface**. Idiom reference
(grounded): `Views/Dialogs/AnalysisEditorDialog.axaml` + `Views/Analyses/SpBodyView.axaml` — segmented
`Button.seg-btn`/`.active` toggles, opacity-tiered labels (≈0.6 field / ≈0.55 preview), `SystemChromeLowColor`
rounded rows (`CornerRadius=4`) inside `SystemRegionColor` body cards (`CornerRadius=6`), live `≈`-style
preview text, `CrfWarningBrush` for errors, FontSize 10/11/12 tiers, inherit the app/dialog default font (same
as the AnalysisEditor — don't hardcode a divergent family). Sliced:
- **7.1d-1 — restyle `PlotInspectorView` (owner visual spec).** Apply the idiom to the flyout inspector.
  **Owner-specified layout:** plot type becomes a **centered segmented glyph-button header row** (Rect/Smith/
  Polar/Table, `.active` highlights the current type — needs `IsRect/Smith/PolarPlot` flags + `SetPlotType…`
  commands); the freq combo moves to a second row with the **`+ Trace` button on the left**. **Denser cards:**
  compact (smaller-font) combos; **MatrixType** → lettered S/Y/Z boxes; **LineType** → drawn line-sample
  glyphs; **MarkerType** → small shape glyphs; **Line/Symbol** enables → equal-size glyph **toggle buttons**
  (fixes the checkbox text-width misalignment). Data picker stays SNP/Touchstone (DataSet seam is 7.2). Trace
  body structured as a per-kind region (the extension point that makes 7.4 contour cards additive). **Gate:**
  the flyout reads as an AnalysisEditor sibling; every edit still redraws live; all plot types + trace controls
  work.
- ~~**7.1d-2 — dual surface (Properties dock).**~~ **COMPLETE.** `PlotInspectorView` hosted in Properties
  dock as a fourth context (`IsDataDisplayActive` / `PlotInspectorVm` on `PropertiesTool`);
  `RouteDataDisplayProperties` in `WorkspaceViewModel` subscribes to `DisplayWindowViewModel.ActiveInspector`
  on activation; tree-selection guard preserves plot inspector when clicking tree nodes. Build 0W/0E; 1206
  tests pass.
- **7.1d-3 — marker polish.** ✅ Restyle `MarkerEditorView` to the idiom; tidy marker undo edge-cases. **Gate:**
  markers add/move/edit/read correctly; the editor matches the inspector idiom.
  **Phase 7.1d-3 — COMPLETE.** Marker editor restyled to the inspector idiom (7.1d-3a) + stale-marker guard
  added to `MarkerEditorViewModel` (7.1d-3b): `MarkerIsLive` check guards all nine model-mutating paths
  (`OnNameChanged`, `OnMatrixFormatChanged`, `OnStyleChanged`, `OnDigitsChanged`, `OnUseNormalizedChanged`,
  `OnFormatStringChanged`, `OnIsMultiChanged`, `OnIsDeltaChanged`, `CommitFrequency`); edits no-op when the
  marker has been removed via undo, and resume correctly after redo restores the same instance. Undo coverage
  intentionally left as-is per owner's MINIMAL decision. Build 0W/0E.

#### 7.1e — `.cdd` layout persistence
Port `DataDisplayConfig` → the `.cdd` model (System.Text.Json, `[JsonStringEnumConverter]`, nullable/
defaulted fields, `format_version` reject-on-mismatch — mirror `project-file-formats.md`). Save/Open the
authored display; wire document dirty/save into the existing Save/close-prompt machinery; register `.cdd`.
**Gate:** author a display, save `.cdd`, reload faithfully (tabs/plots/traces/markers/axes/sources);
tear-off window placement round-trips.

**Open Q (7.1d):** inspector surface (see §2.8). **Open Q (7.1e):** `.cdd` registration in
`project-file-formats.md` / workspace `.cws`.

### 7.2 — DataSet as the trace data source (1-D parity)
**Goal:** retarget the trace data binding from SNP-only to the unified DataSet source library; reach
splotRF parity for the common cases driven by circuitRF runs and `.npy`/Touchstone files.
**Deliverables:** the data-source library (§2.2); trace bound to `(source, cube, slice, transform)`; the
trace picker for ≤2-D cubes (S(i,j) vs freq, HB spectra, etc.); Smith/Polar/Rect/Table + markers working
off cubes; Touchstone overlay via `FromSnp`.
**Gate:** plot S21 in dB from a run's `.npy` and from a Touchstone file in the same Rect plot; Smith S11;
a table; markers read correctly. Matches splotRF behavior for the `{freq,i,j}` case.

**Design (RESOLVED — dual-source + per-port reference impedance).**
- **Dual-source `Trace` (owner-approved).** A `Trace` is backed by either (a) an **SNP** (Touchstone — the
  existing full S-parameter machinery: S→Y/Z, Z0 renorm, stability circles, Mu/MuPrime/MaxGain, marker
  impedance) **or** (b) a **DataSet cube** bound as `(source, cube, slice, transform)`. The data-source
  library (§2.2) decides which per file. The cube path serves HB V/I spectra + measurement traces (1-D after
  slice; no S-param-specific ops — meaningless for a node voltage) **and** S-cube traces.
- **Trace identity is stored as components** `(source · analysis · cube/quantity · slice · transform)` (§2.3)
  regardless of which compute path runs. S-param-only controls (S/Y/Z, Z0, derived/stability) stay gated to the
  S-cube trace kind — aligns with §2.8 per-trace-kind card bodies.
- **Per-port reference impedance — the honest single-cube model.** A simulator may produce S referenced to
  **per-port, possibly complex** terminations (non-uniform normalization). Touchstone (v1.1) is always uniform.
  Today the `S{freq,i,j}` cube carries **no** Z0 (`DataSetBuilder.ToSnp` fabricates 50 Ω). **Decision:** store
  `S` **once** in its native normalization **plus a `Z0` complex cube** `{port}` (1-based, length = nPorts;
  per-port complex reference impedance) — the single source of truth. **Reject** shipping a second `S_50`
  cube (redundant + lossy-in-the-wrong-direction; renorm is invertible given Z0). Touchstone → a `Z0{port}`
  cube with all entries equal. *"Renormalized to uniform 50 Ω"* is a **render-time transform**
  (`RFNetwork.SToS(mat, z0Old[], 50)`), not a stored cube — it becomes a trace transform option.
- **The math is already per-port-ready (not a gap).** `RFNetwork.SToS`/`SToZ`/`SToY`/`Convert` all have
  `Complex[]` per-port overloads (general Kurokawa power-wave renorm, per-port complex source AND target);
  stability already (correctly) renormalizes to a **uniform real** reference internally before computing
  μ/circles/MaxGain. So non-uniform/complex Z0 is **only** (1) a carrier gap (the `Z0{port}` cube) and (2) a
  plumbing choice — NOT new RF math. A cube-S-trace computes Z0-dependent ops via the per-matrix per-port
  overloads directly (element renorm, S→Y/Z, marker impedance); stability = renorm-per-port→uniform-real,
  then the existing stability formulas. `SNP` stays uniform-only by design (so the uniform case can still
  reuse the SNP path; only non-uniform sources bypass it).
- **Always-on indicator + Messages warning (owner-requested safety).** Because S(i,j) IS Z0-dependent (the
  stored matrix is referenced to the port impedances), a **subtle per-trace badge** appears on **any**
  scattering (S-type) trace whose source `Z0{port}` is **non-uniform across ports OR complex** (uniform-complex
  counts — it is also a "this isn't 50 Ω real" footgun; owner-confirmed). The actual per-port Z0 values are
  surfaced on hover / in the inspector trace card, and the marker impedance line reflects them. A **one-time
  `Message`** ("Detected non-uniform reference impedance…") fires when such a source is loaded/plotted. Goal:
  prevent the VendorA-style failure mode where a user forgets the reference and mis-reads Z0-dependent results.
- **Sequencing.** The `Z0{port}` carrier + the indicator + the Messages warning go in **from the start** (cheap;
  makes the data honest and protects the user immediately). The uniform case keeps working through the existing
  SNP path. Wiring the cube-S-trace to compute Z0-dependent ops via the per-port `RFNetwork` overloads (full
  non-uniform correctness) is an **additive follow-on** so it doesn't bloat the core source-library/picker work.
- **Producer status (VERIFIED — live latent bug, single-site fix).** `SParameterEngine.Run` **already computes
  per-port complex Z0 correctly** — each Term/Port carries its own (complex-capable) `Z`, collected into
  `z0PerPort`, and the S-matrix is built against it via `RFNetwork.YToS(yMat, z0PerPort)`. **But `Run` then
  discards it:** it collapses the reference to **port 1's** Z0 (`refZ0 = z0PerPort[0]`), stuffs it into a uniform
  `SNP`, and `FromSnp` stores no Z0 cube. So a user who sets non-uniform/complex Term `Z` **today** gets correct
  S values but a silently mis-recorded reference (port-1 Z0, then 50 Ω after any round-trip) — the exact footgun
  the indicator targets, currently *created* by circuitRF. **Fix is small + single-site:** `SParameterEngine.Run`
  emits a `Z0{port}` cube from the `z0PerPort` it already holds (build the DataSet directly, or via a new
  `DataSetBuilder` overload that writes S + Z0). The non-uniform path is **testable now** (set per-port Term `Z`),
  so the indicator + warning have a live trigger. **Fold this producer fix into the 7.2 carrier brief** — it is the
  same `Z0{port}` cube and also fixes a real correctness bug. (S-param is not swept via `ParametricSweepEngine`
  today — single producer; if added later, `StackSweepAxis` makes it `Z0{sweep,port}` cleanly.) The consumer reads
  `Z0{port}` when present and degrades to uniform (single value, else 50 Ω) when absent (e.g. Touchstone via
  `FromSnp`, which writes a uniform `Z0` cube).
- **Lockstep.** The `Z0{port}` cube is a **flagged DataSet-API addition** (splotRF must read it too) — recorded
  in `src/Core/Data/CLAUDE.md` → "Change carefully". On-disk `.npy` round-trips it for free (alpha = break
  format freely; upgrade exporter+importer+splotRF together).
- **`Z0` under parametric sweep — two distinct cases (do not conflate).** `StackSweepAxis` prepends the sweep
  axis to **every** cube, so a swept S-param run yields `S{…sweep…,freq,i,j}` **and** `Z0{…sweep…,port}`.
  (1) *Z0 as a consequence of an unrelated sweep* (e.g. 2 bias points — Z0 didn't actually change): handled by
  the **carrier**, not a dialog — the dual-source S-trace pins its sweep indices to locate its `S` slice and
  applies the **same pins** to `Z0` to recover the `{port}` vector for `ClassifyZ0`/renorm/indicator. We keep
  the generic stack (**option A: stack then slice-with-pins**) rather than special-casing `Z0` out, because Z0
  *can* legitimately vary per point (a swept Term `Z`); the redundancy is trivial. `Z0`'s canonical shape is
  `{port}`; consumers locate the `port` axis **by name** (not position) and operate on a single sweep point.
  (2) *Z0 as an intentional sweep variable* (sweep a port `Z`, plot `S11 vs Z0`): Z0 becomes an X-axis or a
  **family** — handled generically by **7.3 axis-role assignment** (Z0 is just another named axis by then), no
  special work. (Shape contract lands in the 7.2a carrier brief; no swept-S test until an S-param sweep
  producer exists — see below.)
- **Brief plan (multiple small briefs):** (a) data-source library `file→DataSet` (+ `Z0{port}` carrier read +
  uniform-vs-non-uniform detection); (b) `Trace` dual-source + identity components; (c) trace picker for ≤2-D
  cubes; (d) minimal-label policy §2.7; (e) indicator + Messages warning; (f) follow-on: per-port Z0-dependent
  compute on cube-S-traces.

### 7.3 — Multi-dimensional sweep trace dialog  ✅ COMPLETE
**Goal:** author traces from cubes with >2 axes via **axis-role assignment**, matching the Analyses-
Properties UX style.

> **COMPLETE.** Axis-role assignment (X / pinned / family) ships as the one generic mechanism; a family
> is ONE trace object rendering N curves (roles, the `~` shorthand, auto-recognition, rendering) per
> `family-curves.md`. The `~`/`:`/index slice grammar, `CubeTraceSpecParser`, `SliceTokenParser`, and the
> All/`a..b` range tokens are in place (`brief-trace-sweep-conformance`); the harmonic stem-plot X-axis
> case is wired. Family guardrail = `Trace.MaxFamilyCurves` (101) with a clamp + one Message past it.
**Deliverables:** trace dialog assigns each cube axis a role — **X** (kept), **pinned** (single index,
value picker against the axis), or **family** (iterate → render one curve per index); value cube +
transform choose the Y. Maps 1:1 onto `DataCube.Slice` (int pins, `Range` keeps).
**A family is ONE trace object that renders N curves** — one entry in the trace list, one style
definition (with an automatic color/style progression across the family so curves are distinguishable),
one delete. The user edits a single trace and changes an axis's role; the rendered curve count follows
the data. Do **not** materialize N trace objects. Family guardrails for performance (cap / "every Nth" /
warning — see §4).
**Gate:** from an HB sweep cube (e.g. `V {node,harmonic,Pin}`), plot |V(node,1)| vs Pin; switch X to
harmonic and make Pin a family; confirm trace count + responsiveness within the guardrail.
**Open Q:** exact family guardrail policy (default cap, behavior past it).
**Motivating cases (axis-role assignment is the one generic mechanism for all of these):**
- **DC curve tracer (coming):** sweep Vgs × Vds → a FET `Id` family — Vds = X, Vgs = family (one trace, N
  curves). Classic two-axis sweep; the canonical reason families must be first-class.
- **Swept S-param `Z0` (case 2 from §7.2):** an intentionally-swept port `Z` is just another named axis →
  assign it X or family like any other. No `Z0`-specific UI.
- **`Z0` as a sweep *consequence* (case 1 from §7.2) is NOT a 7.3 concern** — it's resolved by the carrier's
  slice-with-pins; the user never assigns `Z0` a role in that case.
**Producer note (forward-looking, not 7.3 UI work):** `ParametricSweepEngine.RunInner` currently dispatches
only HB + nested sweeps. **DC and S-param need inner-analysis dispatch added** to be sweepable (DC for the
curve-tracer family; S-param for swept-Z0 / bias-swept S). That engine work is separate from the 7.3 dialog and
gated when those sweeps are actually wired.

### 7.4 — Loadpull contours + surface modeling (Γ-plane + Z-plane)  → DETAILED IN `loadpull-contours.md`
**Goal:** first-class contour plotting with full user control, form *"Metric at constant value of a
different metric"*, on a smooth 2-D surface model of the scattered loadpull field (which also synthesizes
power drive-ups at load points **off** the data grid).

> **DESIGN UNBLOCKED — full design in `docs/design/loadpull-contours.md`.** The reference materials are in
> hand (Hart ARFTG-2006 paper + `SPLData.py` + `.spl`/`.lpcwave` test data, in `loadpull-contours-refs/`).
> The method is RBF 2-D interpolation over scattered Γ (multiquadric in the reference; the shipped contour
> default is thin-plate, `ContourDefaults.Kernel`), with per-grid-point compression
> preprocessing and a stack-of-surfaces for off-grid drive-up synthesis. Contour **iso-line tracing is ours
> to build** (marching squares; not in the Python, which used matplotlib). See the note for the algorithm,
> the scipy.Rbf scope, and the sub-gate detail.

**Locked decisions (see `loadpull-contours.md` §1):**
- **Surface storage = derived; cube stays honest (Option A).** The cube stores only the measured/simulated
  field; a first-class headless **`LoadpullSurface`** model owns the RBF fit + iso-extraction + off-grid
  synthesis, cached **in-memory** keyed by all fit params. No surface serialization (no format to version).
  A disposable cross-session sidecar cache is a **documented future option**, not built in 7.4.
- **Ingest first.** `.spl`/`.lpcwave` readers come **before** the contour engine — they normalize measured
  loadpull into the **same** DataSet shape the loadpull engine emits, so the Data Display treats measured and
  simulated identically, and 7.4a–c validate against real data.
- **Custom allocation-free dense LDLᵀ/Cholesky solver** for the RBF (dense kernel; sparse solvers are the
  wrong tool). Fast at both N≈20 (zero ceremony) and N≈200 (cache-resident); performance is a benchmarked
  gate. Math is framework-free in RfCore (firewall).

**Sub-gates (detail in `loadpull-contours.md` §3):**
- **7.4f — `.spl`/`.lpcwave` ingest** (FIRST): readers → loadpull DataSet shape; canonical FOM-name
  normalization; wire into the data-source library.
- **7.4a — RBF + interp1d math core** (RfCore): multiquadric `RfBfRbf2D` matching scipy numerically +
  allocation-free LDLᵀ solve; correctness + performance gates.
- **7.4b — `LoadpullSurface` model**: compression preprocessing, metric-@-constant-other-metric surfaces,
  MXP/MXE auto-view-box, lazy cache.
- **7.4c — off-grid power-sweep synthesis** (the surface stack): held-out grid-point gate.
- **7.4d — contour iso-line renderer** (Skia + headless marching squares): Γ-disk / Z-plane clip + labels.
- **7.4e — contour trace card** (inspector extension, §2.8) + `.s1p` overlay.

**Gate (overall):** reproduce a known contour set from a loadpull run (owner-verifiable against the Python
reference); off-grid driveup synthesis matches the reference within tolerance.
**Action:** start 7.4f — request 1–2 `.spl`/`.lpcwave` test files copied into `circuitRF/testdata/` for the
reader's regression tests.

### 7.5 — Data Display templates
A saved display reused as a starting point with re-pointed data sources: the `.cddt`
(`DataDisplayTemplate.MakeTemplate` points every trace at the selected source). File ▸ New ▸ Data Display
from Template opens one as a new display. **File ▸ Insert Data Display Template** (discussion #52) adds a
template's tabs to the active display instead — `DisplayWindowViewModel.InsertTemplateAsync`. Each template
tab becomes a NEW tab, filled through the paste path (`PasteFromConfigAsync`, offset 0), so marker and
control names the document already has are renamed and every id is new. Tabs rather than plots into the
current tab, because a template's plots are laid out for a page of their own: dropped into an occupied tab
they would land on top of the plots already there, and the tab's own zoom and view would not be the
template's. The tabs are one step on the window's tab undo stack.

**Paste with Display Source** (Ctrl/Cmd+Shift+V, and the empty canvas's context menu) is the clipboard
paste with `DataDisplayViewModel.BindToDisplaySource` applied to every pasted plot. That is the step the
Plot Inspector's Use display source takes, so a pasted plot reads this display's selected source.

---

## 4. Cross-cutting concerns

- **Performance / responsiveness (locked requirement).** Family-sweep expansion is capped (policy TBD,
  7.3); contour fitting is cached on the surface model and recomputed only on input change (7.4); redraw
  stays incremental. Avoid per-frame full rebuilds (same discipline as the schematic renderer's 10k
  budget). Large cubes: decimate for display, full data for export/markers. Prefer plotting from the
  in-memory DataSet when the file write is the bottleneck (later optimization, §2.2).
- **HIG.** Most of this phase is user-facing chrome; follow `ui-design.md` / platform HIG closely
  (dialogs, spacing, keyboard, focus). The trace and contour dialogs match the **Analyses Properties**
  pattern (list + typed body + clean property rows + live preview).
- **Fonts.** circuitRF uses **IBM Plex**; splotRF ships DejaVu. The port retargets `SkiaFonts` and any
  hard-coded font asset URIs.
- **Firewall.** UI in `src/Ui`; contour/spline math headless in RfCore/Engine; DataSet API lockstep with
  splotRF (§2.6).
- **Alpha file-format freedom.** Both the per-run `.npy` and the `.cdd` layout file are alpha-unstable:
  break freely, upgrade writer+reader together, no migration (`src/Core/Data/CLAUDE.md`).
- **Use "VendorA tool" if referring to 3rd party tool is nessesary.

---

## 5. Open questions to resolve (by sub-phase)

- **7.0:** RESOLVED, then **SUPERSEDED** by the grouped-dataset layout (`results-dataset-layout.md`),
  then **FLATTENED** (brief-results-storage-and-data-display.md): one grouped **`results/<schematicKey>.npy`**
  per run (group per analysis + `measurements` group, `Analysis.Cube` addressing), flat in the shared
  `results/` directory — not the per-schematic-directory `results/<schematicKey>/run.npy` that had
  shipped. `<schematicKey>` derivation and scratch → recovery-session results dir are unchanged; the
  detect-and-warn collision check (Option A) is dropped, not rehomed (R-res-0a).
- **7.1:** RESOLVED — re-sliced into 7.1a–7.1e (§3). **Port strategy = P1 (faithful-first):** port the
  coupled engine splotRF-styled (7.1c, sliced VM→controls→views), then restyle the inspector + add markers
  (7.1d). Inspector surface = dual (per-plot fly-out + Properties dock, §2.8); per-trace-kind card bodies;
  Material.Icons.Avalonia reused. Remaining: `.cdd` registration in `project-file-formats.md` / `.cws`
  (7.1e detail).
- **7.2:** RESOLVED — **dual-source `Trace`** (SNP-backed Touchstone keeps full S-param machinery; DataSet-cube
  binding `(source,cube,slice,transform)` for HB/measurements + S-cubes). Per-port (possibly complex) reference
  impedance carried as a **`Z0{port}` complex cube** (single honest `S` + `Z0`; reject `S_50`/`S`); 50 Ω renorm
  is a render-time transform. `RFNetwork` per-port overloads already exist — no new RF math. Always-on indicator
  on scattering traces when Z0 is **non-uniform OR complex** + one-time Messages warning. Carrier+indicator+warning
  ship first; full non-uniform Z0-dependent compute is an additive follow-on. `Z0{port}` is a flagged DataSet-API
  addition (`src/Core/Data/CLAUDE.md`). Producer VERIFIED: `SParameterEngine.Run` already computes per-port Z0
  (`YToS(yMat, z0PerPort)`) but discards it (`refZ0 = z0PerPort[0]` → uniform SNP) — a live latent mis-reference
  bug; single-site fix folded into the 7.2 carrier brief; testable now. See §7.2 "Design (RESOLVED)".
- **7.3:** RESOLVED — family-sweep guardrail = `Trace.MaxFamilyCurves` (101): clamp + one Message past the cap.
- **7.4:** RESOLVED into a full design note (`docs/design/loadpull-contours.md`). Surface storage = derived
  `LoadpullSurface` (cube stays honest), in-memory cache, sidecar deferred. Ingest (`.spl`/`.lpcwave`) first.
  Custom allocation-free dense LDLᵀ RBF solver. Sub-gates 7.4a–f defined. Remaining open items are
  per-sub-gate (FOM-name set, scipy tolerance, level-set UX, stack defaults) — tracked in that note §5.

---

## 6. Status
- Decisions §1 locked (kickoff). Architecture §2 proposed (file-addressed spine).
- **Phase 7.0 — COMPLETE.** Per-run `.npy` results writer; `RunResultsWriter`; `AnalysisResult` record; 16 new tests.
- **Phase 7.1a — COMPLETE.** `DataDisplayDocument`/VM/View shell, `NewDataDisplayCommand`, DataTemplate.
- **Phase 7.1b — COMPLETE.** splotRF plot model + Skia renderers ported, fonts → IBM Plex, render-only `PlotControl`.
- **Phase 7.1c — COMPLETE.** VM layer, interactive `PlotControl` (pan/zoom/flyouts), canvas + containers + provider wiring, full chrome (tabs/toolbar/library/inspector).
- **Phase 7.1d-1 — COMPLETE.** `PlotInspectorView` restyle, `PlotTypeGlyphControl`, `IconSelectButton`, accent colors, line glyph, HighlightSelected, trash button, slider fix.
- **Phase 7.1e — COMPLETE.** `.cdd` layout persistence: `format_version` field (reject-on-mismatch), Save/Open Display dialogs wired in `DataDisplayView.axaml.cs`, Save/Open toolbar buttons. Round-trips active tab, canvas zoom/pan, per-plot axes zoom exactly. Build 0W/0E; 1206 tests pass.
- **Phase 7.1f — COMPLETE.** Data Display workspace/tree integration: File → "Open Data Display…" menu item (`OpenDataDisplayFileCommand`); `.cws` open-doc persistence (kind `"datadisplay"`) + restore; `WorkspaceScanner.Scan` enumerates loose files at workspace root (`.cdd` → `NodeKind.DataDisplayFile`); `OpenNode` double-click opens `.cdd` in the Content pane via `OpenOrActivateDataDisplay`. Core helper `OpenOrActivateDataDisplayCoreAsync` (stream or path); fire-and-forget wrapper for restore/tree paths. Build 0W/0E; 1206 tests pass.
- Sub-phase 7.4 (contours): **design complete** — see `docs/design/loadpull-contours.md`. Materials in hand;
  RBF surface-model method understood; sub-gates 7.4a–f defined (ingest 7.4f runs first). Ready to brief.
- **Grouped-dataset layout — COMPLETE (supersedes 7.0's per-analysis file).** Results now write one
  grouped `results/<schematicKey>.npy` per run — flat in the shared `results/` directory
  (brief-results-storage-and-data-display.md flattened the per-schematic-directory form that had
  actually shipped) — group per analysis + a `measurements` group, addressed `Analysis.Cube`; `DataSet`
  is grouped (default group preserves bare access for Touchstone); the trace picker, `TraceExpression`,
  and `CubeTraceSpecParser` resolve qualified names. Measurements evaluate once into the `measurements`
  group (no per-analysis attachment). A schematic-level "Results file" override (R-res-2) lets a run be
  named to preserve it as a baseline instead of the default `<schematicKey>.npy`, which overwrites every
  run. A `.cdd` now holds several aliased `.npy` sources (R-res-4) instead of one; missing sources report
  by name and never lose trace configuration (R-res-5); running an analysis auto-creates and opens a
  non-empty default `.cdd` when none exists (R-res-8/9/10). Spec: `results-dataset-layout.md`.

### Statistical pictures (brief-yield-8)

Histograms, CDFs, normal quantile plots and yield sensitivities are ordinary cube traces over the expression engine's
statistics functions, drawn with a trace draw style — `Line`, `Bars` (one bar per point, the `width` companion wide;
a family side by side) or `Step`. The goals a Monte Carlo result records (`yield.goal:<g>:spec`) are drawn as dashed
spec lines (`Plot.ShowSpecLines`, on by default), a histogram can carry a fitted normal, and the run's `statistics`
group is a Table preset. All of it resolves in `TraceResolve`, so the window and `plot`/`render` agree byte for
byte. Detail: `yield.md` §12.

### Trials (brief-yield-9)

A family over a Monte Carlo result's `trial` axis can be coloured by pass/fail (passes faded, fails after them, the
nominal on top), drawn with an envelope band, or reduced to the band alone; a trace over trials becomes a scatter
against another per-trial quantity, coloured the same way, with an optional fit; a goal's contributions become a
Pareto. Clicking a member, point or bar selects that trial in its source across every display, with a chip and Esc to
clear. Detail: `yield.md` §13.

### Table with multiple X axes (trace-sweep-conformance, 2026-06-17)

The `Table` plot type supports multiple, distinct X axes — one per trace group. Implementation in
`TableRenderer.BuildColumns` (Part 3 of brief-trace-sweep-conformance):

**Column plan:** `TableRenderer.BuildColumns(plot)` returns `List<TableColumn>` — an explicit ordered
column plan. Two kinds of column: `XAxis` (the independent variable for a group of adjacent traces)
and `TraceValue` (one Y column per trace). For each trace an `XAxis` column is emitted immediately to
its left, UNLESS the immediately preceding trace has exactly the same X identity.

**Adjacent-dedup rule:** two adjacent traces share one `XAxis` column when all three of the following
hold:
1. Same axis **name** (`CubeXAxisName` for cube-bound, `"Freq"` for network traces).
2. Same axis **unit** (`CubeXUnit` for cube-bound, `"Hz"` for network traces).
3. Same **sorted values and count** (exact `==` on doubles — they come from the same underlying axis
   array, so toleranced comparison is wrong here).

A non-matching trace between two matching groups breaks the adjacency run; traces A and C sharing X
but separated by a different-X trace B each get their own `XAxis` column.

**Index-paired columns (plot versus):** a trace whose X comes from another quantity
(`Gain vs Pout`, `plot-versus.md`) sets `TableColumn.PairByIndex` — its X column keeps **sweep order**
(no sort, no de-duplication) and its cells are read by row index, because a versus X can be
non-monotonic and can repeat, and value-matching would then reorder or collapse rows. Adjacent-dedup
additionally requires the same pairing rule. A versus **family** emits an (X, Y) column PAIR per curve,
since its curves do not share an X column.

**Row count:** each `XAxis` column's `XValues` array sets the row count for its group. The table's
total row count = max across all groups. A trace shorter than the tallest group shows blank (`""`)
cells past its last row.

**Sort:** the ascending/descending sort triangle is drawn on **every** `XAxis` column header.
Clicking any X header flips `plot.TableViewAscendingSortOrder` for the entire table — all X groups
re-sort together (the toggle is plot-wide, not per-column). `BuildColumns` applies the current sort
order to each group's `XValues` at plan-build time.

**Copy Table Data:** `TableRenderer.BuildCopyGrid` is the single source of truth for clipboard copy
and matches the rendered column plan exactly (WYSIWYG: same headers, same column order, blank cells
where a group is shorter than the table's row count).

**TraceValue column widths** come from `trace.ColumnWidth`; **XAxis column widths** come from
`plot.ColumnWidth`. Both are resizable by dragging the column header right edge; double-tapping the
resize handle auto-fits the column.
- **Phase 7.1d-2 — COMPLETE.** Properties-dock dual surface for the Data Display inspector. Build 0W/0E; 1206 tests pass.
- **Phase 7.1d-3 — COMPLETE.** Marker editor restyled to the inspector idiom + stale-marker guard in `MarkerEditorViewModel`.
- **Renderer glyph fix — COMPLETE (pre-7.2 cleanup).** IBM Plex missing-glyph fallback: table sort arrow drawn as an `SKPath`; per-glyph DejaVu fallback for `∠` (and any Plex-missing glyph) in `TableRenderer`/`MarkerRenderer`.
- **Phase 7.2a — COMPLETE.** `Z0{port}` carrier + producer fix: `DataSetBuilder.BuildZ0Cube`, `ClassifyZ0`, `Z0Kind` enum in `RfCore.Data`; `FromSnp` emits a uniform `Z0` cube on every S DataSet; `ToSnp` reads the cube (non-uniform → port-1 value + `RFNetwork.Warn`; absent → 50 Ω); `SParameterEngine.Run` overwrites the placeholder with the true per-port complex values. Build 0W/0E; full suite passes.
- **Phase 7.2b — COMPLETE.** Data-source library generalised to load `.npy` alongside Touchstone. `SnpEntryViewModel` adds `SourceKind {Touchstone, Npy}`, nullable `SNP? Snp`, `DataSet? Data`, `string? FilePath` (single path authority). `IsBroken => _snp?.IsEmpty ?? false` — null Snp (cube-only .npy) is NOT broken. Command properties use `{ get; private set; } = null!` so `InitCommands` can assign them. `SnpLibraryViewModel` routes `LoadFileAsync` by extension: Touchstone → existing path; `.npy` → `DataSetImporter.Import` → new `.npy` entry ctor; broken-entry restore + `ReloadAsync` branch on `SourceKind`. `AddBrokenEntry` routes by extension. `.npy`-with-S: `DataSetBuilder.ToSnp(data)` exposes an `SNP` for the existing picker (the S-param gate). `.npy`-without-S: `Snp = null` (cube-only, not pickable until 7.2c). File-picker filter in `DataDisplayView.axaml.cs` updated to "Data Files" (Touchstone + .npy). All `e.Snp.FilePath` → `e.FilePath`; all `e.Snp.IsEmpty` guards updated with null checks. `SnpLibraryView.axaml.cs` drop handler uses `e.IsBroken` + `e.FilePath`. In-place refresh invariant: `RefreshNpy` calls `_snp.RefreshFrom(ToSnp(data))` when live (preserves trace bindings); replaces reference only when broken/null. Naming debt flagged in comments; rename to `DataSource*` deferred to 7.2c. Build 0W/0E; 1211 tests pass. S-param gate met (`.npy`-with-S pickable + plottable via existing SNP machinery). **Next:** Phase 7.2c — cube-native trace path for non-S cubes + identity components + minimal labels + class rename.
- **Phase 7.2c — COMPLETE.** Cube-native trace path for non-S cubes landed: `Trace` is dual-source (SNP-backed Touchstone keeps full S-param machinery; DataSet-cube binding `(source, cube, slice, transform)` for HB V/I spectra, measurements, and S-cubes). Trace identity stored as separate components (`source · analysis/group · cube · slice · transform`), never a pre-joined string. Qualified `Group.Cube` addressing resolves through the picker, `TraceExpression`, and `CubeTraceSpecParser`. Minimal-label policy (§2.7) computes the shortest disambiguating label at plot/legend level. Non-uniform/complex `Z0` indicator + one-time Messages warning wired. Data-source library classes generalised (the `Snp*`→`DataSource*` naming debt from 7.2b resolved). Build 0W/0E.
- **Plot versus (`Y vs X`) — COMPLETE (2026-08-19).** A trace may name its own X data
  (`Gain vs Pout`) instead of taking X from the cube's swept axis — the PA case, where the design is
  read against output power. `vs`/`versus` is a lowest-precedence separator split off above the
  expression engine; the X side is held in its OWN trace fields (`XSpec`/`XSourcePath`) so the Y side
  keeps its cube identity and the card's axis-role editor keeps working. Families carry a per-curve X
  (`FamilyCurve.RawX`); the X side may come from a different loaded `.npy`; Rect draws one X label row
  per trace when traces disagree on the X quantity; Table columns pair by index. Gates: matching point
  counts, real-valued X, Rect/Table only. Spec: `plot-versus.md`.
- **Phase 7.3 — COMPLETE.** Multi-dimensional sweep via axis-role assignment (X / pinned / family); a family is ONE trace object rendering N curves (`family-curves.md`). Slice grammar (`~`/`:`/index + All/`a..b` ranges), `CubeTraceSpecParser`, `SliceTokenParser`, harmonic stem-plot X-axis case all in place; family guardrail = `Trace.MaxFamilyCurves` (101) with clamp + one Message past it.
- **WSProbe metrics — COMPLETE (WSP-4, 2026-09-08).** A source carrying a `wsp` matrix and its
  `__WspProbes` table offers, in its own picker group, every quantity T. A. Winslow, *General Circuit
  Analysis Using The WSProbe* (2023) derives from that matrix — the driving-point immittances, the
  bidirectional ones, all eight single-probe loop gains, the nodal Γ, the published stability margins
  and their four proxies, the eight probe-pair block loop gains, and Ohtomo's global ones. **No
  numerics live in the Data Display:** every value is a call into `src/RfCore/Stability/`, the same
  functions the S-parameter engine writes a run's own `H0:`/`ZG:`/`SM_Y0:` cubes with, and the gate is
  bit identity with the library. Detail in `trace-card.md` §9a.

  Two things here are worth reading before touching either. **A probe trace is a cube trace** whose
  `CubeName` is the run's raw `…wsp` matrix and whose values are substituted at
  `TraceResolve`'s single interception point — the one a renormalized S/Z/Y cube already uses — so
  the slice, the family/slider mechanism, the markers, the Table, the export, `.cdd` persistence and
  `render --data` needed no probe-specific path at all, and a swept `wsp` becomes a family for free.
  And **the reduced two-port at a probe is a virtual NETWORK group**
  (`<analysis> ▸ WSProbe <label> ▸ reduced 2-port`, carrying `S`/`Y`/`Z`/`Z0`), appended after the
  analysis groups so `FindCubeSpec` still answers with the run's own `S` — which is what makes µ, K,
  |Δ|, MAG/MSG and the stability circles apply to the reduction through the code that already
  computes them.

  **The stability ENVELOPE and the rest of the virtual network groups landed 2026-09-08**, completing
  the brief. The Envelope sub-card takes a source probe, a load probe and a suspect probe with a
  **ladder** of `|Γ|` per side and one θ step, and offers `1/H0env`, `1/Y0env`, the unstable-frequency
  count, `SMenv` and `NDFenc` — all five straight out of `WspEnvelope`, which reaches every one of
  them by a rank-1 update of `wsp` rather than by re-simulating. Its cube carries four grid axes
  (`rhoS`, `thetaS`, `rhoL`, `thetaL`) with **θ in degrees**, so `SMenv` against phase with one curve
  per rung is [E] Fig. 6–9 through the family mechanism that already exists. The same virtual-network
  mechanism now also carries a probe PAIR's four two-ports (`inner`/`feedback` block, and their
  in-situ renormalised design forms) and `wsp_ymatrix` over an ordered probe set — the pair blocks on
  demand when the card's "with probe" picker names the pair, because N probes have N(N−1) ordered
  pairs. Detail and the traps in `trace-card.md` §9a and `src/Render/RESOLVED.md`.
- **Smith overlays — the unstable-side shade and gain maps (2026-12-05).** Two things a Data Display Smith chart
  draws on top of its traces. Neither touches the Smith Chart tool, which has no gain to map.

  **Shade.** `Trace.ShadeRegion` (saved as `TraceConfig.ShadeRegion` only when set) fills a derived stability
  circle's unstable side (`TraceRenderer.ShadeUnstableCircles`) or an `ns_circle` expression's inside (the NZ-2
  `ShadeUnstableSide` path with `inside: true`). The side is `StabilityCircleStableInside`, which `TwoPortCircles`
  already decides from |S11| or |S22| and whether the centre is inside the circle; the renderer adds no rule of its
  own. Every frequency's region is drawn opaque into ONE layer composited at `UnstableShadeOpacity`, so an overlap
  is a union rather than a darker stack. Above `ShadeLineRadius` (10³) a circle is drawn as its half-plane: Skia's
  single-precision coordinates lose the edge of a circle millions of pixels across, and its radius grows without
  bound as |S11| approaches |Δ|. The exact line (|S11| = |Δ|) has no
  circle and shades nothing, as its stroke draws nothing. A `stab_circle` expression keeps its always-on NZ-2 shade.

  **Gain maps** (`GammaMap`). A map is a contour trace with `ContourData.Map` set: no loadpull surface, no RBF fit;
  the grid is evaluated in closed form from the trace's source S at `FreqIndex` (81² points; the test holds four maps under 0.4 s),
  on port 1's real reference like the stability circles. The renderer, levels, labels, fill kinds and marker
  readout (`EvaluateMetric`) are the contour machinery's, unchanged; the one addition is the HeatMap fill of a
  trace with no scatter, which draws `DrawTopoMapFill` over 32 fine bands (`ContourData.FillLevels`) — the
  loadpull HeatMap is a scatter bloom with nothing to bloom here. Ga and Gp have a pole on the stability circle,
  so the grid is held at MAG/MSG and to `SpanDb` (20 dB) below its top, which keeps Count-mode levels and the
  colour scale usable; the blank where |Γin| or |Γout| ≥ 1 is NaN, which every contour path already skips. Built
  in the GUI by `TraceRowViewModel.RebuildGammaMap` and headless by `PlotConfigLoader.ResolveDerived`; the card
  hides the loadpull-only rows (`IsLoadpullContour`). Added from the Smith plot's context menu (**Add Map**,
  `PlotControl.RefreshAddMapSubmenu` → `PlotInspectorViewModel.AddGammaMap`), one undo step.

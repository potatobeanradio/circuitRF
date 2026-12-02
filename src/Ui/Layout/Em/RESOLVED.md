# `src/Ui/Layout/Em` — resolved briefs (detail, off the CLAUDE.md growth path)

Completed work's detail lands here instead of `CLAUDE.md`, which stays for durable, still-true
conventions only. Same pattern as `src/Ui/DataDisplay/RESOLVED.md`.

## A REFUSED mesh reported "0 unknown(s) over 0 cell(s)", as a Success (2026-09-18)

User report, from the same imported board as the refusal-ordering fix in `src/Design/RESOLVED.md`.
The designer pressed Mesh and the Messages panel settled on

> Meshing '<cell>' — building the grid - 0 unknown(s) over 0 cell(s)

which reads as a mesh that ran and found no metal. The board has 139 shapes on Top Copper. What
actually happened is that `SurfaceMesher`'s **pre-build guard** fired — the one that stops when the
grid would be millions of cells before a single one is tested against metal (that geometry needs on
the order of 4.28 million) — and its `Refused(...)` factory returns a report with `CellCount` and
`UnknownCount` at **zero** and the whole diagnosis in `Refusal`.

`MeshOutcomeText` read the counters first, so the refusal was discarded; and
`WorkspaceViewModel`'s mesh row finished at a hard-coded `MessageLevel.Success`. Both are fixed:
the outcome is `pr.Refusal ?? "<counters>"`, and the row's level comes from the new
`MeshWasRefused`. Nothing threw, which is why neither showed up as an error — a budget refusal is
reported in the report, not as an exception.

The same session's `BlockingReason` reorder (`PortRefusal` ahead of `KernelRefusal`) is recorded in
`src/Design/RESOLVED.md`; `PlanarBudgetRefusal` is still last in that chain, which is why this row
was the only place the ceiling was said at all on that board.

Gate: `tests/Ui.Tests/Em/EmRefusalOrderTests.cs`.

## The EM setup pipeline crossed the UI firewall, so `circuitrf em` exists (2026-08-26)

`docs/sonnet-briefs/brief-cli-em-verb.md`. Nothing here was rewritten and no physics changed: the
`.cem`-to-`EmProblem` half had been framework-free by rule since L6/L7 (R-em-1) and simply lived in
the `CircuitRF.Ui` assembly, which no non-UI project may reference. It now lives in
**`src/Design` / `CircuitRF.Design`**, which `src/Ui` and `src/Cli` both reference and which
`tests/Firewall.Tests` gates alongside Core/Engine/RfCore/Cli.

### The closure was re-measured before starting, and it is not quite what the brief measured

§6's procedure (a throwaway project referencing Core + Engine + RfCore, adding files as the compiler
names them) terminates, and terminates on the three couplings §2 predicted. **Four differences worth
recording, because each one changes what a reader would expect to find:**

- **`Messages/*` is NOT in the closure.** §2's table lists it; the compiler never asks for it.
  `EmRunService` takes a `RunControl` for progress and cancellation and returns its three lists as
  data — it never holds an `IMessageSink`. Good news, and worth stating: the run service was already
  further from the UI than the brief's own measurement assumed. `Assembly/WasmModel` and
  `PCells/PCellContract` are likewise listed and likewise unreached.

- **`TechValidation` pulls in the DRC LAYER-EXPRESSION PARSER** (`DrcLayerExpr.cs` +
  `DrcLayerExprParser.cs`, 518 lines), which §2 does not mention. A `.ctech` DRC rule carries region
  expressions as text, and validating a technology means parsing them and checking every layer they
  name. They moved rather than being inverted behind a delegate: they are the FORMAT of a `.ctech`
  field, so they belong with the technology model, and they drag nothing further. **The DRC engine
  itself — `DrcEngine`, connectivity, regions, the wBond clearance rules — stayed in `src/Ui`**, which
  is what R-emcli-3 actually asks for.

- **`CellPersistence` pulls in `UnitDimension`**, a nine-member enum declared in the middle of
  `ComponentTypeRegistry.cs` (1,301 lines of schematic component metadata). Split into its own file,
  exactly as `DrcWaiver` was and for the identical reason: `CcellParameter` PERSISTS it, so the
  `.ccell` reader names it, while nothing else in that registry is reachable from an EM run.

- **The brief measured the RUN's closure, not the CALLER's.** R-emcli-5 requires the verb to resolve
  its two paths by walk-up, and the walk-up needs `WorkspaceRootFinder` (48 lines) and
  `WorkspacePersistence`/`CwsFile` (310 lines) — the `.cws` reader, for `DefaultTechRef`. Both are
  pure and moved to `CircuitRF.Design.Workspace`. Without them the CLI would have had to re-implement
  the `.cws` format, which is the duplication R-emcli-1 exists to forbid.

The cell-resolution tail R-emcli-3 warned might blow up did not: `CellFolder` (196) +
`CellPersistence` (229) + `NameValidator` (55) + `CellHierarchy` (315) + the `UnitDimension` split ≈
810 lines against ~11,200 for the rest. Nowhere near "larger than the rest of the closure put
together", so `CellLayoutResolver` was moved whole rather than inverted behind a resolver delegate —
which matters, because inverting it would have forced `src/Cli` to supply its own `.clay` reader.

### Where the three couplings landed

- **`DrcWaiver`** → its own file in `CircuitRF.Design.Layout.Drc`. It is persisted ON the
  `LayoutView`, so the `.clay` format names it.

- **The core cap is an ARGUMENT now.** `EmRunService.Run` gained `int? maxCores = null`, clamped by
  `EmSolveCores.Sanitise` exactly as a stored value is. `EmSolveCores` keeps the pure half (processor
  count, the clamp, the choice list, the labels) and lost `Preferred`; the AppPreferences read/write
  is `CircuitRF.Ui.Layout.Em.EmSolveCorePreference`, and `WorkspaceViewModel` passes it in. R-emp-6
  is unchanged — the cap is still a MACHINE property stored in AppPreferences and never in the `.cem`.

- **`RunResultsWriter`: the CONVENTION moved, the MESSAGE POSTING did not.** `CircuitRF.Design.Results.
  ResultsWriter` holds `<baseDir>/results/`, the filename sanitiser, the scoped delete and the `.npy`
  write, and returns an outcome instead of posting one. `RunResultsWriter` in `src/Ui` is now the
  Messages façade over it and keeps `SchematicKey`, `ResolveResultsRoot` and `MigrateOldLayout`. The
  reasoning is in `ResultsWriter.cs`'s own header, per R-emcli-3's "say which": R-emcli-7 requires
  `circuitrf em` and Simulate to write the SAME file, and leaving the convention on the UI side would
  have meant a second copy of it in the CLI — on the one path whose stability the requirement is about.

### One implementation of the resolution rules, not two

`EmSetupResolver` (new, in `CircuitRF.Design.Layout.Em`) holds what `WorkspaceViewModel` used to:
`ResolveEmLayoutPath`, `MakeEmLayoutRef` and the layout read. `TechnologyResolver.ResolveForDocument`
holds R-fgn-3's ancestor-`.cws` walk and the `DefaultTechRef` read. **`WorkspaceViewModel` now calls
both** rather than keeping its own copies — that is the point, not a bonus: a headless run that
resolved a different layout or a different technology than Simulate would be worse than no verb.

What stayed in the view model is what only the GUI has: the LIVE model of an already-open `.clay`
(passed in as a `Func<string, LayoutView?>` hook, so an unsaved edit is still what gets analysed),
R-fgn-4's session technology override, and the orphan-technology prompt.

**The two walks start from different files and that is deliberate.** The layout reference walks up
from the `.cem`; the technology walks up from the `.clay`. A `.cem` in one workspace may point at a
layout in another, and that layout's layers must be read by *its* technology.

### R-emcli-4's namespace churn is one file, not three hundred

`CircuitRF.Ui.Layout` inside a non-UI assembly would lie about the architecture forever, so the
namespaces changed: `CircuitRF.Design.Layout[.Em|.Drc|.PCells]`, `CircuitRF.Design.Cells`,
`CircuitRF.Design.Theming`, `CircuitRF.Design.Workspace`, `CircuitRF.Design.Results`.

Taken literally that is ~300 files in `src/Ui` and ~300 in `tests/Ui.Tests` needing a `using` line —
every file that was IN `namespace CircuitRF.Ui.Layout` saw those types implicitly. **`src/Ui/
GlobalUsings.cs` and `tests/Ui.Tests/GlobalUsings.cs` say it once each instead**, which is what makes
gate 2's "the layout/EM tests pass unchanged" literally true rather than nearly true. The cost is
that a type can appear from nowhere; the mitigation is that both files carry the map and are the
first place to look.

Sixteen call sites still needed hand edits, all of the same shape: a reference qualified by a
namespace that still exists but no longer holds the type (`Drc.DrcLayerExprParser`,
`Em.EmPortExtraction`, `Layout.FillPattern`, `Layout.DrcSeverity`, `Schematic.AtomicFile`). Those
resolve to the nearest enclosing namespace, so a global using cannot reach them — which is a useful
thing to know before the next split.

### Gate 2's findings: the tests that DID need editing

Four, and all four were forced by a requirement rather than by a behaviour change:

1. **`tests/Ui.Tests/Em/EmCoreCountTests.cs`** — `EmSolveCores.Preferred` /`.TestOverrideStore` /
   `.TestOverrideActive` → `EmSolveCorePreference.*`. Unavoidable: R-emcli-3 is precisely the
   requirement that the preference stop being reachable from the run service.
   Its source-scan test (`EmRunService_PopulatesMaxDegreeOfParallelismFromThePreference`) now scans
   **two** files, because the wiring is two hops — the preference is read in `WorkspaceViewModel` and
   handed in, and the run service puts the argument into the solve settings. Scanning one hop would
   leave the other free to be dropped, which is exactly how a preference becomes decoration.

2. **`tests/Ui.Tests/EmRunProgressTests.cs`** — six fully-qualified `CircuitRF.Ui.Layout.Em.*`
   references repointed. Pure R-emcli-4 churn; no assertion changed.

3. **`tests/Ui.Tests/Updates/UpdateSwapTests.cs`** — one `using AtomicFile = CircuitRF.Ui.Updates.
   AtomicFile;` alias added. **Two different `AtomicFile` types exist** and always did: the updater's
   rename-only writer, and the design-layer text writer that moved. They never collided while they sat
   in unrelated namespaces; the global using made both visible in one file. The alias says which one
   that file means. (This is the concrete instance of the global-using risk noted above — worth
   knowing it surfaced exactly once across ~600 files.)

4. A scatter of fully-qualified `CircuitRF.Ui.{Layout,Schematic,Theming}.<Type>` references in test
   files, repointed mechanically.

And three **source-scan** tests, which is the category a project split cannot leave alone — they name
a file by PATH, so they fail the moment it moves, which is exactly what they are for:

5. **`tests/Ui.Tests/Em/EmFrameworkFreeTests.TheExtractorFileExists_AndIsWhereTheBriefSaysItIs`**
   repointed to `src/Design/Layout/Em`. Its sibling `NothingUnderLayoutEm_ReferencesAvaloniaOrSkia`
   kept scanning what stayed in `src/Ui` and a second scan was added over the moved half — belt to
   `Firewall.Tests`' braces. The assembly check is strictly stronger (it sees TRANSITIVE references a
   grep cannot) but it names the assembly; the scan names the file, which is the difference between
   "something in `CircuitRF.Design` pulled in Avalonia" and "this one did".

6. **`InternalDeltaGapPortUiTests.BothCallersOfTheExtractor_PassThePortKinds`** — its two callers now
   sit on opposite sides of the firewall, which makes the test MORE valuable, not less: a port
   capability the editor passes and the run service does not would make `circuitrf em` quietly answer
   a different question than Simulate.

7. **`tests/Ui.Tests/Em/AcceleratedSolveUiTests`**'s scan of `EmRunService.cs`, repointed.

Everything else — every layout test, every EM test, every DRC test — passes untouched.

### The acceptance test is a BYTE comparison — and "byte-identical" has exactly one exception

`tests/Ui.Tests/Em/EmCliVerbTests.cs` (gate 3; NOT tagged `Category=Benchmark` — see below):
builds a real workspace on disk — a `.cws` naming a default technology, a cell folder holding a
`.clay` with a NULL `TechRef` (the normal case, and the only one that exercises the `.cws` read), and
a `.cem` naming its layout workspace-relatively — then runs the real `Cli em` process and compares
the `.sNp` byte for byte against `EmRunService.Run`'s.

It asserts the **path** as well as the bytes. A bytes-only comparison would pass just as happily if
the headless run had minted its own filename, which would orphan every schematic SnP reference —
R-emcli-7's whole subject.

**Gate 3 as literally worded is unachievable, and the reason is in the file by design.**
`EmSnpProvenance.BuildHeader` stamps `circuitRF-EM written: <UTC>` into every `.sNp`, so two runs a
second apart cannot produce identical bytes and no amount of correctness would make them. Measured on
a real fixture, that stamp is the *only* difference — 172 characters in, on line 4:

```
< ! circuitRF-EM written: 2026-08-26 23:34:18Z
> ! circuitRF-EM written: 2026-08-26 23:34:25Z
```

Everything else matches exactly, **including all three provenance hashes** (`geometry`, `mesh`,
`ports`), which is the strongest part of the result: those hash the extracted cross-section, the mesh
settings and the resolved ports, so the two paths demonstrably landed on the same layout, the same
stackup and the same ports. The grouped `.npy` — which carries the whole `DataSet`, diagnostics group
included — IS byte-identical, with no exception at all. The test compares the `.sNp` modulo that one
line and separately asserts the line is still present, so a header that vanished could not be
mistaken for a match.

### Two findings from writing the test, each of which costs an hour if it is not written down

**1. A nested `dotnet run` inside a test host HANGS — and the repo already knew.** The obvious way to
launch the verb is `dotnet run --project src/Cli`. Inside `dotnet test` that starts an MSBuild inside
one already holding this repository's build locks, and it never returns: **no CPU on any thread, no
child process at all, and nothing in the stack anywhere near `Process` or `WaitForExit`** — for three
minutes it is indistinguishable from a slow full-wave solve, which is precisely what one is sitting
there expecting to wait for.

**`tests/Engine.Tests` had already hit this and written it down**, in its own `.csproj` and in
`MatchStampTests.ACnlContainingAMatch_RunsHeadlessUnderCliSparam` ("the first version of this test
hung past three minutes and had to be killed"), together with the fix and its measured cost: 173 ms
exec'ing the DLL against ~3 s through `dotnet run`. It was re-derived here the hard way because a
`.csproj` comment in a sibling test project is not somewhere anyone thinks to look. `tests/Ui.Tests`
now uses that pattern verbatim, down to the `CliDir` assembly-metadata attribute: a
`ReferenceOutputAssembly="false"` project reference guarantees the CLI is built without copying its
output into the test bin, and the DLL is exec'd directly. The three tests run in 577 ms, so they are
NOT tagged `Category=Benchmark` — the acceptance test lives in the gate everybody runs.

**Still outstanding, reported rather than fixed:** `tests/Ui.Tests/Harmonica/HarmonicaTestbenchCliTests`
still launches `dotnet run --project src/Cli` and is therefore a latent hang of exactly this kind. It
is `Category=Benchmark`, which is presumably why nobody has been bitten yet. Left alone deliberately —
it is not this brief's test, and a drive-by edit to someone else's is how two problems become one
confusing commit — but it is a two-line change to the pattern above whenever someone wants it.

**2. Draining the child's pipes SEQUENTIALLY deadlocks.** Reading stdout to the end and only then
reading stderr is fine for a verb that says little; `em` writes its notes AND its per-point progress
to stderr (§3.1's split), which fills that pipe's buffer, and then the child blocks writing stderr
while the parent blocks reading a stdout that will never close. Both are read concurrently now. Any
future CLI-process test for a verb that talks on stderr needs the same — and note that this failure
looks *identical* to finding 1 from the outside, which is how it cost two diagnoses instead of one.

## The port marker: width measured at the end face, and a second mark for a gap (2026-08-24)

Both found by building the user-doc figures for port placement, on a real MKLOPF. A figure of a live
control is a test of it, and this is the second time that has paid — the first was `EmSetupWithLayout`.

### A port's WIDTH was the conductor's BOUNDING BOX

`LayoutPortDirection.Resolve` took the width from `WidthAcross(bbox, direction)`. On a rectangle that
is the metal, to the DBU. On anything that changes width along its length it is not: a Klopfenstein
taper's box is its WIDE end's width at BOTH ports, so the narrow end drew a reference-plane bar four
times the metal actually there and an arrow scaled to match. The number is user-visible twice — the
bar and arrow the editor draws, and the width the Properties Inspector reports for the port.

**That file's own header already recorded this defect arriving by the other route** (a port on a PCell
INSTANCE, where the array-expanded box spanned a 63 × 9 mm envelope against a real 1.06 mm pin) and
the cure there was to prefer the cell's own `LayoutPin`. This is the top-level-polygon case, which has
no pin to prefer. The header's own sentence — *"a bbox is what you fall back to when there is no pin,
not the thing you prefer"* — is now true of both routes.

**The fix is a scanline** (`LayoutPortDirection.SpanAt`): flatten the shape's outline, cut across it
just inside the end face, and keep the run of metal that contains the port's own transverse position.
Three details are load-bearing:

- **The cut is INSET, by a thousandth of the conductor's length.** A cut exactly on the end face runs
  along that face's own edge, where a scanline's crossings are degenerate — the answer would be 0, 1
  or the whole span depending on rounding. The inset costs one part in a thousand of the flank's
  slope, which is what the gate's tolerance is sized from rather than from taste.
- **The run CONTAINING the port, never the total.** A cut across a tee or a coupled pair crosses
  several pieces of metal and the port is on one of them.
- **`ConductorInfo` had to carry the SHAPE.** It carried only a `Bbox`, which is precisely the
  information a width measurement needs and the thing a bounding box has already thrown away. Null for
  an instance, where the box (or the pin) remains the honest answer and the marker still draws.

### The internal delta gap needed its own mark, and the first two attempts were invisible

An internal port's cut is mid-conductor, so the edge port's mark is not merely unhelpful there — it is
wrong, because `PortHint.PlaneX/Y` snaps the bar to the conductor's END. A gap drawn that way puts the
cut at the far end of the trace.

`DrawInternalGapMarker` draws two bracketed bars facing each other across a break, at the label's own
position, re-measured at that station (`SpanAt`'s `alongAt`). Two things were learned by looking at a
rendered figure, neither of which is visible in the code:

- **Flanges drawn at the bar ends are invisible**, because those ends sit exactly ON the conductor's
  own outline and the flange is drawn on top of it. Lengthening them changed nothing at all; the mark
  read as two plain parallel lines however large the number got. The fix is an OVERHANG — the bars run
  past the metal, and the brackets are drawn from the overhung ends, where there is background behind
  them. An edge port never had this problem because its bar's ends are at the end of the structure.
- **A headless shaft through the break reads as debris.** The arrow was removed from the gap marker
  entirely (owner request): an edge port's head lands on its reference plane and a gap has no single
  plane for one to land on. Polarity is a number, not a picture — the run's note names it.

### The edge port's arrow now ARRIVES at the plane

Owner request. It ran from the plane INTO the metal; it now approaches from outside with its head on
the bar. Two consequences worth recording: the marker stops covering the conductor (the old arrow was
longest exactly where the port was widest, so a wide port's arrow lay a third of the way across the
part), and `PortArrowLengthOverWidth` had to come down from 0.66 to 0.35 — two thirds of the port
width is a sensible proportion of a thing you are lying ON and a long tail in the empty space beside
the part. `LayoutPortArrowSizingTests`' five claims are all relative and hold unchanged at 0.35.

### An internal gap port on the UNIFORM-LINE kernel is refused by name

The trap is that it does not look like one: **a uniform line carrying an interior gap is still a
uniform CROSS-SECTION**, so kernel A's extractor accepts it and `Auto` prefers A whenever A accepts.
Kernel A never meshes the plane — its two ports are the ends of the extracted line by construction —
so the gap has nowhere to be, and nothing in that path could report its absence. The run would publish
a complete, plausible two-port answer for the line WITHOUT the port the user placed.

`EmSetup.DeclaresInternalGapPort()` is asked in `EmRunService` right after the kernel choice, and the
panel shows the same refusal live (`InternalGapOnTheWrongKernel`, sharing
`EmRunService.InternalGapNeedsFullWave`'s wording rather than paraphrasing it). Live matters more here
than for most refusals **because the user did not choose that kernel — Auto did**, and nothing else on
screen connects "I set port 3 to Internal delta gap" to "the answer has two ports". Silently
re-routing to the planar kernel was rejected: it is a guess at intent that costs minutes of solve time,
and the remedy is one dropdown.

### Two `.cem` files on one `.clay`: the layout names its owner

Asked as a design question and it is a real conflict, not a bug to design away. More than one EM setup
may analyse one layout, and two of them may legitimately disagree about a port — which is the whole
reason the type is an analysis setting. But there is only ONE layout on screen and it can draw only
one of the two answers, and it was drawing whichever setup last refreshed with nothing saying which.

`LayoutEditorViewModel.InternalGapPortsOwner` records whose interpretation is on screen, and
`WorkspaceViewModel.AdoptPortTypes` posts a Messages line when a takeover **actually changes the
marks**, naming both setups. Two properties of that are deliberate:

- **A takeover that changes nothing says nothing** — two setups that agree, or the same setup
  refreshing, which is the overwhelmingly common case. A message nobody can act on is one they learn
  to skip, which is the same lesson `CheckFeedClearance` already cost this area once.
- **The owner is cleared by an ordinary layout edit**, R-em-17's rule applied to this overlay: an
  edited layout drops what a setup told it about itself rather than drawing marks against moved metal.

This is worse for port TYPES than for the overlays that share the channel (mesh, current density,
reference planes) and the difference is why it needed anything: those become non-null only after Mesh
or Simulate, so "the setup you last acted on" is a defensible reading of them. Port types are pushed on
every refresh, so they could flip while a user typed in an unrelated field of the other setup.

### A gap port's LABEL is centre-aligned, and only a gap port's

Owner observation: the text sat to one side of a mark that is symmetric about its anchor. Every other
label in a layout is left-anchored and that is not merely cosmetic in general — **Flatten to Polygon
turns label text into real geometry**, so a render-only alignment would diverge from it.

**A PORT label is the exception that makes it safe**: it is excluded from Flatten to Polygon and from
every boolean (`LayoutEditorViewModel.Booleans` returns an empty result for `IsPort`), so nothing
downstream can disagree with where it was drawn. Checked before the change rather than assumed — the
alternative was a figure-only nudge in the fixture, which would have fixed the picture and not the app.


### The co-simulation figure, and the question it answers

`Example_EM_SeriesGap.csch` + the `em-series-gap-cosim` figure exist because the correct way to use an
internal gap port **looks wrong**: the series component is drawn from the SnP's port 3 to GROUND, which
reads as a shunt element.

It is correct, and the reason is worth having written down. `SnpModel.Stamp` imposes the network's own
relation `V_k − V_ref = Σ_j Z[k,j]·I_j`, so terminating port 3 with an impedance imposes that
impedance's V-I on **the gap voltage and the current crossing the gap** — which is the definition of
inserting it into the cut. circuitRF's SnP is single-reference (N or N+1 nets, one shared reference,
never a per-port differential pair, unlike `Z_Port`/`SDD`), and that is FINE here: the shared ground is
the N-port formalism's bookkeeping, not a claim that one lip of the cut is grounded.

**This was checked before the figure was drawn, not after.** Had SnP's shared reference actually been
wrong for a series port, the feature would have shipped with no way to consume its result.


### The gap mark is drawn at the MESH's width once a mesh exists

Owner request. The break was a fixed fraction of the port width — a legibility glyph — which is the
right answer only while there is nothing to measure. The gap the solver uses is the pair of mesh cells
either side of the cut, and with the mesh overlay drawn underneath, a fraction is a number that means
nothing sitting next to numbers that do. `LayoutRenderer.MeshGapHalfWidth` reads it off
`LayoutRenderOptions.PlanarMesh`; null (no mesh, or an edit that invalidated it) falls back to the
fraction, so a stale width can never sit on screen looking like a live one.

Three things that were not obvious until it was drawn:

- **Two half-widths, not one.** A graded mesh's two cells differ, and near a conductor end they
  routinely do. Each bracket lands on its own cell's outer gridline.
- **They are returned in the PORT's frame, not world order.** R180/R270 point down-coordinate, so
  their extents swap. Invisible on a uniform mesh — the two are equal there — which is exactly why
  `TheTwoHalvesAreInThePortsOwnFrame_NotWorldOrder` asserts it.
- **The mark had to move to the CUT.** It was centred on the label, and the cut is the nearest
  gridline, which can be half a cell away — so the brackets would not have landed on the gridlines
  underneath them, which is the entire claim the change makes. Caught by the first version of
  `TheBreakIsTheTwoMeshCellsEitherSideOfTheCut`, not by looking. The snap is now drawn as a dashed
  leader from the label to the cut, the idiom an edge port already uses.

**This does NOT re-resolve the port.** `PlanarPorts` additionally requires the cell pair to be paired
into a ROOFTOP, which depends on the conformal cut and is not reconstructible from a mesh report. Where
the two disagree the mark still sits on a real gridline and the run's note remains the authority — it is
a picture of the mesh, not a second resolution.

### The planar path never said which conductor was ground

Found from the question "on a `.ctech` with many metal layers, how does the user specify the edge
port's negative terminal?" The answer is that they do not — R-em-4 resolves ONE ground plane from the
technology and every port returns through it — but the panel could not tell them which one it picked:
the **"Ground reference" row is bound to `Readback`, which is the CROSS-SECTION readback**, and a
full-wave run produces none. `PlanarExtractor` named the plane only in the FALLBACK branch (no
conductor designated), i.e. in the case where the answer is least likely to be what anyone wanted.

`PlanarExtractor` now emits a note in the normal branch too, naming the conductor, its height, the
signal level it sits below, and the fact that the plane is not per-port and is modelled as laterally
infinite. R-em-4 is a 2%-scale trap this area has already paid for once (taking `Stackup.Bottom`
literally instead of the designated conductor cost the Tier A oracle), and on a many-metal stackup
"the highest ground-designated conductor below the signal" is not something a user can derive by
looking.

**The user-facing page asserted the wrong thing** — that the panel shows the resolved ground under the
cross-section readback — which was true of kernel A and false of the kernel that page is about. Fixed
in the same pass.


## `RaiseState` had been emptying the PLANAR port list since L8e (2026-08-24)

Found while wiring the new per-port TYPE control into the same rows, not by a report — nobody had
noticed, because there was nothing to notice: the list simply never appeared.

`EmSetupEditorViewModel.RaiseState` carried a stale-row guard, `if (Problem is null &&
PortRows.Count > 0) RebuildPortRows(null)`. It was written when there was one extractor, and
`Problem` is the CROSS-SECTION `EmProblem`. A planar refresh leaves that null by construction — its
problem is `PlanarProblem` — so `RefreshPlanar` called `RebuildPlanarPortRows`, filled the list, then
called `RaiseState` one line later and emptied it again. **`ShowPortList` is true for every planar
analysis, so the panel showed an empty per-port group.** R-cpl-6's per-port reference impedance has
therefore been unreachable for a full-wave setup since L8e; only `Port1Z0`/`Port2Z0` were editable,
which is enough for a 2-port and silently wrong for anything else.

**Why no test caught it:** every existing `PortRows` test (`EmCoupledSetupTests`) drives the
cross-section kernel, where `Problem` is not null and the guard does not fire.
`RebuildPlanarPortRows` had no test of its own at all.

The fix is one term — both problems must be null for the rows to be stale, which is what "no
extraction succeeded" actually means now that there are two extractors —
and `InternalDeltaGapPortUiTests.ThePlanarPortListIsPopulatedAtAll` is its regression test,
deliberately written about the impedance rather than the new control so it keeps standing if the
port-type row is ever removed.

**The generalisable shape:** a guard phrased as "if the (one) problem is null" outlives the moment
there is a second problem, and it fails by producing an EMPTY panel rather than an error — which
reads as "this setup has no ports" rather than as a bug.

## The port TYPE is a `.cem` setting, per port (2026-08-24)

`EmSetup.PortKinds` beside `PortZ0s`, for the same reason: a layout is geometry. The same artwork can
be analysed with a gap in the middle of a trace in one setup and driven from its ends in another, and
neither should edit the drawing. The engine half is `src/Engine/Mom/RESOLVED.md`.

Three things about it differ from the flags around it, each deliberately:

- **It DOES enter `EmSnpProvenance.PortHash`**, unlike `AcceleratedSolve` and the core cap. Those pick
  how an answer is computed; this decides where the excitation is cut and whether the port is
  de-embedded at all, so an `.snp` written under one type is emphatically not current for the other.
  **But it is appended only when a port is non-default** — appending it unconditionally would change
  the hash of every all-edge port set, i.e. of every `.snp` this application has ever written, and
  report a one-time false staleness on files nothing has invalidated.
- **It DOES call `InvalidateMesh()`**, unlike the reference impedance in the same row. Z₀ is a
  renormalisation applied to the answer; the type changes which rooftops are driven, so a mesh report
  computed under the other type is about a different excitation.
- **`FlattenPortKinds` returns null for an all-`Edge` list, not just for an empty one.** The panel
  materialises one row per port whether or not the user touches anything, so a naive writer would put
  `["Edge","Edge"]` into every `.cem` that has ever been opened — exactly the byte-identity the
  omit-at-default rule exists to protect. Asserted directly.

## Every EM-run message respects the layout's own display unit (2026-08-15)

Owner request: "all messages from running an EM sim that reference distance/length need to respect
the units of the `.clay` file." Both kernels' notes were SI-only (kernel B's `SurfaceMesher.Eng`,
kernel A's raw `{v:G4} m`) regardless of what unit the layout itself is drawn and displayed in.

**The engine cannot know about mil/µm/DBU** — the UI firewall forbids `src/Engine` from referencing
`LayoutUnits` — so both kernels' length-bearing entry points (`SurfaceMesher.Mesh`,
`PlanarFeedExtension.Extend`, `PlanarSolve.Run` and its two public helpers, `BoundaryMesher.Mesh`,
`QuasiStaticKernel.Mesh`/`SolveDetailed`) take an optional `SurfaceMesher.PlanarLengthFormat`
(`delegate string PlanarLengthFormat(double metres)`) — a plain delegate, never a UI type, so the
firewall holds. `EmLengthFormat.For(displayUnit, dbuPerMicron)` builds the real one, on this side of
it, from `LayoutUnits.Format` + `LayoutUnits.Suffix`.

**`null` (every existing caller, including the CLI, which has no `.clay` at all) reproduces the
exact pre-2026-08-15 text — asserted, not merely arranged.** Kernel B's default is
`SurfaceMesher.Eng(v) + "m"` (SI engineering notation); kernel A's is its own pre-existing
`{v:G4} m` — the two were never the same convention, and giving them one shared fallback would have
been a silent format change for every existing kernel-A test. **This is why one bug already surfaced
and was fixed while wiring this in**:
`EmMeshOverlayTests.EveryNumberInTheReport_ReachesThePanelUnmodified` compared the panel's (now
formatted) notes against an un-formatted direct kernel call and read as "the panel modified the
engine's notes" — the fix was giving the reference computation the same formatter, not reverting the
panel. Any future "the panel's notes don't match a raw kernel call" report should ask this question
first.

**The two panel entry points (`BuildMesh`, kernel A's own Mesh button; `PreparePlanarMesh` /
`ComputePlanarMesh`, kernel B's) capture the display unit as PLAIN VALUES**
(`EmSetupEditorViewModel._pendingDisplayUnit`/`_pendingDbuPerMicron`, both set in `Refresh()` and
again in `PreparePlanarMesh()`) **rather than the live `LayoutView` reference** — `ComputePlanarMesh`
runs off the UI thread (see its own header for why: `Extract`/`Flatten` read the live, editable
`LayoutView` and must stay on the UI thread, but the mesher itself is poolable), and passing the
live view across that boundary would be exactly the data race that split already exists to avoid.
`EmRunService.RunPlanar`/kernel A's own solve path build the formatter directly from `source.View`
instead, since neither of those runs off-thread relative to `source`.

Gate: `tests/Ui.Tests/Em/EmLengthFormatTests.cs` (3 tests) — the mil round trip, a mil-displayed
layout's mesh note actually reading in mil, and the default-display-unit case matching a
formatter-supplied direct kernel call (not the bare 2-arg one — see the note above).

---

## An open `.cem` never re-read its layout — the port list was a snapshot from open time (2026-08-25)

Owner report: *"placed 3 ports in my .clay drawing, but only 2 ports show up in the .cem for the
file."*

**Nothing downstream was wrong, and that is the part worth remembering.** Driven directly against the
owner's own `NewPortTest.clay`, `EmPortExtraction.Extract` resolved all three ports, with correct
sides and notes; `EmSetupEditorViewModel.Refresh()` over the same live view built three `PortRows`;
and a Simulate would have run all three, because `EmRunService.RunPlanar` re-extracts from
`source.View.Shapes` at run time. Time spent auditing the extractor — the numbering, the
duplicate-name refusal, the multi-level refusal, the ambiguity threshold — found nothing, because
`Extract` is all-or-nothing by construction: **every path in its per-label loop either appends a port
or returns a refusal, so it cannot return a short list.** A short port list is therefore never an
extractor bug, and the next report of one should start where this one ended.

**What was actually wrong: `Refresh()` was called at exactly three moments** — when the `.cem`
document was opened, when a setting inside the panel was committed, and when Mesh was pressed. **No
call existed anywhere for "the referenced `.clay` changed".** Add a port with the panel already open
and it went on showing the port list, mesh summary and blocking reason from before. The port COUNT is
derived from the geometry precisely so a user never types it, which is exactly what makes a silently
stale one indistinguishable from the extractor having missed a port.

**`InvalidateMesh` had documented itself as "Called by the workspace when the referenced `.clay`
changes" since R-em-17, and no such call had ever existed.** A doc comment naming a caller is not
evidence the caller exists; this one had been wrong for as long as it had been written.

**The fix is one subscription, in `WorkspaceViewModel`:**
- `vm.Model.Changed += (_, _) => NotifyEmSetupsLayoutChanged(vm.CurrentLayoutPath);` at **both**
  `LayoutEditorViewModel` construction sites (`BuildLayoutSessionVm` and the scratch-layout one) —
  **not** in `RegisterLayoutSession`, which runs again for the same VM on Save-As and would
  double-subscribe. `CurrentLayoutPath` is read **live** for that same reason: a Save-As moves the
  session, and the `.cem` that cares is the one pointed at wherever it now lives.
- `NotifyEmSetupsLayoutChanged` **posts** at `DispatcherPriority.Background` and never works inline.
  `LayoutModel.NotifyChanged` raises `Changed` **while holding `RenderLock`**, and its own contract
  says every subscriber there is a cheap non-blocking invalidate — a flatten plus two extractions is
  neither. Posting also collapses a burst (a paste, a multi-shape delete) into one refresh, via a
  pending-path set keyed by absolute path.
- Both halves run: `InvalidateMesh()` (drop a report describing artwork that has since changed) then
  `Refresh()` (re-extract to replace it).
- `ResolveEmLayoutPath` was split out of `ResolveEmLayout` so "does this `.cem` point at THAT layout?"
  can be asked without loading geometry, and so the two cannot drift about what a `LayoutRef` means.

No feedback loop: `PushEmMeshToLayout`/`AdoptPortTypes` write layout *view-model* properties only and
never call `Model.NotifyChanged`.

Gate: `tests/Ui.Tests/Em/EmSetupLayoutStalenessTests.cs` (3) — a port added after the panel opened
appearing on the next `Refresh` (the mechanism the subscription relies on, and the half that was
already correct), `InvalidateMesh` dropping a stale report, and a comment-stripped source scan for the
subscription itself, since `WorkspaceViewModel` cannot be constructed headlessly.

### The same session's four follow-ups, all in the port surfaces

**A port off the metal was refused by a BOUNDING-BOX distance, which for a concave shape is
unbounded.** Owner report: *"if I move Port 1 or Port 3 off the metal, I get no live update for bad
port (but I do get a warning for port 2)."* `NearestPolygon`'s off-metal test measured the distance
to the polygon's bounding box and compared it against half that box's smaller side. **A tee's box
spans its own empty notch, so a port dragged into the notch measured exactly ZERO** and was accepted
however far it was from any copper — measured on the reporter's own file, a label 1.2 mm from the
nearest metal resolved silently. That is the asymmetry in the report: port 2 sat at the far end,
where moving it leaves the box at once, while ports 1 and 3 flank the notch and could never leave
it. Both halves are now local to the conductor — a true point-to-BOUNDARY distance, and a reach of
`Area / Perimeter`, which for a strip of width `w` and length `L ≫ w` is `w/2`. **"Within half a
trace width of the metal" is a sentence about the conductor; "within half the smaller side of
everything this polygon spans" was a sentence about the drawing** — the same class of mistake
`AmbiguityFraction`'s own note records having already made once.

**The panel drew TWO port controls and a reader only ever saw one.** Owner report: *"I don't see a
Port 3 Z₀ option in the .cem editor."* The Ports group showed a fixed grid captioned *Port 1 Z₀* and
*Port 2 Z₀* **and**, beneath it, a row per port. The captioned pair reads as the port list, stops at
two, and gives no reason to take the unlabelled rows below it as the same thing continued. They are
also one value: a row renders `ResolvePortZ0`, which falls back to that pair until overridden.
`ShowPortList`'s own note already said the two must never appear together — that held while the list
was cross-section-only and needed three ports to appear, and **the planar kernel shows the list
unconditionally, which the rule was never extended to cover**. `ShowNearFarPortZ0` is now its exact
negation and the XAML binds to it.

**An internal port reverted to edge rendering for the whole of a drag, and its selection box sat in
the wrong place.** Two symptoms, one root: the renderer asked the shape it was about to DRAW.
`MarkKindOf` matches a label's exact DBU anchor, and a live move drag renders a translated CLONE
while the model stays untouched until commit (R-L1c-3) — so from the first pixel no mark matched and
every internal port fell through to `Edge`. It now asks `original`, which is the shape the `.cem`'s
marks were computed from; **moving a port cannot retype it, so this is the correct question rather
than a workaround for the coordinate key.** Separately, `MeasureLabelWorldBbox` mirrored
`DrawLabelText`'s ROTATION table and nothing else, so once an internal port's text began being drawn
CENTRED the outline went on being measured from a left-anchored baseline — out by half the advance
width and by the baseline lift. It takes a `centred` flag now and applies both of that method's own
offsets. **The two must move together; this is the second time a box drawn from a re-derived idea of
where the text is has drifted from where it actually is.**

**A floated `.cem` window is capped at 700 logical units wide and given 200 units of extra height**
(`CrfHostWindow.EmSetupFloatMaxWidth` / `EmSetupFloatExtraHeight`), applied in `OnOpened`. **Not in `CircuitRfDockFactory.CreateWindowFrom`, and the ordering is the
reason**: a width set during window creation is not final — `DockWindowOptions.ApplyTo` assigns
geometry unconditionally, the same overwrite the `OwnerMode` override beside it already documents
having to work around, and Dock's drag tear-off supplies the dragged tab's bounds through exactly
that path. `OnOpened` is the last point in the sequence this codebase owns. It is a CAP, not an
assignment — a narrower float is left alone. **The height bonus rides inside that same guard, and
that is what stops it ratcheting**: a floating window's geometry is captured into the `.cws`, so an
unconditional `Height += 200` would restore 200 taller each launch and add 200 again, without bound;
gating it on the width cap actually firing leaves a restored float exactly as the user last sized it
and adjusts a fresh tear-off exactly once. It is clamped to the screen's working height, converted
from device pixels by the screen's own scaling. The panel's own floor is the stackup row
(`76,*,90,190,*`, ~380 units of FIXED columns), so at 700 its two stretching columns get ~150 each
and trim longer conductor names, which is the accepted trade.

**Also this session, from the same reports:** each port row's name moved onto the same grid row as
its impedance (it had been vertically centred against a StackPanel of *[impedance, type, error]*, so
on a planar row it came to rest between two controls and labelled neither), and the impedance box
gained a `Ω` beside it — it was the only numeric field in the panel with no unit, so "50" beside a
port name read as a port number more readily than as ohms.

Gates: the off-metal and panel-duplication halves are in
`tests/Ui.Tests/Em/EmSetupLayoutStalenessTests.cs` (14 tests total with the staleness ones above);
the drag/selection halves are `tests/Ui.Tests/Em/InternalPortDragRenderTests.cs` (5), whose oracle is
a **differential render** — a port dragged to 12 mm must produce the same frame as one stored at
12 mm — plus a companion asserting the gap mark and an edge port's mark are not the same picture, so
the first test cannot pass on a renderer that draws the same thing either way. The window cap is
`tests/Ui.Tests/EmSetupFloatWidthTests.cs` (6), source-scanned because `CrfHostWindow` is an Avalonia
`Window` and cannot be constructed headlessly.

### One bad port no longer erases the others — and three more from the same afternoon

**`EmPortExtraction` now reports EVERY numbered label, resolved or not** (`EmPortExtractionResult
.Rows`, one `EmPortRow` per label). Owner request: *"if any ports aren't touching metal, the .cem
editor will not list the ports. I'd like to still see them listed, even if they are not on a
conductor (and the .cem gives a warning)."* The panel built its rows from `.Ports`, which is empty on
any refusal — so **one bad label emptied the list at exactly the moment the user was trying to find
the bad label.** The per-label loop records each problem and carries on instead of returning at the
first; `firstProblem` becomes the refusal, so **every existing refusal-wording gate still reads the
same sentence**. **`.Ports` is still all-or-nothing and the run is still blocked** — a port that is
not on metal has no location the mesher could honestly place it at, and a solve over the ports that
happened to resolve is a complete, plausible answer for a structure nobody drew. `EmPortZ0Row` gained
`Problem`, kept **separate from `Error`** because the two have different lifetimes: a successful
impedance commit clears `Error`, and must not thereby erase "this port is not on any conductor".

**A refusal was also silently retyping every internal port in the drawing.** Owner report: *"P3
renders as edge port (even though it is a gap port) when P2 is not on a conductor."* Same cause —
`InternalPortMarkAnchors` was built from `.Ports`. It comes from `.Rows` now, with the KIND read from
the `.cem` (`ResolvePortKind`) rather than from the resolved port, because that is where it lives and
an unresolved row has no port to ask. For a resolved row the two are the same value by construction.

**The mouse-up flash.** Owner report: *"after drag of the port, the port rendering glitches
momentarily on the mouse up."* Two causes, either sufficient. `LayoutEditorViewModel`'s
`Model.Changed` handler cleared `InternalPortMarks` on **every** mutation — right for the mesh
overlay beside it, which is derived from the geometry, and **wrong for a port TYPE, which lives in
the `.cem` and cannot be changed by moving a label**. And the marks are keyed by ANCHOR, which the
move had just changed, so even an uncleared list stopped matching. The window stayed open until the
`.cem` republished — a Background-priority refresh, i.e. one or more visible frames. Now: the clear
is gated on `info.Kind != Updated` (an add or delete can renumber the ports, so those really are
stale); `CommitMoveDrag` shifts the marks by the move delta **before** `Execute`; and the `Updated`
branch **prunes** any mark with no port label under it, which is what makes an UNDO — the same
`Updated` change with no shift beside it — drop the stranded mark instead of leaving it on empty
space.

**Two ports 0.381 mm apart could not both be picked.** Owner report: *"the port2 hitbox is
interfering with the port3, so I currently can't drag select p3, even though port 2 is far from port
3."* A port's pick square is deliberately generous — 2.52 mm across for a two-character label at the
1.016 mm height in that file, because a user aims at the marker's bar and arrow rather than at a
glyph — so each anchor sat deep inside the other's box. **`LayoutHitTest.HitStack`'s
smaller-area-wins term cannot separate two labels, because `LayoutGeometry.BboxOf` of a label is a
zero-area POINT**; both scored 0 and the sort fell through to ascending list index, so the port
written earlier in the `.clay` won every overlapping pick and the later one was unreachable. A
distance term now sits between area and index, **recorded only for zero-area shapes** so ordering
between real geometry is untouched — two overlapping equal-area rectangles still tie-break by index,
which is asserted rather than assumed.

**And the pick square itself was twice the size it was meant to be.** Follow-up report minutes later:
*"the hitbox for the ports now seems too big — I am always selecting ports almost everywhere I click
in the layout."* `LabelHitBbox` read `half = Max(w, h)`, and **w/h are FULL extents** — an ordinary
label of the same text occupies w × h — so the 2026-08-09 change that made a port's region SYMMETRIC
had also doubled it in each direction, four times the area. On the reporter's file that is a 2.52 mm
square per port over a 3.5 × 2.2 mm structure, and since a label's bbox is zero-area, `HitStack`
ranks it ahead of any real geometry on the same layer — so the metal underneath was unreachable
rather than merely second. It is `Max(w, h) / 2` now: the square circumscribes the glyph instead of
using the glyph as its radius, which is what "symmetric about the anchor" should have meant. **The
click tolerance the caller adds on top is untouched**, which is the part of the 2026-08-09 report that
was really about reach.

**`LayoutPortPickSymmetryTests` was UPDATED, not loosened, and its header now records the
supersession.** That file encodes an owner decision — *"the farther distance is working good right
now for UX"* — which was a parenthetical about WHICH of two reaches to keep, not a request to double
it. The symmetry half (what the report actually asked for) is unchanged and still asserted; the size
assertion moved and says why; and `ThePortIsGrabbableFromBehind` now probes at a FRACTION of the
measured reach so it tests the property rather than re-pinning the size. One case in
`LayoutPortDragSnapTests` pressed 400 DBU off a port whose region is now 310, and its offset moved
with a note — the property it gates (the ANCHOR lands on the target, not the press point) is
unchanged.

**And the highlight was a different rectangle from the hitbox entirely.** Owner report: *"the hitbox
of the port does not match with the select highlight rendering."* Measured on a two-character port at
a 1.016 mm height: the highlight ran **x 63,500..1,217,414 / y −15,875..746,125** — the tight GLYPH
box from `MeasureLabelWorldBbox`'s real font metrics, up and to the right of the anchor — while the
pick region is the square **−629,920..+629,920** on both axes. **They share one corner.** So a click
below-left of the text selected the port and drew a box over the text, up and right of where the
click landed. `LayoutHitTest.PortPickBbox` is now the single source and the renderer calls it;
`BuildOutlinePathForSelection` gained a `LabelShape { IsPort: true }` case ahead of the general label
one, and `MeasureLabelWorldBbox` keeps the glyph measurement for ordinary labels, which is what an
annotation's outline should be.

**This SUBSUMES the `centred` flag added earlier the same day** for "the internal port highlight
select box is rendered in the wrong spot" — that plumbed `DrawLabelText`'s centring offsets into the
glyph measurement so an internal port's box would follow its centred text. Taking the outline from
the pick region removes the question instead of answering it: **the pick region is centred on the
anchor for every port, whatever its type**, so the outline no longer depends on the port's type at
all. The parameter, its thread through `DrawSelectionOutlines`, and that method's `InternalPortMarks`
argument were all removed rather than left as dead plumbing.

**The deliberate consequence, stated because it is visible:** an EDGE port's highlight no longer wraps
its text. The glyphs run inward from the anchor while the region is centred on it, so the box marks
the port and the name sits beside it. A region that both stayed centred (the 2026-08-09 report) and
enclosed off-centre glyphs would need to be twice this size — which is exactly the "too big" it was
halved from hours earlier. Centring every port's text would satisfy all three and is the open
alternative; it was not done because an edge port's text running inward is itself a documented choice.

Gates: the port-listing half is in `EmSetupLayoutStalenessTests` (19 tests now); the drag, mouse-up,
undo and outline halves in `InternalPortDragRenderTests` (9) — the outline one asserts IDENTITY
against `PortPickBbox` rather than comparing two computed rectangles, because two rectangles that
happen to agree today are precisely what produced this bug; the pick order in
`tests/Ui.Tests/Em/PortPickNearestAnchorTests.cs` (4), whose fixture is the reporter's own
coordinates and label height; the pick SIZE in `LayoutPortPickSymmetryTests` as above.

### The port's hitbox and highlight are now the MARK, and nothing else

Four owner reports in a row, each rejecting the previous answer, ending at: *"Make the
hitbox/highlight the arrow boundary box for edge and internal ports and make it the gap boundary
rendering for the gap port. Keep it simple."* The intermediate attempts are recorded because each was
refuted by measurement rather than by taste:

1. *"the hitbox does not match the select highlight"* — they were two independently-derived
   rectangles sharing one corner (measured: highlight x 63,500..1,217,414 from real font metrics;
   pick square −629,920..+629,920). Unified on the anchor square.
2. *"the highlight box is not placed over the port text name"* — an edge port's glyphs run out of a
   centred square. Centring every port's name put them back inside it.
3. *"I want the hitbox+highlight to be only over the port text"* — then, on seeing it, the request
   above.

**The region is `LayoutPortDirection.MarkerBbox` and there is one of it.** An EDGE port's box is its
plane bar and arrow, **at the conductor end** — so a port is grabbed and highlighted at its arrow and
**deliberately NOT at its name**, which is the visible cost of the request and is asserted as a
negative so a later reader does not read it as a regression. A GAP port's is its break, and an
INTERNAL-to-ground port's is its ring; **both of those are drawn at the label's anchor, so the ring
goes with the gap rather than with the arrow** — contrary to the request's wording, and following
what `DrawInternalPortMarker` actually centres on (`label.X/Y`, or the meshed via footprint).

**`LayoutSpatialIndex` stops culling port labels, and that is load-bearing.** `ConservativeBboxOf`
bounded a label by `(chars+1) × height` about its ANCHOR, and an edge port's mark is an **unbounded**
distance away — knowable only from the technology and the artwork, neither of which that
framework-free file has. Measured before the change: a press directly on a port's arrow selected the
trace underneath, because the port was pruned before its exact test ran. Over-inclusion is the safe
direction by that method's own contract, and the cost is bounded by construction — a port is one EM
port, so a layout has a handful. It also fixes a rarer bug the other way: a port whose anchor was
off-screen while its plane was on-screen had its marker culled and not drawn.

**Two live limitations, recorded rather than papered over:**
- **Two edge ports naming the SAME conductor end share one plane and therefore one region**, and no
  distance rule can separate them; overlap cycling is what reaches the second. The reporter's own
  P2/P3 were exactly this pair, which is why `PortPickNearestAnchorTests`' fixture had to move to
  ports with no conductor at all — the nearest-anchor ordering rule still decides there, and that is
  the case it now gates.
- The port marker's geometry constants and `ArrowGeometry` moved from `LayoutRenderer` into
  `LayoutPortDirection` so the framework-free hit test can reach them; the renderer's own constants
  are now aliases of those, so **there is exactly one literal per number** and the drawing is
  untouched. Two copies of a marker's size, one in the renderer and one in the hit test, is precisely
  the drift that produced report 1.

Three earlier gates were UPDATED, not loosened, each carrying its own supersession note:
`LayoutPortPickSymmetryTests` (its symmetry claim is now about the no-conductor FALLBACK square only),
`PortPickNearestAnchorTests` (fixture moved as above), and `InternalPortDragRenderTests`.

### Related, and NOT a bug: an edge port's marker is drawn at the conductor END, not at its label

Same session, owner report: *"I can't place an internal port on the metal… the port always snaps to
an edge in the layout."* **Nothing snaps.** `LayoutSnapQuery.FindCandidates` returns **zero**
candidates at the centre of the owner's tee, even at a 254 µm tolerance (100× the real 8-device-pixel
one), so a port drags to mid-metal freely. What moves back is the *marker*: `DrawPortMarker` draws the
reference-plane bar and arrow at `hint.PlaneX/PlaneY` — the conductor end — with a leader line from
the label's anchor, which is deliberate (R-res-5: "where is the reference plane" had no readable
answer when the bar was drawn wherever the user clicked). Measured on the owner's file: dragging P3
from the stub end to the middle of the stub leaves its plane at `(-63500, -1701800)` either way.

An edge port's marker belongs at the end **because it is an edge port**; the port TYPE lives in the
`.cem` (`ThePortTypeComesFromTheCem_NotFromTheLabel`), so mid-metal artwork cannot and must not
retype it. The two reports compound: before the staleness fix above, a port added in the layout had
**no row in the panel to set its type on**, so the type could not be changed and the marker could
never stop being an edge one.

## The Simulate line hedged about a choice already made, and "the rest" was sometimes empty (2026-08-29)

Owner report, two halves of one message: the started line reads *"adaptive frequency sampling is on,
and will be used if the full-wave analysis is chosen"* on a run that is already under way, and a
51-point sweep with adaptive sampling on solved all 51 points.

### Half one — the hedge was never necessary

`WorkspaceViewModel.EmRunStartText` branched on `EmSetup.AnalysisKind`, which is a REQUEST. On `Auto`
it cannot say which kernel runs, so it hedged. But the kernel is not unknown at that moment: the
panel's own `Refresh()` has already run **both** extractors and put `EmKernelRegistry.Choose`'s answer
in `EmSetupEditorViewModel.SelectedKernel` — it is the kernel name the panel is displaying when the
button is pressed. The start line now takes that resolved kind (`EmAnalysisKind`, never `Auto`) and
states an outcome, and where the outcome contradicts the checkbox it gives the reason in the same
sentence: *"adaptive frequency sampling is on, but it applies to the full-wave analysis only and this
run is the cross-section analysis — every point is solved."*

**One live bug fell out of the same read.** `RunEmSetupAsync`'s `adaptive` flag was
`AnalysisKind != CrossSection && AdaptiveSampling`, so an `Auto` setup that resolves to kernel A
counted as adaptive: `RunControl.Total` was set to 0 and the sweep row ran INDETERMINATE for a run
with a perfectly good denominator. It now reads `kernel == Planar && AdaptiveSampling`.

### Half two — all 51 points solved because the grid is coarse, not because the feature failed

Measured on the reported run (0.5–10 GHz, 51 points, 190 MHz step, a coupled planar structure):
**adjacent points of
the published sweep differ by |ΔS| = 0.43 to 0.63 — 430× to 630× the 1e-3 tolerance, and not one of
the 50 intervals is under it.** Adaptive sampling skips a point only when the interpolant already
predicts it inside the tolerance, so refinement bisects to the grid floor and solves everything.
That is P9's measured conclusion (`src/Engine/Mom/RESOLVED.md`) reproduced exactly on a user file:
the saving tracks how OVERSAMPLED the grid is, and a 190 MHz grid on a resonant structure is not
oversampled at all.

**Both messages promised a modelled remainder that did not exist**, which is what sent the owner
looking for a saving that was never available:

- `EmRunSummary` said *"51 solved by the full-wave kernel and the rest modelled from those"*. When the
  solved count reaches the requested count it now says every point was solved, why none could be
  modelled, and that a FINER sweep is where the saving is — the lever really is inverted from the
  usual advice (P9: 401 adaptive points cost less than 101 non-adaptive ones).
- `PlanarSolve`'s own note said *"51 of 51 point(s) were SOLVED; the rest are modelled by a complex
  cubic spline"*. Same conditional. Its budget clause was wrong in the same case for the same reason
  — `budget = min(MaxSolves, freqs.Length)`, so solving the whole grid always tripped
  `solved.Count >= budget` and appended *"the solve budget was reached before every interval
  converged"*, blaming a ceiling that was not binding. Now guarded on `budget < freqs.Length`.

### Gates

`EmPanelDeclutterTests.RunStartText_NeverHedges_AndSaysWhyWhenItContradictsTheCheckbox` (the hedge
cannot come back, and the contradiction case must carry its reason) and
`EmRunProgressTests.WhenAdaptiveSolvedEveryRequestedPoint_TheRowSaysSo_AndDoesNotPromiseModelledPoints`.

## Changing the analysis kind failed the Conductors section — a recursion through the ComboBox (2026-09-12)

Owner report: changing a `.cem` from **Full-wave planar** to **Uniform transmission line** made the
EM Setup panel's Conductors section fail and render red text under the **Signal conductor** combo —
`Cannot change source while update is in progress.`, out of
`Avalonia.Controls.Selection.SelectionModel.SetSource`.

### The mechanism — a view-model loop that only closes when a real control is bound

`Refresh()` rebuilt `ConductorLayerChoices` and `ReturnPlaneChoices` as **brand new**
`ObservableCollection`s and assigned them. Each assignment hands the bound ComboBox a new
`SelectionModel.Source`; Avalonia clears the selection when the source is replaced; the two-way
`SelectedItem` binding writes the cleared value straight back into the view model;
`OnSignalLayerChoiceChanged` commits it as an edit and calls `Refresh()`; and `Refresh()` replaces
the collection again. **An unbounded recursion whose cycle runs through the control**, which is why
nothing in this project could see it: every headless test of the panel drives the view model, where
the loop does not exist.

Avalonia's own re-entrancy guard is what the user sees — `SelectionModel.SetSource` refuses a source
change while a batch update is open, and the ComboBox's `DataValidationErrors` renders the exception
in red beneath the control.

**It only fires when the selection is not already the first row**, because that is the row the reset
lands on. `(infer from the drawn geometry)` therefore looked perfectly healthy and a named conductor
did not — verified both ways, on the reported board, before the fix.

### Two silent losses had the same cause

- **Picking a signal conductor did not stick.** The pick committed, `Refresh()` replaced the list,
  the write-back cleared it straight back to `(infer …)` and committed *that* — so the combo snapped
  back with no error. Measured on the reported board.
- **A named return plane was discarded by any analysis-kind change.** `OnReturnPlaneChoiceChanged`
  read a null selection as `""`, which is `(automatic)` — quietly dropping the one setting R-rp1-2
  exists to keep visible.

### The fix

`BuildConductorChoices` and `BuildReturnPlaneChoices` **sync their collections in place and never
replace the instance** (`SyncInPlace`). An unchanged list — the overwhelmingly common case, since
both depend only on the technology's stackup — is touched **not at all**, so there is no selection
change to write back; a genuinely changed one arrives as ordinary `CollectionChanged`, which a
`SelectionModel` absorbs without its `Source` moving. The "not in this technology" row R-rp1-2 adds
is built in `BuildReturnPlaneChoices` rather than appended afterwards, so the sync does not delete
and re-add it on every refresh.

Both choice setters additionally ignore a null: **a cleared selection is the control talking, never
the user.** That is belt to the braces — with the collections stable it should be unreachable — but
the cost of being wrong about "unreachable" here is an unbounded recursion, not a wrong value.

### What else was checked

The same shape (a view-model collection bound to a selector's `ItemsSource` *and* reassigned) was
swept across `src/Ui`. Only three other sites reassign such a collection at all, and none is live:
`LayerMappingDialog.MapTargets` (constructor), `PCellParamRowViewModel.Choices` (a populate, and only
when the staged value is genuinely absent from the list), and
`ParameterRowViewModel.SetRuntimeChoices` (which already early-outs on `SequenceEqual`).

### Gate

`tests/Ui.Tests/Em/EmSetupChoiceListsAreSyncedInPlaceTests.cs` — the collection instances outlive
every `Refresh()` including an analysis-kind change, a changed technology still updates the rows in
that same instance, a named signal conductor and a named return plane both survive the reported
change, and a null from a control commits nothing. The property asserted is the **structural** one,
because this suite may not call Avalonia runtime APIs; the loop itself was reproduced in a throwaway
headless Avalonia host driving the real `EmSetupEditorView`, on the reported board and on
`testdata/antenna`, and confirmed gone there after the fix.

## A run that deleted part of the circuit read like an ordinary result (EM-SEV, 2026-09-15)

`docs/sonnet-briefs/brief-em-run-severity-and-check.md`. A user drew a 3.8 nH spiral in series with
a 1.0838 pF MIM capacitor, ran the EM setup, and got a flat open across the band. Three separate
mechanisms had removed the capacitor from the solve, and circuitRF reported **all three**, correctly
and in good English, as three of **thirty-five** notes at identical weight. **The prose was not the
defect.** A run's findings carried no severity, so nothing downstream could rank them and the reader
was asked to — on the one day they are least able to, because they do not yet know what went wrong.

### The class is data, and it lives in `src/Engine/Mom`

`EmFinding(EmSeverity, string)` — two classes, `Note` and `Warning`, defined by one question: **did
this change what was solved?** A refusal is deliberately NOT a member: nothing was written, so it is
not a finding about a result, and every path that produces one already returns it
(`PlanarExtractionResult.Refusal`, `EmRunStatus.Refused`). Adding it would be two spellings of one
outcome.

It is in `Engine/Mom` rather than beside the extractor because **both halves of a run produce
findings** — `PlanarExtractor` in `src/Design` and `PlanarSolve.LevelSeparationNotes` in
`src/Engine` — and `src/Design` references `src/Engine`, never the reverse. One type both can name
has to be on that side of the arrow.

**A string converts implicitly, to `Note`.** That is what let the class be introduced without
touching hundreds of correct `notes.Add("…")` calls, every one of which would otherwise have had to
be re-read and re-classified in the same change that introduced the mechanism. A warning is spelled
out (`EmFinding.Warn`), which is the right way round: the exceptional case is the one that should be
visible in the source.

**Every result type stores `Findings` and DERIVES `Notes` from it** —
`PlanarExtractionResult`, `PlanarSolveResult`, `PlanarKernelResult`. A second stored list is a list
that drifts, and dozens of call sites and gates read `Notes`.

### The hand-written `"WARNING: "` prefix is gone, and that is the point

Four sentences in `PlanarExtractor` carried it. It is the shape of the answer and also the reason it
does not work: **nothing downstream can read a prefix it was not told about**, and every consumer
would have had to agree on the spelling. Five gates asserted `n.StartsWith("WARNING:")` and now ask
the class instead — which is a better question, not merely a different one.

### What became a warning, and why each one

| finding | was | now | because |
|---|---|---|---|
| a signal level with artwork dropped from the analysis | note | **warning** | artwork drawn and not solved IS "the answer is not what was drawn"; it also now NAMES the levels, which the old sentence did not |
| a drawn via discarded (`wrongGround`, `unknownLevels`, `noSpan`) | note | **warning** | R-emsev-2: a designer who drew a via STATED a connection; dropping it severs the structure. All three arms moved together because which one fires is an accident of the stackup, not of the defect |
| a patterned film deactivated while its plate CARRIES ARTWORK | note | **warning** | R-emsev-3 |
| a patterned film deactivated with NO plate drawn | note | note, **byte-identical** | MIM-7's own case, and the film's absence is correct there |
| `cell/separation` past `ValidatedCellOverSeparation` | note | **warning** | R-emsev-4; the CAPITALS the sentence already carried were the author reaching for a class the type system did not have |
| the legitimate ground-pour crossing case (`stitched`/`toGround`) | note | note | the run made a decision and made it right |

**R-emsev-4's REFUSAL was not built, and MIM-8 landing is why.** The brief made it conditional on
MIM-8 being declined. MIM-8 landed: the peak is subtracted in closed form, `ValidatedCellOverSeparation`
moved 5 → 200 on re-measured ladders, and past the bound the note already says *unmeasured* rather
than *wrong*. **There is no wrong-sign rung left to refuse on**, and refusing on "unmeasured" would
be inventing a limit rather than reporting one (R-prt-13). The warning is the whole of it.

### `EmRunService` splits by class into the three lists it already had

`EmRunResult` has carried `Warnings` / `Notes` / `Errors` since the owner's 2026-08-09 report about
the yellow warning icon. That split was made with the only tool available then — **which list a call
site happened to append to** — so every extraction sentence landed in `notes` regardless of what it
said. `AddFindings` is now the one place the class decides, and **order within each list is
preserved**: the producers write in a deliberate order (the crossing note before the warning it
qualifies, the mesh's sentences in mesh order) and sorting would break sentences that refer to each
other.

**The CLI's `em` printer and the Messages panel print WORST FIRST.** Grouping is half the answer; a
reader works down from the top, and there are of order thirty-five lines to work down.

### `circuitrf check <path>.cem` runs the extraction and the mesh, and nothing else

The highest-value item in the brief and the cheapest: **every finding in a run's report is produced
before the first frequency point is solved.** On the user's design the extract-and-mesh phase is a
second or two and the solve is eleven minutes. `check` on that file used to print
`0 error(s), 0 warning(s), 0 note(s)`; it now prints three warnings and fourteen notes in **0.2 s**.

**It is FACTORED out of `RunCore`, not written beside it.** `EmRunService.Extract` is the first half
of every run — flatten, both extractors, the registry's choice, the internal-port refusal — and
`RunCore` and the new `EmRunService.Preflight` both call it. A second copy would be a second account
of which extractor is chosen and what each is handed, and nothing would report the drift. That is
`check`'s own rule (R-aut4-2) applied one level down.

`Preflight` writes nothing at all and applies no port-type migration, so it runs on a read-only tree
and on a workspace another process has open. It returns `EmPreflightResult`, which has **no
`Status`** on purpose: the only two outcomes of this phase are "it would run" and "it was refused",
and a null-or-not `Refusal` says which.

**The brief's exit-code premise is wrong about `check`'s own rule, and was not acted on.** It says
"warnings exit non-zero at the default severity, per `check`'s own rule". `check`'s default
threshold is `error` and warnings are reported and exit 0 — deliberately, and every other arm of the
verb depends on it. Changing the default to make one gate pass would change the exit code of every
warning the verb already produces, so the gate asks for `--severity warning` and asserts BOTH: 1
there, 0 at the default with the warnings still printed.

### The one line that reaches the user BEFORE the run

R-emsev-6. Everything else here improves a report read afterwards. `ExcludedArtworkNote` sits under
the analysis-level list in the EM setup editor and says *"'MIM Metal' carries artwork in this layout
and is not ticked"* while the tick box that fixes it is on screen.

It fires **only when the setup NAMES its levels** — with the list empty the extractor includes every
level with artwork, so there is nothing excluded, and a line on every untouched setup would be noise
on the overwhelmingly common case. The survey is `PlanarExtractor.SurveyArtwork`'s, not the view
model's: how a drawing layer binds to a stackup entry is the extractor's rule, and a copy in the
panel would miss the two traps — a via entry's drawing layer is never in the conductor binding, and a
NON-PLATED via entry binds to nothing at all.

**It had to be a `SelectableTextBlock`**, which `EmSetupLayoutRowTests.EveryWarningColouredString_IsSelectable`
caught immediately: that gate asks of the FOREGROUND rather than of a list of known names, so a
warning added later is covered by it instead of quietly falling outside it.

### Gates

- `MimCapacitorTests.LeavingThePlateLevelOut_WarnsThreeTimes_AndSeversTheCapacitor` — the three
  warnings, and the severance shown **from the extracted problem** rather than from a solve. A raw
  solve of this shape reads −46 dB, which is an argument about a number; the extraction is
  categorical (no via joins the two levels, and the film is air), costs milliseconds, and a solve
  could not make it stronger.
- `MimCapacitorTests.AnAirbridgePost_SolvesOnTheOneTechnology_…` gained `Assert.Empty(shipped.Warnings)`
  — the interconnect-only run must report ZERO warnings, or the class stops meaning anything on the
  runs where it does.
- `EmRunSeverityCliTests` — the real `check` and `em` verbs as processes: ≥ 2 warnings naming
  `MIM Metal`, the two exit codes, a before/after directory snapshot proving nothing was written,
  and a timing bound that says "seconds, not minutes".
- `EmCliVerbTests`' byte-for-byte `.sNp` identity is untouched and still passes. **Severity changes
  reporting, never a number.**

### Out of scope, named because it turned up in the same investigation

An SnP consumed outside its own frequency range says nothing. The user's testbench sweeps 1–10 GHz
against a 0.5–5 GHz `.s2p` with `ExtrapMode=NearestEdge`, so the top half of every curve is the 5 GHz
value held flat, and no note is emitted anywhere. Real, separate, and an elaboration concern rather
than an EM one.

### EM-SEV follow-up — three things review found (2026-09-15)

**`Preflight` skipped the port-type migration, so `check` could pass a setup the run refuses.** The
comment said a migration is a change to the document and this call promises to write nothing — but
`RunCore` writes nothing either; it applies it **in memory**, which is exactly the point
(`EmPortKindMigration`). On a `.cem` written before the type moved onto the label, the type lives in
the setup and the labels are silent, so without the migration `EmPortExtraction.AnyNonEdgePort` reads
false, the internal-delta-gap refusal the run produces is never reported, and `check` reports a clean
setup that `em` then refuses. That is precisely the drift R-aut4-2 exists to prevent, so `Preflight`
now applies it — same call, same in-memory scope, same note.

**`ExcludedArtworkNote` was not in `Refresh`'s reset block**, so a refresh that returns early (no
layout reference, the layout not found, no technology resolved) left the PREVIOUS layout's sentence
sitting under the tick boxes. Every other live field in that panel is nulled at the top of `Refresh`
for the same reason; this one is now too.

**An owner message was re-quoted verbatim in a new code comment.** The repo's rule is paraphrase, not
quote — the pre-existing quote a few lines up in the same file is grandfathered, a new copy of it is
not. Rewritten as a paraphrase.

## EM Setup panel: what a 3D run reads, and what the panel hides for it (2026-09-25)

With a 3D solver chosen, the panel used to show every planar group with a line saying the planar
settings were "kept but not used". Traced through `Em3dGenerator` / `Em3dRunService`, a 3D run reads:
the frequency sweep, each port's Z₀ (`ResolvePortZ0`), the return plane (`GroundStackupLayerName`),
the solve region (via `EmGeometry.ForSetup`, so *Draw on layout…* stays), and the core cap (Palace's
MPI ranks, openEMS's threads). It does NOT read: the analysis kind, the signal conductor, analysis
levels, adaptive sampling / resonance search, the planar port type (it builds lumped edge ports and
refuses internal ones), the cross-section Mesh group, Surface mesh, the planar Solver options, or the
radiation pattern. Those are now hidden (`ShowPlanarControls`, `ShowCrossSectionControls`,
`ShowReturnPlane`, `ShowCircuitRfSolverControls`); their fields stay in the `.cem`.
The radiation pattern cannot simply be re-pointed at 3D — neither backend asks for a far field and
the planar transform works on MoM rooftop currents — so it is `brief-em3d-31-radiation-pattern.md`.

**Follow-up, same day:** the *Analysis* group (kind combo, kernel reason, extraction notes and
warnings) was listed above as not read by a 3D run but was never BOUND to a flag, so it stayed on
screen — the tallest group in the panel. It is now gated on `ShowCircuitRfSolverControls`; its notes
are the planar/cross-section extraction's, not the 3D generator's. The earlier test asserted only the
view-model flags, which were right while the markup ignored them; it now also checks the group's
`Border` in the `.axaml` carries the binding.

## "Mesh as Merged Shapes" — PM-2's merge as a setting, ON by default in the product (brief PM-3 Part 3, 2026-10-29)

PM-2 built rooftop merging behind `PlanarMeshSettings.RooftopMerging` (off, no control, a hand-written
`.cem` key). The owner's decision, independent of PM-3's diagnosis: it is an ordinary choice a user can
make, so the EM Setup panel offers it, on by default. What default-on ships is stated on the user page
and in the checkbox's own tooltip rather than dressed up. **As first built it would have shipped PM-2's
4–7° turn of the test geometry's output reflections; Part 1 of the same brief found the cause the same
day and the two classification rules it added (`src/Engine/Mom/RESOLVED.md` §PM-3) take the merged
solve back to the elemental one — 0.000 in every entry on that board, 2.6e-5 on the patch — at a 5 %
and 7 % saving.** The page and the tooltip quote those numbers, not the earlier ones.

**Where the product default lives.** `EdgePortReturn`'s pattern: the ENGINE default stays off, so every
engine test and every number in `HISTORY.md`/`RESOLVED.md` is still reproducible, and the product
default is `EmSetup.DefaultPlanarMesh` — `PlanarMeshSettings.Default` with the merge on — which is the
model's own initial `PlanarMesh`, the `.cem`'s omit-at-default comparison and the panel's initial state.
Nothing carries the value anywhere: `EmRunService` (preflight and run), `circuitrf check` and the panel's
own `ComputePlanarMesh` all mesh `setup.PlanarMesh` as it stands, so the three cannot disagree (P12's
lesson, held by `MeshAsMergedShapesUiTests.Check_ThePanel_AndARun_QuoteTheSameUnknownCount`).

**The `.cem` key flipped polarity**, which is why PM-2's spelling was replaced rather than a second key
added: `PlanarMesh.RooftopMerging` is nullable and **omitted at ON**, so a file written before this phase
— with or without a `PlanarMesh` block — gains no byte and reads back on; only an explicit `false` is
ever written, and it survives a round trip and `Clone` (the undo snapshots). `AdaptiveSampling`'s
polarity, for the same reason. Nothing outside this repo had written the old spelling.

**Provenance.** `EmSnpProvenance.MeshHash` already adds `|merge=True` only when on, and that is kept:
an explicit off hashes to the engine default's value, so a pre-PM-2 stamp still reads current under it,
and **every single-level dense planar `.snp` stamped before this reads as stale once, correctly** — the
result describes an elemental solve the product no longer performs by default.

**The control.** "Mesh as Merged Shapes", a checkbox in the Surface-mesh group (planar kernel only, like
the rest of the group). One undo entry and `InvalidateMesh()`, because the count the panel shows is the
SOLVED count and that is what changes; `Auto` is NOT cleared — it is not a resolution, the grid is the
same either way (`BoundaryCells`' reasoning). Where it cannot apply — the accelerated solve, or a
multi-level/via layout — it is **greyed, never hidden**, with the reason in its tooltip
(`ToolTip.ShowOnDisabled`), so nothing in the row shifts; the applicability predicate is the mesher's
own, `PlanarRooftopMerge.CanApplyTo`, asked in one place by both. One consequence for a control that
deliberately never invalidated: turning the accelerated solve on now invalidates the mesh **exactly when
the displayed mesh was merged**, because the count on screen is then not the count the accelerated run
solves; a report that merged nothing (every line fixture) stays, so
`AcceleratedSolveUiTests.TogglingIt_…DoesNOTInvalidateTheMesh` still holds.

**The overlay shows what is solved.** `LayoutRenderer.PlanarMesh` draws an internal edge only where the
rooftop across it is still the face of its own unknown — `PlanarRooftopMerge.IsSolvedFace`, the one
public query, computed when the map is built (weight 1 on exactly one elemental rooftop per macro); the
renderer never re-derives the merge. Gate: the internal edges drawn equal `Merge.Count`
(`MergedOverlayInternalEdgeCount`), and the merged picture has fewer mesh pixels than the elemental one
on the same grid. With the setting off, or where nothing merged, the merge is not attached and the
overlay takes the pre-PM-3 path untouched.

**`circuitrf check` quoted two different counts in one run**: its JSON carried `UnknownCount` (the solved
count since PM-2) while its would-run line carried `Mesh.Bases.Count` (the elemental one). Both read the
solved count now.

**Tests that moved — three, all updated with the counted change rather than pinned off:**
`RadiationPatternUiTests.ItIsInNoProvenanceHash_…`, `AcceleratedSolveUiTests.ItIsInNoProvenanceHash_…`
and `PlanarMeshOverlayTests.D7_ACemWrittenBeforeL8b_…` each compared a fresh setup's `PlanarMesh` to
`PlanarMeshSettings.Default`; they compare to `EmSetup.DefaultPlanarMesh` now, which is what a setup
starts from. Nothing else in `tests/Ui.Tests/Em` (882 tests, one run) moved: every line fixture's cells
sit inside a port's calibrated end run, so the merge finds nothing and the run is the elemental one to
the bit, with one extra note. **Not mine, reported:**
`MimResonatorCompositionTests.MIM14_TheSpiralAndTheCapacitorArePREFLIGHTED_…` fails on this tree alone
(103 ms, deterministic) with "nothing on a layer bound to a signal conductor" — it resolves the shipped
`SpiralResonator` example, whose spiral is a generated kit cell that a fresh worktree does not carry; no
file on its path was touched here.

Gate: `tests/Ui.Tests/Em/MeshAsMergedShapesUiTests.cs` (7 tests, ~1 s): the pre-phase `.cem` both with
and without a `PlanarMesh` block, the explicit off, the hash both ways, one undo entry plus invalidate
without clearing Auto, greyed-not-hidden under the accelerated solve (asserted against the markup), the
overlay's edge count and pixel count, and the one-count agreement.

## Component ports on a layout's `.cem` panel (brief LCP-3, 2026-11-07)

**One section, two hosts.** `EmComponentPortsContext` (a `.c3d`'s document, path, workspace and elaboration) is gone;
the list reads `IEmComponentPortsHost` (`EmComponentPortsHost.cs`): `PartsKey`, `PrepareList`, `PrepareCheck`, `Post`.
`C3dComponentPortsHost` is the old code moved, `C3dProblemAssembly.Assemble` and all. `LayoutComponentPortsHost` reads the
layout the panel's last refresh resolved and builds through `EmPlanarComponentPorts.Build`, the run's own builder. Each
`Prepare…` serializes what it reads on the UI thread and the returned function runs on the pool, so neither the projection
nor the build touches a live layout model off its thread.

**The parts are listed off the UI thread, and only when `PartsKey` moves.** The layout key is the path, the technology and
each instance's refdes, cell and array shape, not its position: a layout edit refreshes the panel per edit, and a board's
projection takes seconds, so moving a part must not list them again. A layout edit calls `MarkComponentPortsStale` from the
workspace's coalesced refresh, which clears the last Check's marks and says the layout changed. It rebuilds nothing.

**An entry naming a part that is not placed now keeps a row, marked, on both hosts.** Before, the rows were the placed parts
alone and a toggle wrote back only the ticked rows. So on a `.c3d`, a part renamed in its layout lost its entry, Z0 and width
with it, the next time any box was clicked, and nothing said so. A row is called "not on the layout" only when the listing
actually read the parts (`EmComponentPartListing.Read`). When nothing could be read (no layout resolved, a 3D view not built
yet), the named parts get plain rows, because nothing is known either way. An unticked missing row stays until the parts are
next read, so unticking it moves nothing below it.

**The section is shown by setup type** (`ShowComponentPorts`): hidden on a thermal setup, an electrostatic one and a setup
that names the cross-section kernel. The electrostatic case now hides it on a `.c3d` too: there are no ports to build there,
which is `EmComponentPorts.Inapplicable`'s rule. A 3D `.cem` shows the list, and its Check posts
`ComponentPortsOnLayoutRefusal` until LCP-5. The status line is always laid out (`MinHeight`) rather than toggled.

**The panel says "component port", never "delta gap" (LCP-0 D5).** LCP-1's build notes and `EmPortExtraction`'s notes both
name the construction. `RefreshPlanar` swaps them, for built component ports only, for the line Check posts
(`LayoutComponentPortsHost.Describe`). A port the user drew as an internal delta gap keeps its own note. The refusal texts
are the shared builders' (`EmPartPads`'s "no gap port can be built between them" among them) and are unchanged here.

**Per-part settings live in the Ports list.** A built component port's `EmPortZ0Row` carries `ComponentRefdes`, so
`CommitPortRow` writes its Z0 into the part's entry and never `PortZ0s`; a width box and, for a part of more than two pads, a
reference picker write it too. Blank is the default, shown as the placeholder: the setup's Z0 for that port, and the width
the build used. All three go through `EmComponentPort.Override` (in `src/Design`), which `C3dEditorViewModel.SetComponentPortOverride` now
calls as well: added beside `*` when the part has no entry, dropped again when it states nothing beside `*`. The pins come
from the listing, so the planar rows are rebuilt once when it arrives.

Gate: `tests/Ui.Tests/Em/CemComponentPortsPanelTests.cs` (6 tests, ~0.25 s, on LCP-1's board, no solve).

## Component ports drawn on the layout (brief LCP-4, 2026-11-07)

**The marks are pushed, like the mesh, and the layout decides nothing.** `EmSetupEditorViewModel.ScheduleComponentPortMarks` (called
at the end of every `Refresh`) waits `ComponentPortMarksSettle` (400 ms), then builds through `LayoutComponentPortsHost.PrepareMarks`:
`EmPlanarComponentPorts.Build` on a serialized copy, on the pool, the builder the run calls. A key of the layout's identity and
`EditCount` plus the list, levels, region and kind skips a rebuild when a panel commit changed nothing they depend on. The workspace
(`WorkspaceViewModel.ComponentPortMarks.cs`) keeps one owner `.cem` per open layout: the most recently activated, or the first to
build when none is. Closing the owner clears the layout's marks and cancels anything still in flight.

**A build copied before an edit must not land after it.** The edit clears the marks at once (`Model.Changed`), but the build's
continuation and the workspace's Background-priority refresh race. So `LayoutView.EditCount` (incremented in `NotifyChanged`) is
recorded at the copy, and `LayoutEditorViewModel.ShowComponentPortMarks` refuses a non-empty list whose count is not the model's. A
drag edits nothing until it is dropped, so nothing is built during one; the marks are also hidden while any drag override is drawn.

**A delta gap's marker needs the conductor under it, and under a component port's gap there is air.** `DrawPortMarker` measures
the width across the conductor at the label (`GapHint`), and the strip is not in the layout. `DrawPortGlyphs` therefore takes the
marks as extra ports (negative indices, which no shape has) with a lookup that answers each strip at its own point
(`StripConductorLookup`). Their names are placed with the drawn ports' names, so none overlaps. A negative index never reaches
`PortNamesNotInFull`; the mark has its own hover line.

**A press on a mark has to pick the part itself.** Instance hit-testing walks the cell's geometry, and a two-pad footprint has none
in its gap, so a press on the mark found nothing and started a marquee. `BuildPickStack` adds the part (by `DisplayRefDes`) as the
top instance pick when the press is on a mark's strip. Removing that line fails the gate's press test.

**The read-only cue is a dash.** The brackets are the delta-gap glyph, dashed (`ComponentPortDashDevicePixels`), so the glyph keeps
its meaning while reading as different from a drawn port. Judged from a UiSnapshot of an axis-aligned, a rotated and a three-pad
part (`--clay … --component-ports <cem>`).

**A 3D `.cem` draws none yet.** `PrepareMarks` returns an empty list while `EmComponentPorts.Inapplicable` refuses a 3D setup on a
layout; LCP-5's R-lcp5-7 supplies them.

Gate: `tests/Ui.Tests/Em/LayoutComponentPortMarksTests.cs` (3 tests, ~0.3 s, LCP-1's board, no solve).

## LCP review: the panel's component-port rows and the layout marks (2026-11-07)

- **Tabbing through a component port's blank Z0 or width box removed the part beside `*`.** `EmComponentPort.Override` dropped
  an entry that came to state nothing when `*` was on, but `*` takes two-pad parts only, so a three-pad part ticked beside it
  lost its port, and LostFocus commits even when nothing was typed. An existing entry is now changed in place and never
  dropped; an unchanged entry makes no undo entry (the snapshot comparison already skipped it). The `.c3d` Properties page
  writes through the same function. Gate: `CemComponentPortsPanelTests.AnEntryBesideEveryPart_IsNeverDropped`.
- **The width box rounded a stored width on LostFocus**: it shows six significant digits and wrote them back. A typed value
  that reads as the stored one is now the stored one.
- **Marks stayed on the layout after the `.cem` stopped building ports** (switched to the cross-section kernel, thermal or
  electrostatic, or its layout unresolved) once the layout had been edited: the empty list was pushed with edit count 0 and
  refused as stale. `ShowComponentPortMarks` applies the edit-count test to a non-empty list only. Gate:
  `LayoutComponentPortMarksTests.AnEmptyList_Clears_WhateverEditItWasMadeAt`.
- **The marks' owner was recorded by file path**, which Save As changes, so after one the marks never returned and closing the
  `.cem` left them on the layout; and Change Layout left the old layout drawing ports of a setup that no longer analysed it.
  The owner is the view model now, and each push or claim releases (and clears) any other layout that setup owned.
- **A Check still running when the layout or the list changed landed as current.** Check records a generation and the list
  when it starts; a layout edit or a list change makes its verdicts history: posted to Messages, not shown on the rows, and
  the status says to press Check again.
- **Open, recorded rather than done:** a 3D `.cem` shows no per-part Z0, width or reference rows (R-lcp3-3 asked for them; its
  build is the 3D assembly's, which the panel does not run), and the panel's synchronous Refresh still runs the Planar build on
  the UI thread once per refresh, because its cache is keyed by the source object Refresh makes fresh each time. Keying it by
  the layout view and its edit count would serve stale strips to any caller that edits a view without `NotifyChanged`.

## Stacked regions and Local grid in the Surface mesh group (brief PMS-7, 2026-11-11)

Two checkboxes below Merged shapes, rows 9 and 10 of the planar Surface mesh grid: **Stacked regions** ("Mesh via-joined
regions as one sheet") and **Local grid** ("Keep gridlines near their features"), both on by default
(`EmSetup.DefaultPlanarMesh`). Merged shapes is greyed while the local grid is on, with the reason in its tooltip — the
local grid already coarsens the cells merging would join, and the mesher does not merge a block mesh. Each commits on toggle as Merged shapes does: one undo entry, `InvalidateMesh`, Auto untouched (both
survive Auto in the mesher, so neither is a resolution). Neither is ever greyed: both apply to every planar mesh, and the
mesh notes say what each did. The summary line adds
"N refinement steps" when the mesh is on the local grid (`PlanarMeshReport.RefinementSteps`).

Looked at with `tools/UiSnapshot --cem <SpiralInductor.cem with LocalGrid> --button Mesh --size 900x2600`: both rows
align with the column above, Merged shapes greyed with its multi-level reason, and the summary reads "530 unknowns ·
351 cells · … · 4 refinement steps · Ok".

## brief-icp-7 — the cell-instance tree in Component ports, and the cut drawn on the layout (2026-11-13)

- **The tree reads the listing and the cached build; nothing builds on the UI thread.** `EmComponentPartListing.Instances` is
  ICP-1's projection (`EmCellInstances.Project`, the one the cut reads) minus footprint parts, read off the UI thread with the
  parts; a `.c3d`'s host projects each placed layout and prefixes `U1/` when the view places several (R-icp7-4, compile- and
  code-path-checked; the gates are on a layout's `.cem`). Verdicts come from the build Refresh already made off the UI thread
  (`_lastComponentBuild`, ICP-2's cached one) and, after a Check, from Check's verdicts.
- **A cell instance is a tree row, never also a flat row.** The board projection counts any instance with pins on copper as a
  placed part, so a cut-out `Seg` appeared in both lists; the flat rows now skip the tree's paths, and an entry the tree owns (a
  path, `@n`, a `Cell` entry) is kept when the flat rows rewrite theirs and is not shown as a "not on the layout" part.
- **Checking a parent takes its children's entries out in the same undo step** (ICP-0 D8: a nested cut is refused), and the
  rows under it are disabled; unticking keeps the entry's settings for the session, so ticking again restores them.
- **Every option writes through `EmComponentPort.Override`, one undo entry each**: Port at, Reference (Ground, Common, a pin),
  Z0, Keep (a checklist of the layout's nets and the conductor drawing layers — a picker, since both can be listed), the keep-out
  box (four µm boxes, all empty = its own box), and per pin its reference, Port off and Ground. An option on an unticked
  instance is not written.
- **The left-out region is the build's, not the UI's.** `EmCellCutoutResult.Regions` (Design) records, per cut instance, the
  box in Cell mode and the union of its own metal on the analysis levels in Pin mode; the layout's hatched outline and the
  preview's shading read it. The marks job now returns `EmComponentPortMarkSet` (ports, cuts, and on request the solver's
  geometry); a cut face port is a `LayoutComponentPortMark` with `Cut` set.
- **A cut face port's region is the face plus the routed side.** Drawn with only the face as its region, the canvas's own
  conductor lookup found the instance's metal (still drawn in the layout) and put each arrow at the far face of the instance.
  `FaceRegion` reaches twice the half-width toward the routed conductor, so the marker stands at the face it belongs to.
- **The Planar build never carried its projection** (`EmPlanarComponentPortBuild.Instances` was set only on the 3D path), so the
  marks had no pins or boxes for an instance left out whole, and ICP-6's passed-over-copper listing was always empty on Planar.
  Both returns set it now. To keep the Filter Board's `explain --component-ports "*"` byte-identical (ICP-6 R-icp6-6), the
  passed-over listing appears only when `"*"` cut at least one instance — a board of footprints and copper PCells has no
  hierarchy for it to walk.
- **The solver-geometry preview** (R-icp7-6) is `EmGeometry.ForSetup(setup, source).Shapes` built in the marks job when the
  layout's toggle asks (`LayoutEditorViewModel.ShowSolverGeometry` → `SolverGeometryRequested` → `EmSetupEditorViewModel
  .SolverGeometryWanted`), drawn over a background wash with the cut regions hatched on top. ForSetup reads the cached cut build;
  its flatten is the one cost a Refresh had not already paid.
- **A stale build is discarded whole**: `ShowComponentPortMarks` refuses a set carrying ports, cuts or geometry made at another
  `EditCount`, and an edit clears all three at once.
- UiSnapshot: `--solver-geometry`, `--expand-instance <path>`; both its `--clay --component-ports` and `--cem` paths now await
  `WhenRefreshed` (since ICP-2 a refresh lands off the UI thread, and a listing started before it reads no layout).
- Gate `tests/Ui.Tests/Em/CellInstanceTreeTests.cs`, five tests, ~0.3 s: the two-level tree and its verdicts, a parent
  disabling its children in one undo step, each option one entry and one undo step, the marks (a Pin-mode outline, a Cell-mode
  box, a face port at each face, a refused instance's cross) with a stale build discarded, and the preview equal to ForSetup
  shape for shape. PNGs looked at: the section (three instances, one refused, children disabled; one instance's options open),
  the layout with a Pin-mode and a Cell-mode cut and their arrows, and the preview.

## PCM-6 — the mesh overlay and the current map on a band (2026-12-01)

The engine half is `src/Engine/Mom/RESOLVED.md` §PCM-6.

- **A band element is drawn as its polygon** (`LayoutRenderer.AddCell` reads `PlanarCell.Shape`); its `XMin…YMax` are
  only the ring's bounding box, and drawing those painted a rectangle over the triangles and rotated rows the band
  exists to show. The heat map fills the same polygon: on a band mesh the map always comes as pieces
  (`PlanarCurrentDensityMap.Pieces`), a band element being one piece with its `Ring`.
- **Zoomed out**, the decimated grid draws the grid's own lines only; a band element has none, so it is skipped there
  (the same rule that already draws a cut cell's grid rectangle at that zoom).
- **`em --mesh Key=Value`** (`docs/design/cli.md` §8.2b) sets a planar setup's `PlanarMesh` keys for one run, through
  `EmSetupPersistence.ApplyPlanarMeshOverrides`, which round-trips the block through the `.cem` reader so an override is
  the file's own line. MCP `run mesh`; `reference em-setup` says so. The preflight refuses what the run refuses on a band
  (an oblique-edge port before meshing; the accelerated solve or a layered stack after it, with the mesh).

PNGs (UiSnapshot `--clay … --planar-mesh` / `--planar-run`), looked at:

- `pad-band-mesh.png` — a 2 mm pad with one corner chamfered by 0.8 mm, fed by a 1.1 mm line, on 20 mil RO4350B: rotated
  rows along the chamfer, triangles between them and the grid, each drawn as its polygon.
- `pad-band-current.png` — the same run at 5 GHz: the chamfer's triangles and rows filled by the heat map (where the
  mesh-only picture shows the layout's own fill), the feed's edge peak setting the scale.
- `mcurve-band-mesh.png` — MCurvePCell on the shipped MMIC technology: the arc as curved-row trapezoids with a fanned
  triangle column at each end; the preflight's refusal (a layered stack) printed beside it, as the run would refuse.
- `klopf-band-mesh.png` / `klopf-band-current.png` — the shipped Klopfenstein taper, one frequency (6 GHz): chained
  rows along both flanks and triangles through the middle, coloured along the whole taper; the grown feed leads are left
  uncoloured, as on any mesh.

The chamfered-pad and MCurve inputs are `tools/PcmBandSpike --pcm6 snapinputs`, placed in workspaces made with
`circuitrf new workspace` / `new cell`.

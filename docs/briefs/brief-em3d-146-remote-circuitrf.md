# Brief 146 — Circuit simulation, planar EM, thermal, the Optimizer and Yield on a remote Linux host

**Tag:** `R-em3d146-n`
**Builds on:** `brief-em3d-145-remote-host.md` M1 and M2: the saved hosts, the SSH connection, staging, the supervisor,
reconnecting to a run, the host's limits and queue, and Settings ▸ Remote. Build those first.
**Design:** `docs/design/cli.md` §11 (`serve`), `docs/design/em-3d.md` §7.5 and §9. Discussion #124.
**Area:** `src/Design/Remote/`; a new `simulate` verb in `src/Cli` and `src/Cli/Serve/ToolCatalog.cs`;
`src/Design/Circuit/CircuitEvaluation.cs`, `src/Design/Layout/Em/EmRunService.cs` and
`src/Design/Thermal/ThermalRunService.cs` (their callers, not their solvers); `src/Cli/Optimize.cs`, `src/Cli/Yield*.cs` and
`src/Cli/Serve/ServeJobs.cs`; `OptimizerPanelViewModel`, `YieldPanelViewModel` and `WorkspaceViewModel`'s run paths;
`src/Ui/Views/Dialogs/RemoteSettingsView.axaml`.
Findings go in `src/Design/RESOLVED.md`, `src/Cli/RESOLVED.md` and `src/Ui/RESOLVED.md`.

Four milestones, each shippable alone: **M1** circuit simulation; **M2** planar EM and thermal, and whole 3D EM jobs; **M3**
the Optimizer and Yield panels; **M4** a matching circuitRF installed on the host from here.

## The gap

A circuit envelope run, a loadpull grid, an optimization or a large planar EM problem can hold a laptop for hours. Brief
145 sends 3D EM to a workstation by running a separate solver there. Circuit simulation, planar EM and thermal have no
separate solver: circuitRF solves them itself. So for these, circuitRF has to run on the host, and the host's copy is
often not the same version as the one the user is working in.

## What already exists to build on

- **`circuitrf serve` speaks over standard input and output**, which is exactly what an SSH connection carries. It already
  has runs, jobs, progress with counters, cancellation at a work boundary, estimates (`dryRun`), errors as structured
  diagnostics, and the list of files a run wrote (`cli.md` §11.6).
- **Its messages are one JSON object per line**, so the stream can be kept in a file and read again from any line. That
  is what brief 145's reconnecting needs.
- **The Optimizer and Yield have verbs**, `opt` and `yield`, over the same run objects their panels drive.
- **`circuitrf em` runs a planar `.cem`, and a `.c3d`'s thermal setup**, through the functions the window's Simulate calls.
- **A host can say what it understands.** `circuitrf reference … --json` is generated at every call from the tables and
  types its own readers use: the analysis keys, the component types and parameters, and the document formats. `tools/list`
  does the same for the run options. An older copy answers for itself, with nothing to keep in step here. The analyses and
  components come as structured data today; a document format comes as a page of text, which R-em3d146-8 completes.
- **Finding what a design refers to:** `PreparedCircuit.FilesRead` for a circuit, and `DocumentFileRefs`, the one walk that
  both finds a document's references and rewrites them, which Archive Workspace already uses.

What is missing: no verb runs what Simulate runs. Simulate runs every enabled analysis of the bench into one result and
evaluates the measurements across all of them. Each run verb runs one analysis. And a job in `serve` can only be cancelled,
which writes nothing, while the two panels also **Stop**, keeping what the run has found, and **Pause**.

## Decisions made

**D1. The host runs its own circuitRF, through `serve`.** Nothing about a solve is reimplemented, and no new protocol is
invented. A run is the same call an agent on that host would make.

**D2. A different version is normal, and the run goes ahead.** The versions are compared, stated and recorded, and they do
not decide anything by themselves. What decides is whether the host understands **this design** (R-em3d146-8 to 12). A user
with circuitRF 1.11 on the host and 1.13 here should notice nothing but a line saying so, until the design uses something
1.11 does not have.

**D3. Never a silently different answer.** Being forgiving stops at one place: a setting that the host would ignore and that
changes the result is never dropped without saying so. The user is told which one, and chooses.

**D4. Send what the run reads, not the workspace.** The netlist is written here by the function Simulate uses, so schematics
are not sent and their format does not matter. With it go the files it names. A design document the user has not saved is
sent as it is in the window, without saving it.

**D5. Nothing stays on the host.** Inputs and results are removed when the results are back here. The folder is readable
by the user's own account only. The one exception is a finished run waiting to be collected, for brief 145's 7 days.

**D6. Tuning stays here.** A knob needs an answer in milliseconds, and a connection cannot give it.

**D7. One choice for each kind of work.** Settings ▸ Remote ▸ *Run on* gains three rows under 3D EM: **Circuit simulation**,
**Planar EM** and **Thermal**. Each starts at *This computer*, so nothing is sent anywhere until the user says so. The
Optimizer and Yield follow **Circuit simulation**, since circuit simulation is what they do.

**D8. A run outlives the connection**, on brief 145's terms (its D5, D6 and R-em3d145-14 to 19). Here it is complete: the
host's circuitRF does every step, so an unattended run goes all the way to its result.

## M1 — circuit simulation

### Running

- **R-em3d146-1 `circuitrf simulate <file.cnl|.csch>`.** Simulate, as a verb: every enabled analysis, or those named with
  `-a`, through `CircuitEvaluation`, with one `run.npy` and the result files Simulate writes. It takes `--set`, `--em` and
  `--em-max-solves` as the other run verbs do, and reports through `--json`. `serve` gets it as `run analysis=simulate`.
  The first release with this verb is the oldest a host can run circuits with, and the message to an older one says that.
  Nobody is cut off by it, since no release before it could be used as a host. M2 uses `em`, which older releases have.
- **R-em3d146-2 Finding circuitRF on the host.** In order: a copy M4 installed whose version is this one; the per-user
  install; the system package; the login shell's `PATH`; any other copy M4 installed. A host can name a path instead. Test
  shows the version and the path.
- **R-em3d146-3 What is sent.** One function lists a run's inputs, and the run, the dry run and the tests all call it: the
  netlist, and everything it names, such as S-parameter files, model files and SPICE decks with their includes. For a run
  with `model=em` it adds the layout, technology, EM setup and 3D view of each cell switched to EM. A file outside the
  workspace goes to `external/` and the reference is rewritten in the copy, as Archive Workspace does. If the host still
  reports a file missing that exists here, it is sent and the run is tried **once** more, and a note names it.
- **R-em3d146-4 Results come back as if they had run here.** The files land where a local run puts them, through
  `ResultsWriter` and with the same names. The Data Display opens and links as usual. Notes, warnings and errors reach the
  Messages panel with this computer's paths in them. Progress drives the same row, with the host's name in it:
  `Running 'PA_bench' on lab-box — envelope segment 41 of 200`. Stop cancels on the host. Nothing partial is published.
- **R-em3d146-5 In the host's queue.** A circuit, planar or thermal run, an optimization and a yield run are each one job,
  under brief 145's memory check, queue, limits and estimates. `serve` starts only when the job's turn comes. The host runs
  its estimate first (R-em3d146-6), and its core limit is passed to the run.
- **R-em3d146-6 A circuit run's memory and time.** Nothing estimates these today, so `simulate --dry-run` is added: the
  elaborated size, the points, loads or envelope segments, and from them the memory of the matrices and of the results kept.
  Where a figure cannot be had before solving, it says so, and earlier jobs on that host are used. Once running, a run's own
  counter gives the time left, as `job status` reports now; an optimization's is an upper limit and says *at most*.
- **R-em3d146-7 Reconnecting.** The supervisor starts `serve` with its input and output kept as files in the run's folder.
  This computer appends requests and reads replies from the line it last read. A run that finished while nobody was
  connected has its reply waiting there. A circuit result collected later is put where the run would have put it, and if the
  design has changed since, one note says the result is of the design as it was sent.

### Versions

- **R-em3d146-8 Ask once, remember.** Connecting reads the host's version, its `tools/list` and its `reference` tables, and
  caches them by host, path and version, so a later run costs one round trip. `reference <format> --json` gains the fields
  as data beside the text: each field's path, type and default, and the format number, from the same reflection that writes
  the page. A host too old to give them has its documents checked by its own `check`, whose unknown-field findings count as
  the second row of the table below.
- **R-em3d146-9 Compare the design, not the version.** Before sending, every analysis type and key, component type and
  parameter, document field and file format number the inputs use is looked up in the host's tables. Each one falls in one of
  three groups:

  | What the host lacks | What happens |
  |---|---|
  | Something at its default value, or that cannot change a result (a colour, a ruler, a label) | Left out of the copy. Nothing is said. |
  | A setting or parameter set to something else | The user is asked: **Run anyway** without it, **Run here**, or **Cancel**. The question names each one and the version on the host. *Run anyway* is remembered for that design and host until the list changes. |
  | An analysis type, a component type, or a newer file format | It cannot run there. The message names it and offers **Run here**, and M4's install. |

  Headless, the middle row is a refusal unless `--host-ignore-unknown` is given.
- **R-em3d146-10 A newer host.** Most readers accept an older file, so the run goes ahead. The `.csch` reader accepts only its
  own format number, which does not matter here because D4 sends none. The result file must be readable here, which
  R-em3d146-11 proves beforehand rather than after two hours.
- **R-em3d146-11 Test runs a circuit.** Test, and the first run after a host's version changes, sends a one-resistor bench and
  reads its result here. It takes about as long as circuitRF takes to start, and proves the whole path: login, circuitRF,
  writing, the result format, and the way back.
- **R-em3d146-12 Say it, once.** When the versions differ, the run has one note: *Ran on lab-box with circuitRF 1.11.0 (this
  computer has 1.13.0).* The result's provenance always records the host and the version that solved it. An EM result cached
  for `model=em` is keyed by the version that solved it when that is not this one, so an older host's answer is never taken
  for a local one. Two versions may differ in a late digit, and the user page says so.

### Models and permissions

- **R-em3d146-13 Compiled models.** An `.osdi` or a vendor model library is built for one system. With source, the `.va` is
  sent and compiled on the host. Without source, a 64-bit Linux build beside it is sent. With neither, the refusal names the
  model and what is missing, before anything else is sent.
- **R-em3d146-14 Process kits.** The host's own copy of a kit is used when it has one of the same name and version. If not,
  circuitRF asks before sending the files the run reads from it, once for each kit and host, because a kit's licence may not
  allow copying it. Headless, that is a refusal naming `--send-kit <name>`.
- **R-em3d146-15 Programs a design can start** (device workers, plugins, generated-cell scripts) run on the host only if the
  user has allowed them here. The permission is for that run and adds nothing to the host's own list.

### Where the user sees it

- **R-em3d146-16 Settings ▸ Remote.** The host's table gains a **circuitRF** line: the version, and *matches*, *older* or
  *newer*. *Run on* gains **Circuit simulation**; M2 adds the other two rows. A row whose host has no circuitRF says so in
  the row, with the installation page.
- **R-em3d146-17 Simulate ▸ Run On ▸.** *This computer* and the saved hosts, ticked; it changes the same setting. It is
  there because a short run is faster here: sending and starting costs seconds. The toolbar's Simulate button names the
  host in its tooltip.
- **R-em3d146-18 Unreachable.** A run is never moved to this computer by itself, which could start two hours of work on a
  laptop unasked. The message says why the host did not answer and offers **Run here**.
- **R-em3d146-19 CLI and `serve`.** `simulate`, `hb`, `env`, `lp`, `lpp`, `sparam`, `dc`, `tran` and `osc` take brief 145's
  `--host <host>`, and `--host local`; `opt` and `yield` do from M3. The `run` tool takes `host`, so an agent working on
  this computer can send a run, ask `remote` how long the queue is, and collect the result later.
- **R-em3d146-20 circuitRF as part of the host.** Brief 145's *Setting up a host* page and `remote check` gain circuitRF
  itself: installing it on a machine with no desktop, Gmsh for thermal and Palace jobs, a compiler for Verilog-A models, and
  the kits it should have. The page also says the other way an agent can work, with the design on the host: register
  `ssh <host> circuitrf serve --root <folder>` as its MCP server.

## M2 — planar EM and thermal

- **R-em3d146-21 Planar EM.** The host runs `em` on the `.cem`. With it go the layout, the cells the layout places, their
  generated artwork, the technology and its materials. The mesh estimate is made **on the host** with `dryRun` and judged on
  its memory; the questions the window asks before a large solve are asked here with the host's numbers in them.
- **R-em3d146-22 Thermal.** The host runs the `.c3d`'s thermal setup, meshing included, so it needs Gmsh as well as
  circuitRF. Test reports Gmsh for this, and the row says when it is missing. With the `.c3d` go the geometry files, materials
  and layout it names, and for a setup driven from a circuit, that circuit's inputs under R-em3d146-3. The temperature
  fields come back after the probe results, counted in MB, as Palace's fields do in brief 145.
- **R-em3d146-23 Whole 3D EM jobs.** Brief 145 sends a 3D problem's solver steps one at a time, so a job left unattended
  stops after the step in progress. When the host has a circuitRF that understands the design, the host does the whole job
  instead: the mesh, every solve and port, openEMS's early stop, the checks and the sweep. It then runs to the end unattended
  with all three solvers. Palace needs Gmsh on the host for this. Otherwise brief 145's route is used, which needs only the
  solver, and the run's first note says which route it took. A version difference never blocks a 3D run: it takes that route.
- **R-em3d146-24 Circuits that solve EM.** A circuit whose cells are switched to EM is solved whole on the circuit's host,
  with the solvers that host has. The EM solves it makes are counted and confirmed before it starts, as they are here.
- **R-em3d146-25 The run directory's record** (`status.json`, the mesh, the fields) comes back with the results, so the 3D
  panel's *Complete*, *Stale* and *Not converged* states and the field plots behave as after a local run.

## M3 — the Optimizer and Yield

- **R-em3d146-26 What runs there.** The Optimizer; and Yield's Monte Carlo, yield, corners, centering, sensitivity and
  design-of-experiments runs. Each is sent as its verb, on the netlist and the setup **as the panel has them**, unsaved
  changes included, and with the user's own preferred-value ladders. The whole run is on the host. Nothing is sent back and
  forth for each trial, so a slow connection costs nothing but a later picture.
- **R-em3d146-27 Stop, Pause and Resume.** `job` gains `action=stop|pause|resume`, calling the `Stop`, `Pause` and `Resume`
  the panels' run objects already have. Stop ends after the batch in flight and returns the best point, or every finished
  trial. `cancel` still abandons the run and writes nothing. A corner run has neither Stop nor Pause here, so it has neither
  there. On the host, the runs use its cores, which the panel shows.
- **R-em3d146-28 The panel follows along.** A progress message carries the run's own progress record as data beside its line
  of text: the iteration, costs, best values, goals, trials and interval. The panel reads it into the same view a local run
  fills. The curves of the best point so far, or of the trials so far, are a file the host rewrites at most every 2 s while
  it changes; it is brought back when the last one has arrived, so a slow connection skips pictures and never falls behind.
  After reconnecting, the panel's history is complete, since every message was kept.
- **R-em3d146-29 Only the user changes the design.** The host's run writes nothing to the design. Push, *Save preset*,
  *Snap and polish* and *Save corner* work here on the returned result, as after a local run. Snap and polish runs more
  evaluations, so it goes to the same host. If a tuned value in the design has changed since the run was sent, Push says
  which, and asks.

## M4 — a matching circuitRF on the host

- **R-em3d146-30 Install from here.** When the version differs or circuitRF is missing, the host's line offers **Install
  1.13.0 on lab-box**. It needs no administrator rights: this computer downloads the release's Linux archive for the host's
  processor, checks it against the signed manifest as an update is checked, sends it, and unpacks it in
  `~/.circuitrf/app/<version>/`. The host's own installation is never touched.
- **R-em3d146-31** It is offered, never automatic, and never required: D2 holds without it. Copies older than the two newest
  are removed at the next install. A build that is not a published release has nothing to install, and the button says so.

## Docs

- **R-em3d146-32** *Running on another computer* gains: what each kind of work needs on the host, what is sent and removed,
  and what happens when the versions differ. The Optimizer and Yield pages each gain a line. `cli.md` gains `simulate`, the
  `job` actions, `--dry-run` for circuits and the flags. `em-3d.md` §7.5 and §9 point here.

## Gates

Brief 145's fake `ssh` drives these with no network. A second circuitRF stands in for an older or newer host: the real
verbs with chosen entries removed from, or added to, the tables it reports.

1. **Same answer.** For S-parameters, harmonic balance, an envelope run, a loadpull, a planar EM setup and a thermal setup:
   the same result here and through the fake host, byte for byte apart from provenance.
2. **`simulate` is Simulate.** Its `run.npy` equals the window's for a bench with several analyses and measurements across
   them.
3. **Inputs are complete.** Every file a run opens is in R-em3d146-3's list, checked by running each shipped example in a
   folder that holds only what was sent.
4. **Version, forgiving.** A host that lacks a key the design leaves at its default runs with no question. Any version
   number, older or newer, changes nothing but the note.
5. **Version, never silent.** When the host lacks a key the design sets, the user is asked and the key is named. When it
   lacks a component type, or the file format is newer than it reads, the run is refused before anything is sent.
6. **Result format.** A host whose result cannot be read here fails at Test, not after a run.
7. **Cancel** leaves no process and no folder on the host, and publishes nothing.
8. **Kits and compiled models.** A kit is not sent without the answer; a model with no Linux build is refused first.
9. **Reconnecting.** The connection is killed at three points of a run, and once with circuitRF closed. Each time the result
   is the uninterrupted one. A 3D job of several ports finishes with nobody connected.
10. **The Optimizer and Yield.** With a fixed seed, the same best point and the same trials here and through the fake host.
    Stop keeps the best point and the finished trials. Pause holds the run and Resume continues it. The panel's history after
    a lost connection equals the uninterrupted one, and no file of the design is changed.
11. **In the queue.** A circuit run, an optimization and a 3D solve sent together run one after another. `simulate --dry-run`
    on each shipped example is never below half of the peak memory measured, or says it does not know.
12. **A real host**, by hand and recorded in the completion note, one release older than this computer: an envelope run of at
    least an hour from macOS and from Windows, started on one network and collected from another, with the computer asleep
    in between; and an optimization left running and reconnected to.

## Open questions

| # | Question | Default here |
|---|---|---|
| O1 | In what order? | M1, M2, M3, M4. M3 needs only M1, so it can come before M2. |
| O2 | Should an optimization be able to run some trials here and some on the host? | No. One run, one place. |

## Out of scope

- Windows and macOS hosts, batch queues and clusters, as in brief 145.
- Splitting one run, such as a sweep's points or a loadpull's loads, across several hosts.
- Live tuning over the connection.
- Opening a workspace that lives on the host.

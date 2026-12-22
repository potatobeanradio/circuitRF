# circuitRF — VACASK as a circuit solver, and the snp2le plugin

**Status:** proposed — not built · **Date:** 2026-12-20 · **Issue:** #134 · **Briefs:** `docs/briefs/brief-vck-0-overview.md` ·
**Reads with:** `transient.md` §2 and §9 (the ngspice solver this extends), `plugins.md` (the plugin protocol the snp2le
plugin speaks), `hb-noise.md` and `stability-wsprobe.md` (the HB keys VACASK's periodic analyses map onto),
`sparameter-noise.md` (how an S-parameter block's noise is computed natively)

---

## 0. What this is

Two features, built separately, that meet in one place.

1. **VACASK, a third circuit solver.** VACASK is an open-source analog circuit simulator with DC, AC, S-parameter, noise,
   transient (with time-domain noise), harmonic balance and its periodic small-signal and noise analyses, and a
   shooting-based periodic steady state (PSS, PAC, PNOISE) for hard-switching circuits and oscillators. It loads device
   models as compiled Verilog-A (OSDI), as ngspice does. A user who has it picks it on the analysis card, as ngspice is
   picked for transient today, and the bench is written in VACASK's netlist dialect, run as a separate process, and its
   results read back into the same cubes the native analysis writes.
2. **snp2le, as a plugin.** snp2le turns a Touchstone `.sNp` file into a lumped-element netlist: a vector-fitted passive
   macromodel for any port count, or a physically interpretable model of a known structure (inductors with and without a
   centre tap, MIM capacitors, lines, baluns, Wilkinson and branch-line couplers), with an optional thermal-noise
   generator. In circuitRF it is a Python plugin, reached from a right-click on an S-parameter instance
   (**Convert to Lumped Element…**), whose result is a cell that replaces the instance in place.

**Where they meet.** VACASK has no S-parameter element. A bench with an SnP block (or an EM cell, whose result is an
SnP) cannot be written for VACASK as drawn. With **Auto Convert Touchstone** on, each such block is written for VACASK
as snp2le's VACASK model of its file, through the plugin's headless form, while the schematic keeps the SnP (§5).

Both are named in the product, as ngspice and the EM solvers are (`transient.md` D9). Neither is bundled, linked or
redistributed: VACASK is AGPL-3.0, and circuitRF only runs the user's copy as a separate program; snp2le is Apache-2.0
and lives in the plugin's own Python environment.

---

## 1. Decisions

### VACASK

- **V-1 — A separate process, never a library, never bundled.** VACASK runs on a scratch deck in batch mode and its
  results are read from its SPICE rawfiles (`transient.md` D8). circuitRF's installers never carry it; the install
  recipe downloads upstream's own release archive on the user's request, as every solver recipe does. VACASK's own
  statement of its licence draws exactly this line: a program that runs it as a separate process is not a combined
  work.
- **V-2 — No new analysis types for an external solver.** The solver is a key on the analyses circuitRF already has:
  `Solver=native|ngspice|vacask`. A bench says which solver produced its result, and the CLI runs what the GUI runs.
  The one new analysis in this note is a **native** AC analysis (§3), which circuitRF lacks on its own account and which
  then gets the external solvers like any other analysis.
- **V-3 — Shooting is a method, not an analysis.** VACASK's `pss` answers the same question as harmonic balance — the
  periodic steady state under a periodic drive, or of an oscillator — by integrating one period in time instead of
  balancing harmonics. Its result, put on the harmonic grid, is the harmonic-balance result. So it is
  `Method=hb|shooting` on the existing **HB** and **Oscillator** cards, visible only when the solver is VACASK, and its
  small-signal and noise companions (`pac`, `pnoise`) are what the HB card's existing small-signal sweep and `Noise=yes`
  run under that method (§2.7). A new user sees the HB card they know; an advanced one finds shooting one row down.
- **V-4 — The Solver row appears only where it can mean something.** It is shown on a card when at least one external
  solver that can run that analysis type is found on this machine, **or** the bench already names one. With neither,
  there is no row and the card looks exactly as it does today. This replaces `transient.md` D2's greyed ngspice choice for
  a bench that has not chosen one; a bench that already says `Solver=ngspice` or `vacask` with none found keeps D2's
  behaviour unchanged (shown, disabled, the note beneath, a run refused, never a fallback to native).
- **V-5 — The translation is exact or it refuses** (`transient.md` D7). The element table becomes dialect-neutral, with
  an ngspice backend (today's `SpiceDeckWriter`) and a VACASK backend. An element or parameter with no exact counterpart
  is refused by name before the run starts. The approximate translations already offered for ngspice (`SpiceLines=rlgc`,
  `SpiceFit=yes`) are offered for VACASK under the same keys and labelled the same way.
- **V-6 — Touchstone is converted when asked, and the bench says so.** `SnpAs=snp2le|fit|refuse` on any analysis whose
  solver is external (§5). The default is `snp2le`. The Settings checkbox **Auto Convert Touchstone** (on by default)
  decides what a NEW card writes: unticked, new cards are written `SnpAs=refuse`.
  **ngspice is the exception, in DC, S-parameters and AC:** its `xfer` model reads a Touchstone file, so there the default is `SnpAs=file` — the file
  copied beside the deck byte for byte, never rewritten — and the checkbox does not apply. What ngspice is known to misread is a red message, not a refusal. The key, not the preference, is what
  a run reads, so a bench runs the same in the GUI, on the CLI and on another machine.
- **V-7 — Results land in the native analysis's cubes.** A VACASK transient fills `V[net, time]`, a VACASK S-parameter
  run fills `S[freq, i, j]`, a VACASK HB or shooting run fills the HB spectra. Plots, presets, measurements, markers and
  the Data Display work unchanged, and native-versus-VACASK is one overlay. Provenance carries `Vacask.Version`, the
  deck's path and every approximate translation's note.

### snp2le

- **S-1 — snp2le is a plugin, never part of circuitRF.** It is a Python plugin (`plugins.md` §9.3) kept in a
  repository of its own, `circuitrf-snp2le`, and on circuitRF's vetted list. It carries none of snp2le's code: it that imports snp2le's GUI-free core in the plugin's environment. Installing the plugin installs
  snp2le; nothing in circuitRF's own code imports or runs snp2le.
- **S-2 — circuitRF draws the panel; it does not host snp2le's window.** A foreign program's window cannot be placed
  inside circuitRF's on macOS at all, and on Windows and Linux only through platform-specific reparenting that breaks
  focus, menus, scaling and dark mode. The plugin's panel is drawn by circuitRF from snp2le's results (P-2): the data
  versus model plots in the Data Display, the values table, the drawn schematic. snp2le's own window stays one click
  away (**Open in snp2le**) as a separate window for anything the panel does not offer (§4.2).
- **S-3 — Convert to Lumped Element is circuitRF's command, the plugin is its provider.** It is on the context menu of
  every S-parameter instance. With no installed plugin providing it, it is shown disabled with the tooltip
  "Install the snp2le plugin to convert to lumped elements" and a link to Settings ▸ Plugins, where the plugin is on the
  vetted list.
- **S-4 — The result drops in.** The new cell has the S-parameter instance's pins, in the file's port order, at the same
  places on its symbol, so it replaces the instance where it stands and every wire stays connected. The run can be
  started again at once with nothing else changed.
- **S-5 — The cell runs in every engine.** Its schematic is circuitRF primitives — R, C, L, Mutual, VCCS, VCVS, CCCS and
  a zero-volt probe — so the native SP, HB, noise and transient engines run it, and ngspice and VACASK get it through the
  ordinary translation. A resistor that exists to place a pole is marked noiseless (`Noise=off`), as snp2le marks it,
  so the native noise of a universal model is the generator's and not the fit order's (§4.5).
- **S-6 — The plugin is the only route to snp2le.** Auto Convert Touchstone (§5) runs the plugin's headless form
  (`plugins.md` P-7), not snp2le directly. One install, one version, one permission, one place to update it.
- **S-7 — A converted cell remembers where it came from.** The `.ccell` records the source file, its SHA-256, the
  snp2le and plugin versions and every option. `check` warns when the source file has changed since; the instance's
  context menu offers **Convert Again** and **Revert to S-Parameters** (§4.7).

---

## 2. The VACASK solver

### 2.1 Discovery and install

`SolverTool.Vacask` joins `SolverTool.Ngspice` in the **Circuit** group of Settings ▸ Solvers, with the same row:
status, version, path, **Install…**, **Uninstall**, and the path field (with its picker) for a copy the user has.
Discovery walks the Settings path, `CIRCUITRF_VACASK`, PATH, the default install folders and circuitRF's own install;
the version comes from `vacask --version` (to be confirmed against the binary; §10). VACASK's packages carry their own
OpenVAF-reloaded compiler beside `vacask`, which §2.5 relies on.

| Platform | Recipe |
|---|---|
| Linux x64 | upstream's `linux-x86_64.tar.gz`, pinned and checksummed, unpacked into circuitRF's solver home. Discovery checks the C library floor before it reports the copy usable, as the EM kernel's does. |
| Windows x64 | upstream's `windows-x86_64.zip`, the same way. |
| Windows arm64 | the x64 archive with `"emulated": true`, which the row and the consent say (ngspice's precedent). |
| macOS (both) | **No upstream binary exists, so the recipe builds from source** (§2.1.1). |
| Linux arm64 | `ByHand` for the same reason. |

The Linux `.deb` is not used: a recipe never needs root. Every recipe pins one release (0.3.4 at the time of writing)
and checksums every download. No address is fetched without the user asking, and `circuitrf solver install vacask`
is the same recipe from the command line.

#### 2.1.1 macOS: built from source

VACASK publishes no macOS binary, so the macOS recipe builds one: the first circuitRF recipe that compiles. It is the
same recipe on both architectures, and `circuitrf solver install vacask` runs it from the command line.

- **Prerequisites, as Palace's macOS recipe has them.** Apple's command-line tools, Homebrew, the Homebrew packages
  upstream names (LLVM of the version its compiler links, CMake, Ninja, bison, flex, SuiteSparse, OpenBLAS, Boost, a
  TOML parser, FFTW) and Rust: each is checked before anything is fetched, and each one missing is named with the one
  command that installs it, which the Settings row offers to copy. The recipe never runs the package manager itself,
  as no recipe does. The built programs load some of those libraries at run time, so discovery runs `vacask` before
  it reports the copy usable, and a library removed later shows as a broken install, not a missing one.
- **Pinned sources**: VACASK's release tag and the compiler's revision, checksummed archives, never a branch.
- **Builds VACASK's Verilog-A compiler too**, since the deck relies on it (§2.5), and installs both into circuitRF's solver
  home, as a downloaded build is installed. Uninstall removes that folder and none of the package manager's packages,
  which other programs may use; the row says so.
- **Generic code**, as upstream's own packages are, so a build moves between Macs of one architecture.
- **Progress and a log**: each step's line in the install panel, the whole build's output in the install log, and a
  failed step named with its last lines. Cancel stops the build and removes the partial folder.
- **A copy built by hand** is found by discovery like any other.

**A remote host is the other route** for a machine with no binary: a circuit run already goes to a remote host
(`host=<host>`), and a Linux x64 host with VACASK installed by the same recipe runs it there (§2.9).

### 2.2 The Settings row

```
Circuit
  ngspice   41           /opt/…/ngspice          [Install…] [Uninstall] [ … ]
  VACASK    0.3.4        ~/…/vacask/bin/vacask   [Install…] [Uninstall] [ … ]
            [x] Auto Convert Touchstone          (needs the snp2le plugin)
```

The checkbox sits under the VACASK row because VACASK is the solver that needs it; it applies to ngspice too (§5).
Without the snp2le plugin installed it is disabled, ticked state kept, with the tooltip naming the plugin. Its meaning
is V-6's: it chooses what new cards write.

### 2.3 What each analysis becomes

| circuitRF analysis (card) | VACASK | Solver row shows VACASK | Notes |
|---|---|---|---|
| DC | `op`; a sweep through VACASK's `sweep` | yes | Operating point and DC sweeps. Cross-checks a kit's models. |
| S-parameters | `acsp`, ports as source plus series resistor | yes | Complex or frequency-dependent port impedance refused by name. `Noise=yes`: `noise` at noiseless sensing outputs, from which the ports' noise-wave correlation and the native noise cubes follow (brief VCK-6, written; `src/Engine/RESOLVED.md`). |
| AC (new, §3) | `ac` | yes | |
| Transient | `tran`; `Noise=yes` adds VACASK's time-domain noise (`NoiseFMax`, `NoiseSeed`; refused with native and ngspice) | yes | Same keys and cubes as the ngspice route. |
| HB | `hb` (`Method=hb`) or `pss` (`Method=shooting`) | yes | `SParams=yes` with the small-signal sweep → `hbac` (written, `Method=hb`). VACASK 0.3.4 has no `pac`, `hbnoise` or `pnoise`: the shooting small-signal sweep and `Noise=yes` are refused by name (§2.7). |
| Oscillator | `pss oscillator=1` (shooting only: VACASK's `hb` has no free-running form) | yes | Phase noise would be `pnoise` far from the carrier, completed close in by circuitRF (§2.7); VACASK 0.3.4 has no `pnoise`, so `PhaseNoise=yes` is refused by name. |
| Loadpull, pursuit | — | no | The tuner presents impedances per harmonic, which the dialect has no element for. |
| Envelope, DPD, TRL, Fields, EM | — | no | Native only. |

So the Solver row exists on DC, S-parameters, AC, Transient, HB and Oscillator, and only while V-4 says so.

### 2.4 The card

- **Solver** — native, then each external solver that runs this analysis type and is found, labelled with its version
  (`VACASK 0.3.4`). Its tooltip names the program's path.
- **Method** (HB and Oscillator, VACASK only) — `harmonic balance` / `shooting`.
- Under **More**, the VACASK-only keys, enabled only with that solver: `VacaskOptions` (written verbatim as one
  `options` line), `SnpAs`, `SpiceLines`, `SpiceFit` (the last two already exist for ngspice and keep their names).
- Shooting adds `TStab` (the stabilisation transient's length, default ten periods) and keeps `MaxHarm` as the harmonic
  count the result reports and the timestep resolves.

### 2.5 The deck

`SpiceDeckWriter`'s element table (`src/Core/Netlist/Spice`, `transient.md` §9.2.1) is split into a dialect-neutral
table and two writers. What differs for VACASK:

- **Builtins and models.** Only sources, controlled sources, mutual coupling and behavioural sources are built in.
  Resistors, capacitors, inductors and the SPICE device models are Verilog-A models that ship with VACASK, loaded by
  name (`load "resistor.osdi"`), whose parameters are the SPICE3 ones the TRN-6 parameter tables already map, so the
  same table decides what is exact. A resistor's `Noise=off` is written `noisy=0`, as the dialect spells it.
- **circuitRF's own Verilog-A devices** are loaded from their `.va` source and compiled by the OpenVAF-reloaded that
  ships with VACASK. That sidesteps whether circuitRF's compiled `.osdi` speaks the OSDI version VACASK reads (§9).
- **Expressions, names, hierarchy.** Names are sanitised and mapped as for ngspice (§9.2.2), with the map in the deck's
  header. The deck is flattened, as ngspice's is; keeping the hierarchy as subcircuits is a later option, not v1.
- **Analyses.** One deck holds every analysis of the bench whose solver is VACASK, in one `control` block, each writing
  its own rawfile.
- **What is refused** is what the ngspice route refuses (§9.2.1), less what VACASK can express that ngspice cannot (to
  be tabulated in VCK-2), plus anything with harmonic-dependent terminations: a `P1Tone` with non-default `Z[k]`, a
  Tuner, a harmonic-termination block.

### 2.6 Running and reading back

`VacaskRunner` (`src/Engine`, beside `NgspiceRunner`) runs the deck in a scratch folder under the run's output
directory, on a `RunControl` that kills the process on cancel, with VACASK's messages relayed verbatim and prefixed with
its name and version. Each analysis's rawfile is read by the existing `RawFileReader` (`src/RfCore`), renamed through the
map, and put into the native analysis's cubes (V-7). A failed run (non-zero exit, no rawfile, a missing vector) is a
refusal with VACASK's last message.

A `parametric_sweep` around a VACASK analysis runs one VACASK process per point in v1, through the existing sweep engine.
Handing the whole sweep to VACASK's own `sweep` (one process, no reload between points) is the obvious speed-up and is a
later brief.

### 2.7 Harmonic balance and shooting on VACASK

- **`Method=hb`** writes VACASK's `hb` with the bench's tones (`freq`), `MaxHarm` (`nharm`) and the IM order
  (`immax`, `truncate`). Its phasors are the native HB's; they go into the same spectra.
- **`Method=shooting`** writes `pss driven=1` with `tper` = 1/fundamental, `maxacfreq` = `MaxHarm` times the fundamental (VACASK 0.3.4 has no `maxharm`), `tstab` = `TStab`. Its result is
  one period of waveform; circuitRF takes each recorded voltage and current through the FFT onto harmonics 0…`MaxHarm`
  and writes the spectra a native HB writes, plus the period's waveform itself (`V[net, time]`), which a shooting run
  has for free. More than one incommensurate tone is refused under shooting: one period has to contain the drive.
- **The small-signal sweep** (`SSStart`/`SSStop`, `stability-wsprobe.md` §10.1, the HB card's existing keys) writes `hbac`
  under `hb` and `pac` under `shooting`; **`Noise=yes`** writes `hbnoise` / `pnoise` with the existing `NoiseIn`,
  `NoiseOut` and `NoiseSideband`. A mixer's conversion gain and noise figure through a switching LO is then a VACASK
  shooting run with keys the HB card already has.
- **Oscillator** writes `pss oscillator=1` with the card's frequency guess as `tper`, kicked off its operating point by
  an initial condition on the card's oscillator node, which the native oscillator analysis already names. The Method row
  is not shown: shooting is the only method VACASK has for a free-running circuit.
- **Oscillator phase noise.** VACASK's `pnoise` does not compute an oscillator's phase noise: on a free-running circuit it
  linearises about the orbit as for a driven one, which is right far from the carrier and grows as 1/Δf² without limit
  close to it. circuitRF takes that far-carrier result (`pnoise` with the oscillator flag set so it runs without its
  warning) and completes it close in itself: the phase-diffusion constant c = L(Δf)·Δf²/f0², read where the curve falls
  at 20 dB per decade, gives the Lorentzian f0²·c / ((π·f0²·c)² + Δf²), which equals the linearised curve far out and
  stays finite at the carrier. Below ten times its half-width π·f0²·c the result is the Lorentzian; above, VACASK's
  curve as it is, flicker's steeper slope included. The completion covers white noise only, and every VACASK
  phase-noise result carries "far from the carrier: VACASK pnoise; close in: circuitRF's completion below <f>".

### 2.8 The netlist for VACASK, exported

- **CLI.** `circuitrf netlist <bench.csch|.cnl> -o out.sim` writes the VACASK deck (the extension picks the dialect, as
  `-o x.cir` picks the SPICE deck today); `--dialect vacask|ngspice` says it outright. `--analysis A1,A2` limits the
  analyses written; by default every analysis of the bench that VACASK can run is written, whatever its card's solver,
  because a user exporting a deck wants the deck. Beside the deck go the snp2le includes it names and a short `README`
  line naming the circuitRF bench and version. The deck runs as it is with `vacask out.sim`.
- **Generate Netlist** (Simulate menu) writes the `.cnl` as today and, when the bench has any analysis whose solver is
  VACASK, also writes `<bench>.vacask.sim` and its includes beside it, with a line in Messages naming the file. The same
  for ngspice (`<bench>.ngspice.cir`), so the two external solvers behave alike.
- **MCP.** The `netlist` tool takes `dialect`.

### 2.9 On a remote host

A circuit run with `host=<host>` already runs there. A VACASK run on a remote Linux x64 host needs only that the host's
`remote action=check` reports VACASK, and that the deck's includes and Verilog-A sources travel with it, as a circuit
run's inputs already do. It is the route for a machine with no recipe (Linux arm64), and for a Mac where the source
build is not wanted.

---

## 3. A native AC analysis

`analysis AC1 type=ac Start=1k Stop=10G Points=201 Log=yes` — the small-signal response to sources' AC stimuli around
the DC operating point. It is the S-parameter engine's linear solve with the sources' AC values as the excitation
instead of the ports, so it is small:

- Sources gain `AcMag` and `AcPhase` (default 0: no AC stimulus), on every voltage and current source type.
- Cubes: `V[net, freq]` and `I[probe, freq]`, complex; `OP.V[net]`. Recorded as transient records: every labelled net,
  every `IProbe`. (Written as `V[freq, node]` and `I[freq, branch]`, a transient's records with a frequency axis where its time axis is.)
- The Solver row offers ngspice (`.ac`) and VACASK (`ac`) under V-4's rule.
- A preset plot: magnitude in dB and phase of the first labelled output net.

---

## 4. The snp2le plugin

### 4.1 The user's path

1. Settings ▸ Plugins lists **snp2le** on the vetted list. **Install** installs the plugin and, in its Python
   environment, the snp2le release its `requirements.txt` names (one consent, which says it reaches the network).
2. In a schematic, right-click an S-parameter instance → **Convert to Lumped Element…**. The plugin opens on that
   instance's file, with the file's port count, band and reference impedances read in.
3. The panel shows the file against the model as soon as the first fit finishes: S-parameters in dB and phase, a Smith
   chart, the values table, the drawn schematic, and a result line (order, RMS error, σ_max, noise: noiseless /
   thermal / NOT added). The user changes mode, structure, order, band, passivity, thermal noise; each change re-fits.
4. **Place Result as Cell** asks for a cell name, suggesting the file's stem (`ind_500pH` for `ind_500pH.s2p`), or the
   instance name where the stem is not a valid cell name or is taken; makes the cell; and replaces the instance with it
   in place (S-4). One history checkpoint covers both, so one undo restores the S-parameter instance.
5. The user presses Simulate. Nothing else changed.

The panel's toolbar: **Place Result as Cell**, **Open in snp2le** (snp2le's own window on the same file, §4.2),
**Check for Updates** (§4.4), and **Help** (snp2le's guide).

### 4.2 Why not snp2le's own window inside circuitRF

The first idea was to run snp2le's own window inside a circuitRF window. It cannot be done on macOS: one process cannot
place another process's window inside its own there. On Windows and Linux it can be forced by reparenting the native
window, and the result loses keyboard focus, menus and shortcuts at the boundary, scales wrongly between the two
toolkits, ignores circuitRF's theme, and is a second code path per platform. The panel route costs less and gives more:
the plots are circuitRF's plots (markers, dark mode, export), the schematic is drawn as circuitRF will place it, and
everything has a headless form for the CLI and MCP (`plugins.md` P-7), which Auto Convert needs anyway.

What is kept: **Open in snp2le** starts snp2le's own window on the instance's file as a separate window, for a user who
knows it, and the panel can read back a netlist that window exports (§6 item 4).

### 4.3 The panel

Parameters, mirroring snp2le's own controls and CLI options:

| Group | Parameters |
|---|---|
| Source | The S-parameter file (from the instance; changeable), its ports, band and reference impedances (read-only) |
| Mode | Universal / Structure |
| Universal | Max order, Enforce passivity, Passivity ceiling, Thermal noise, DC pin |
| Structure | Structure (from snp2le's list), Extraction frequency, and the structure's own options (Stages, Isolation R, Basic model, Segments, Centre tap, Peak-Q weight, Measured data) shown per structure |
| Fit band | From / To, defaulting to the file's span |

Views: **Fit** (the Data Display, file versus model, S11/S21/… chosen from the port count, magnitude and phase), **Smith**,
**Values** (table: element, value, tolerance where snp2le reports one), **Schematic** (the `.cnl` the cell will be,
drawn as it will be placed). A fit runs as an `update` with progress; a large N-port fit that takes minutes runs as an
`action` with Stop.

### 4.4 What circuitRF adds to the plugin system

Each is small, general, and something a later plugin can use.

- **An instance context.** `contexts` gains `{"instance": "<component type>", "label": "…"}` (here `SnP`); the plugin
  is offered from that instance's right-click menu, and `hello.context` carries the instance: its path in the
  schematic, its resolved file path, its port count, its reference pin's net, and its parameters. A vetted-list entry
  may declare the same context, so circuitRF can show the command **disabled** with the install tooltip while the
  plugin is not installed (S-3).
- **Placement that replaces an instance.** `placed` may carry `replaces: {schematic, instance}`. circuitRF then gives the
  new cell a symbol derived from the replaced instance's own symbol — same outline, same pin positions in the same
  order, its own label — places it at the instance's position and orientation, re-binds the pins by order, and removes
  the old instance, inside the one checkpoint `placed` already takes. Pins that do not match in count are refused
  before anything is written.
- **Upgrading a plugin's requirements.** A host call `requirements {action: "check" | "upgrade", package}` asks circuitRF
  to compare the installed version with the newest on the package index, and to upgrade it in the plugin's environment
  through the same dry-run-then-install the shared environment already uses (`plugins.md` §9.3). It reaches the network,
  so it is allowed from a button only, and asks first. This is **Check for Updates**. The installed snp2le version is in
  the panel's result line at all times.
- **A headless convert for Auto Convert.** Not new machinery: the plugin's `params` and `commit` in headless mode
  (`PluginManifest.HasHeadlessForm`), with `format=vacask|ngspice` and an output path, return snp2le's include for that
  dialect. §5 calls it.

### 4.5 From snp2le's result to a circuitRF cell

snp2le builds one dialect-neutral circuit description (its IR) and writes every netlist from it. Its element kinds map
one to one:

| snp2le | circuitRF | |
|---|---|---|
| R (noisy or not) | `R`, with `Noise=off` where snp2le marks it noiseless | `Noise=off` is new: a resistor whose thermal noise is not counted by any engine. |
| C, L | `C`, `L` | |
| L–L coupling k | `Mutual` | |
| V of 0 V (a current sensor) | `IProbe` | |
| G (VCCS), E (VCVS) | `VCCS`, `VCVS` | |
| F (CCCS, controlled by a sensor's current) | `CCCS` | New component; with it, `CCVS` for symmetry. |

- **Ports.** The cell has one pin per Touchstone port, in file order, named as the S-parameter instance's pins are,
  plus the reference pin when the S-parameter instance has one; snp2le's ground is the cell's reference pin, not global
  ground, so a floating reference stays floating.
- **Universal models** are drawn by `NetlistSchematic.Build`, as a plugin's netlist already is (`plugins.md` §6.3). They
  are not meant to be read element by element, and the drawing says so in a note on the sheet.
- **Structure models** are drawn from a template (§4.6), so a coil reads as a coil.
- **The thermal-noise generator** is ordinary R, C and controlled sources, carried like the rest. Its resistors are the
  only noisy ones in a universal model. A structure model's resistors are its loss and are noisy, as snp2le has them.

**On noise as circuitRF already computes it.** In the native S-parameter and HB noise analyses an S-parameter block's
noise is computed from its S-matrix directly — a passive file's thermal noise, its ports' correlation included — not
from any fit. circuitRF's own rational fit (`SpiceFit=yes`) exists for time-domain runs and carries no noise. So the
native engines need no generator for an SnP; a VACASK or ngspice noise run does, which is what snp2le's thermal-noise
option gives.

### 4.6 Structure templates

A template is an ordinary `.csch` in the plugin repository's `templates/`, one per structure, drawn with every element the
structure can have; the plugin wires across a series element a fit lacks and deletes a shunt one (`inductor-pi.csch`,
`inductor-ct.csch`, `mim-cap.csch`, `balun.csch`, …), drawn by hand:

- Each element keeps snp2le's element NAME (`Ls`, `Rs`, `Cox1`, `Rskin1_h1_2`, …) and its value is a VAR of the same
  name — the name, not snp2le's display label, which repeats (both halves of a balun winding are `L_p`) — so the plugin fills values
  by setting VAR rows (`plugins.md` §7, `cell`), and the drawing never moves.
- Its Pins are named and ordered as the structure's ports.
- A fit with more segments or stages than its template draws (a wideband inductor of more than one segment, a line of
  more than two stages) falls back to the drawn netlist.

Ten drawings exist (one per structure, plus a lossless branch-line drawing, which wins for a lossless fit), drawn by
circuitRF's netlist drawing from that repository's `tools/make_template_netlists.py` and checked to extract back to the
same elements, nets and variables; they are redrawn by hand from there. Their contract and the table of optional
elements are in its `templates/README.md`.

### 4.7 Name, provenance, revert

- **Name.** Suggested from the file's stem, made a valid cell name; the instance name where the stem is taken or empty.
  Replace / New name when it exists, as every placement asks.
- **Provenance** in the `.ccell`: `derivedFrom: {kind: "snp2le", file, sha256, plugin, pluginVersion, snp2leVersion,
  options, fit: {order, rms, sigmaMax, noise}}`.
- **`check`** warns when `file`'s SHA-256 no longer matches: the cell was made from a file that has since changed.
- **Convert Again** reopens the plugin on the cell's recorded file and options and places over the same cell.
- **Revert to S-Parameters** puts an S-parameter instance on the recorded file back in the cell instance's place, by the
  same replace placement, run the other way.

### 4.8 What the command refuses

- An **active** file (`SnpModel.ActivityFor` measures the file): snp2le models passives. Refused with the measured σ_max.
- A **de-embedding** block, and an instance with a statistical or perturbation offset (`SnpPerturbation`): the cell would
  not be the instance.
- A file whose **noise rows** say it is not thermal: its noise would be lost. Allowed, with a warning saying so.

---

## 5. Auto Convert Touchstone

On a bench whose analysis runs on VACASK (or ngspice) with `SnpAs=snp2le`, each S-parameter instance — and each EM cell
run from its Touchstone — is written as snp2le's model for that dialect:

- The plugin's headless convert (§4.4) runs once per distinct file and option set, and its include is **cached** in the
  workspace's cache, keyed by the file's SHA-256, the snp2le version and the options. A second run of the same bench
  converts nothing.
- **Options:** universal, passivity enforced at 1.00, DC pin on, the file's whole band, snp2le's default order;
  **thermal noise on when the analysis computes noise** (`Noise=yes` on S-parameters, HB, oscillator; transient noise),
  off otherwise. A conversion that cannot carry the noise asked for refuses the run, naming the instance.
- **Reported:** every converted instance gets one note on the result, "VACASK ran snp2le's model of <instance>
  (order n, RMS error e, σ_max s)", and the same line in the run's messages, as `SpiceFit` labels its fits.
- **`SnpAs=fit`** writes circuitRF's own rational fit instead (today's `SpiceFit` realisation), noiseless and labelled
  so. **`SnpAs=refuse`** refuses the run naming each S-parameter instance, with the two other values in the message.
- **Key and precedence.** The cache is `results/touchstone-cache/<key>/` (the user's own folder for a bench in no workspace), keyed by the file's bytes, the
  plugin's and snp2le's versions, the dialect and whether noise is on. An unstated `SnpAs` is `snp2le`, except on a transient with `SpiceFit=yes`, where it is
  `fit`. Two analyses of one deck that disagree are refused by name. `mode` is not passed: universal is the plugin's default.
- **Without the plugin,** `SnpAs=snp2le` refuses the run with "Install the snp2le plugin, or set Touchstone to fit or
  refuse", never a silent fallback.

---

## 6. Changes proposed upstream

snp2le's author has offered to take changes that help it interoperate. None of these touches its fitting:

1. **A machine-readable result** — `--format json`: the IR (ports, elements with kind, nodes, value, label, noisy;
   couplings; `physical`), the values table, the structure key, and the fit's figures (order, RMS error, σ_max, noise
   state, notes). The plugin needs exactly this and nothing dialect-specific; any other tool can use it too. Without it
   the plugin calls the Python core directly, which ties it to internal function names.
2. **Machine-readable progress** — `--progress json`, one JSON object per line on stderr, so the panel's progress bar
   and Stop follow a long fit.
3. **The GUI as an optional extra** — `pip install snp2le` without its GUI toolkit and `snp2le[gui]` with it, so a
   headless install (a plugin, a build machine) does not pull in a GUI toolkit. A packaging change, and a breaking one
   for users who rely on the GUI arriving by default, so it is a question to put to the author rather than a PR.
4. **A file to open and a place to export** for its own window — `snp2le design.s2p --export-to <dir>` — so Open in
   snp2le can read back what the user exported (§6 item 4).

To VACASK's author, a question rather than a change: whether macOS (arm64 and x64) and Linux arm64 binaries could be
built alongside the existing packages. That would make §2.1's `ByHand` rows install rows.

---

## 7. CLI and MCP

| | |
|---|---|
| `circuitrf solver install vacask` / `uninstall vacask` | §2.1's recipes, as for ngspice. |
| `circuitrf solver` (and the MCP `solver` tool) | lists VACASK with its version and path. |
| `circuitrf tran|dc|sparam|hb|osc|ac <bench>` | runs the analysis on the solver its directive names; `--set` and directive overrides as today. |
| `circuitrf ac <bench>` | new verb, for the new analysis (§3). |
| `circuitrf netlist <bench> -o out.sim [--dialect vacask] [--analysis …]` | §2.8. |
| `circuitrf check <bench>` | under `Solver=vacask`, every refusal the translation would make, and with `SnpAs=snp2le` whether the plugin is installed and which conversions are cached. |
| `circuitrf explain <bench> --analysis A1` | the solver, the method, and each S-parameter instance's conversion. |
| `circuitrf plugin run <snp2le id> --set file=… --set mode=structure --set structure=inductor-pi -o <dir>` / `--place <ws> --replace-instance <path>` | the plugin's headless form, and the placement that replaces an instance. |

---

## 8. Validation

- **The deck.** Golden-text tests of the VACASK deck for a fixed set of benches (one per element-table row), and a
  refusal test per refused row. They need no VACASK.
- **Against VACASK itself,** skipped with a reason where VACASK is not installed (the fixture pattern), run in CI on
  Linux x64 where the recipe installs it:
  - a lumped two-port's S-parameters, native against `acsp`: complex VSWR 1.000 at every port and |ΔS| beside it;
  - an RC and an RLC transient against `tran`, on the output grid;
  - a diode and a BJT operating point against `op`;
  - a diode multiplier's HB against VACASK `hb` and against `pss`: harmonic powers within ±0.01 dB;
  - a hard-switched mixer: native HB at a high harmonic count against VACASK shooting, conversion gain within ±0.01 dB.
- **The cell.** For each structure template and for a universal model with and without the generator: the placed cell's
  native S-parameters against the file within snp2le's reported RMS error, and its native noise against kT(I − S·Sᴴ)
  of the cell's own S at every port.
- **The swap.** A schematic with an S-parameter instance, converted and placed: the same nets on every pin before and
  after, and one undo restores the original byte for byte.

---

## 9. Risks

- **The macOS build** depends on the package manager's toolchain, which moves under it. One pinned VACASK release, one
  pinned compiler revision, and the recipe's own log kept for a failed build.
- **VACASK is young** (0.3.x) and its options and output names may move. One pinned release, and its version in every
  result.
- **The universal model's size.** A many-port, high-order fit is thousands of elements; as a drawn schematic it is
  legible as a block only. As a cell it still simulates natively at the cost of its states.
- **snp2le's GUI dependency** makes the plugin install large until §6 item 3 is settled.
- **Two places a fit can come from** (`SnpAs=snp2le` and `fit`) give two answers on the same bench. Each result says
  which one it used.

---

## 10. Decisions taken

Settled (owner, 2026-12-20): **Touchstone conversion is a setting on the analysis** (`SnpAs`, V-6); the Settings
checkbox only chooses what a new card writes. **macOS gets a source-build recipe** (§2.1.1). **The structure templates are drawn first by
circuitRF** and redrawn by hand (§4.6). **Open in snp2le stays** (§4.2). **The plugin lives in its own repository**,
`circuitrf-snp2le` (2026-12-21; its releases would otherwise stand among circuitRF's), with no snp2le code in it (S-1). **S-parameter noise and oscillator phase noise on VACASK are v1**
(§2.3, brief VCK-6). **Found 2026-12-21: VACASK 0.3.4 has no `pac`, `hbnoise` or `pnoise`**, so the shooting small-signal sweep, harmonic-balance noise and the oscillator's phase noise wait for a VACASK that has them; S-parameter noise, S-parameters under drive (`hbac`) and transient noise are written.

---

## 11. Not here

- VACASK's own sweep, Monte Carlo and stored-solution warm starts (a later speed-up, §2.6).
- Reading a VACASK netlist into a circuitRF schematic.
- An S-parameter element inside VACASK.
- snp2le's fitting, its structures or its own window: changed only by its author.

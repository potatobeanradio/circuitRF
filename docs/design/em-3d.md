# circuitRF — 3D full-wave EM (FEM and FDTD) and thermal (design draft)

**Status:** Draft — rev 7, scoping only · **Date:** 2026-09-26 (rev 0: 2026-09-23, as `fem-3d.md`) ·
**Target:** **v2 at the earliest; parts of it are v3** (PRD §2, §17 v1.4). Nothing here is v1 scope and
nothing in v1 depends on it.

> **rev 0 → rev 1 (2026-09-24):** a second full-wave backend, **openEMS (FDTD)**, beside Palace (FEM),
> **chosen per setup by the user** over one solver-neutral 3D problem (§3, §4); the file renamed from
> `fem-3d.md` because it is no longer only about FEM. **Palace on Windows** worked through in detail
> (§7) — the goal is that no Windows user is shut out of an FEM solve. A **licence finding** that
> affects every Palace binary circuitRF would distribute, on any platform: ParMETIS (§2).
>
> **rev 1 → rev 2 (2026-09-24):** **circuitRF distributes no solver and no mesher** — Palace, openEMS
> and Gmsh are installed by the user and found the way the Verilog-A compiler is (§7.1). That removes
> the ParMETIS question for circuitRF, the GPL source-offer obligations, and the circuitRF-built
> Windows Palace; §7 is rewritten around what a user-installed Palace costs on Windows and how that
> cost is kept small.
>
> **rev 2 → rev 3 (2026-09-24):** user-facing text **names the solvers**, and circuitRF **offers to
> download and install them** from upstream (§7.2) — reporting a failed install verbatim, with remedies
> only for failures circuitRF's own installs have already met. **What it installs it can also
> uninstall**, so a user who no longer needs 3D EM gets the disk back — and **uninstalling circuitRF
> removes them too**, with a warning wherever the platform allows one.
>
> **rev 3 → rev 4 (2026-09-24):** **no new materials file** — the technology (`.ctech`) gains named
> materials, and a stackup layer that names one takes that material's values (§4.1a). **Bond wires in
> 3D** get a flat-bottomed **hexagonal** cross-section by default, perimeter-matched to the round wire;
> a **bond style per end** (wedge by default, or ball); a **wedge foot** that exists only in the 3D
> model, with a length parameter; and a **loop height defined the way assembly teams measure it** —
> from the bottom of the foot to the top of the wire at its apex (§6.6). **Headless authoring**: the
> 3D setup is written in the same documents as the planar one, whose reference pages now exist (§4.6).
>
> **rev 4 → rev 5 (2026-09-24), F0 only:** corrected where the spike refuted the text, nothing else —
> fragment provenance is an API feature and `.geo` recovers named objects by bounding box instead
> (§6.2, §6.4); CSXCAD's STL/PLY import is verified and a missing file is silent (§6.5); openEMS's
> energy end criterion cannot be met on a floating structure in an open domain (§3); a signal via
> through a reference plane is outside planar MoM (§1). Evidence: `em-3d-f0-findings.md`.
>
> **rev 5 → rev 6 (2026-09-26), F4 decided by the owner:** the editable 3D view is a **fourth cell view,
> "3D"**, in a **`.c3d`** document (`3d/` sub-folder), stored in the `.clay`'s integer DBU with a
> placement per object (§6.3). **F4 splits** (§10): **F4a**, a managed polyhedral modeller that draws and
> edits basic shapes with **no OpenCASCADE**, briefed as the third series
> (`docs/sonnet-briefs/brief-em3d-40-overview.md`); and **F4b**, OpenCASCADE added later as a capability
> **the user installs**, which unlocks booleans, rounded edges and STEP import (§6.2). §6.3's
> construction history is narrowed to a flat, ordered object list; §8.6's drag gate is restated for an
> in-process kernel. Open 3 is closed.
>
> **rev 6 → rev 7 (2026-09-26), material libraries decided by the owner:** §4.1a's *"no 3D materials
> file"* is narrowed. A technology may now **name `.cmat` material libraries** — JSON files holding
> records in exactly the schema of the technology's own `Materials` block — resolved relative to the
> `.ctech`, so a technology gives the same materials everywhere it is used and several technologies can
> share one library. Nothing else names a library: not the workspace, not a `.cem`, not a `.c3d`; they
> reach one only through the technology they already resolve. A name defined twice with different values
> is refused, never shadowed. A **generic library ships** with circuitRF, named by every shipped
> technology and copied into a new workspace (§4.1a). Briefed as
> `docs/sonnet-briefs/brief-em3d-53-materials-editor.md`.
>
> **rev 7 → rev 8 (2026-10-22), a third solver (the EMI series, `docs/sonnet-briefs/brief-emi-0-overview.md`):**
> **EMerge** (GPL-2.0-or-later, 3D **FEM** in Python) is added (§2a), and the two-solver framing becomes a **solver
> seam**: one descriptor per solver, one list of them, and nothing outside it naming a solver (§4). *Both* becomes
> **Compare**, any set of the installed solvers against a reference (§4.4). EMerge has no executable, so circuitRF
> drives it through a constant driver script in EMerge's own Python (§5.2), and installs that Python the way it
> installs every other solver (§7.1).

> **This is a dated survey of a fast-moving landscape — re-survey before building anything.**
> Every tool choice below reflects what the open-source ecosystem offered on the dates given, and is
> expected to be revisited months later, when the answers may differ. What was actually checked:
>
> | Tool | State surveyed | Re-check before relying on it |
> |---|---|---|
> | Palace | **v0.18.1** (released 2026-09-21; v0.16.1 Apr, v0.17.0 Jun, v0.18.0 Sep 2026), Apache-2.0, 23 contributors, source read directly on 2026-09-23 and again on 2026-09-24 for §7 | native Windows build? PML? thermal? config compatibility across versions? prebuilt binaries? still PETSc only through SLEPc (§7.4)? |
> | ParMETIS | Pulled in by Palace's superbuild whenever any sparse direct solver is enabled; its licence read directly on 2026-09-24 — **not open source for commercial use** (§2) | licence changed? Palace's superbuild able to omit it? |
> | openEMS | GPLv3; CSXCAD (its geometry library) LGPLv3; latest stable **v0.0.36**, with **v0.37.0 release candidates**; both ship **64-bit Windows builds** (2026-09-24; release dates not confirmed) | release cadence? MPI or GPU engine? STL/PLY import (§6.5)? |
> | Gmsh | GPL; used by every Palace example — **version not checked** | licence unchanged? a permissively licensed mesher now good enough to replace it? |
> | OpenCASCADE | LGPL-2.1 + exception — **version not checked** | any maintained C#/.NET binding (would remove the need for a native worker, §6.2)? |
> | Netgen / TetGen | LGPL-2.1 / AGPL, from general knowledge — not re-verified | — |
> | Avalonia GPU hosting | **12.0.3**: composition GPU interop (IOSurface/Metal, D3D11/Vulkan, DMA-BUF/Vulkan) and `OpenGlControlBase`, from Avalonia's own docs — not prototyped | still there? a built-in 3D surface? |
> | GPU API behind it | Metal/D3D/Vulkan direct, or WebGPU via wgpu (Silk.NET bindings) — general knowledge, not prototyped | maturity of .NET WebGPU bindings |
>
> Also worth a fresh search at revisit time: **other open-source 3D FEM electromagnetic solvers**
> (one with native Windows support or a permissive mesher would change §5 and §7), and
> **open-source thermal FEM solvers** (one that is embeddable would change §9's "write it" call).
> The *architecture* — solvers as external processes, circuitRF owning the document, the resolved
> expressions and the results — is meant to survive a change of tool; the tool names are not.

Companion to [`mom-engine.md`](mom-engine.md) (the 2.5D planar MoM arc) and
[`mom-wirebond-kernel.md`](mom-wirebond-kernel.md) (kernel W). Those remain circuitRF's EM solvers for
the geometry they fit. This document scopes what they cannot reach: **arbitrary 3D geometry solved
full-wave** — packages, lids and cavities, connectors and board transitions, stepped grounds beyond
what kernel W's conductor meshing covers — by the **finite-element method** or **finite-difference
time-domain**, at the user's choice, and, on the same geometry, **3D steady and frequency-domain
thermal** analysis from the channel under a FET's field plate down through die, attach, package,
board vias and heatsink.

---

## 0. The one-paragraph version

circuitRF writes no full-wave 3D solver. It drives three open-source ones as **external processes** —
the same arrangement as circuitRF's device workers, and for the same reasons: **Palace** (Apache-2.0,
MPI-parallel 3D **FEM**), **openEMS** (GPLv3, 3D **FDTD**) and **EMerge** (GPL-2.0-or-later, 3D **FEM** in
Python). All are fed from **one solver-neutral 3D problem** that circuitRF owns — named solids,
materials, ports and boundaries, every dimension a resolved number — and **the user picks the solver per
setup**, or compares several on the same geometry as a cross-check. The problem is lowered once per
solver: for Palace through **Gmsh** (GPL, run as a program) with its built-in **OpenCASCADE** kernel
(LGPL-2.1 + exception) to a tetrahedral mesh; for openEMS to CSXCAD XML and a rectilinear grid that
circuitRF generates itself; for EMerge to a data file its driver script builds the same OpenCASCADE
geometry from, meshed by EMerge's own Gmsh. OpenCASCADE stays circuitRF's
solid-geometry engine for the editable modeller and the viewer. circuitRF owns what it already owns
everywhere else: the human-readable design document, the expression engine that resolves every
dimension, the run service that turns results into Touchstone files and `DataSet`s, and the viewer.
**circuitRF distributes none of these programs**: the user installs them and circuitRF finds, checks
and drives them, as it already does the Verilog-A compiler. **No Windows user is shut out of an FEM
solve**: circuitRF drives a Palace installed in the user's own Linux subsystem, and openEMS runs
natively (§7). **Thermal is the one FEM circuitRF writes itself**, in C#, because steady heat
conduction is a scalar, symmetric-positive-definite problem an ordinary preconditioned
conjugate-gradient solver handles — and because its most valuable
output is not a picture but a **thermal network for the FET thermal node**, which only circuitRF can
consume.

---

## 1. What already exists, and where 3D starts

| Geometry | Solver today | 3D full-wave's role |
|---|---|---|
| Planar metal on a layered stack, vias | Planar MoM (kernels A–C) | Independent reference only — except a **signal via through a reference plane**, which planar MoM refuses (F0 case B), where 3D is the primary solver |
| Bond-wire arrays, overmold, stepped ground meshed as a conductor | Kernel W | Independent reference; the regression anchor kernel W already calls for |
| Leadframes, clips, stepped cavities, lids, connectors, board-to-package transitions | **None** — `mom-wirebond-kernel.md` lists "complex 3D metal" as where MoM's advantage erodes | **Primary solver** |
| Radiating structures — antennas on a board or package, far field | Planar MoM, for planar radiators only | **Primary solver** where the radiator is 3D; FDTD's PML fits (§4.3) |
| Heat flow die → heatsink | **None** | **Primary solver** (native C#, §9) |

MoM stays the default wherever it fits: its unknowns scale with conductor surface, FEM's and FDTD's
with the volume of everything including the air. 3D full-wave is added for the geometry MoM cannot
represent, not as a replacement.

---

## 2. Palace — what it is, measured against what circuitRF needs

Surveyed at **v0.18.1**, on 2026-09-23 — see the survey note at the top. ~78,000 lines of C++ of its
own, on a large numerical stack of open-source libraries: MFEM (discretization), hypre (the
auxiliary-space preconditioner for curl-curl problems), a parallel sparse direct solver (SuperLU_DIST,
MUMPS or STRUMPACK), SLEPc/PETSc or ARPACK (eigenproblems), libCEED, MPI. Nothing in that stack is
GPL — **but one piece is not open source for commercial use at all** (below).

**It has:**
- **Driven (frequency-domain)** with lumped ports, **wave ports** (a 2D port eigenproblem), Floquet
  ports, surface current sources; an **adaptive fast frequency sweep** (a rational reduced-order
  model — the answer to "how many frequency points").
- **Eigenmode** (cavity and package resonances), **electrostatic** (Maxwell capacitance matrix),
  **magnetostatic** (inductance matrix) — the last two are exactly package RLC extraction.
- **Adaptive mesh refinement** from a solution error estimate, for every problem type except
  time-domain driven. circuitRF therefore only has to produce a reasonable *initial* mesh.
- Boundaries: PEC, PMC, impedance, **finite conductivity** (a thin metal sheet need not be meshed
  through its thickness), first- and second-order absorbing, periodic; far-field extraction; lumped
  circuit synthesis from the fitted sweep.
- Input: one JSON configuration plus a mesh whose regions and surfaces carry integer **attributes**
  (Gmsh `.msh` among others). Output: CSV (`port-S.csv`, `port-V.csv`, `domain-E.csv`, …) and
  VTK XML field files.

**It lacks, and each is a design constraint here:**
- **No PML** — absorbing boundaries only. Radiating problems need a larger air box (or openEMS, §4.3).
- **No native Windows build** — its own documentation supports Windows only through a Linux
  subsystem, best effort, and publishes no binaries for any platform. §7.4 is how circuitRF meets it.
- **No mesher and no geometry** — every Palace example builds its mesh with Gmsh scripts (§6).
- **No thermal** (§9).
- **Configuration files are not compatible across versions**, by its own statement (§5.3).

**ParMETIS — a licence finding (2026-09-24).** Palace's superbuild builds ParMETIS whenever any
sparse direct solver (SuperLU_DIST, STRUMPACK or MUMPS) is enabled, and SuperLU_DIST is enabled by
default. ParMETIS's own licence permits free use by non-profit institutions and government agencies
for education and research; **anyone else may use it for evaluation only, and it may not be
redistributed without prior approval.** This does not touch a user who builds Palace themselves and
accepts those terms. It would touch **any Palace binary circuitRF itself distributed** — which is one
of the reasons circuitRF distributes none (§7.1). What remains is a sentence on the installation page,
so that a commercial user learns the terms before building rather than after.

---

## 2a. EMerge — what it is, measured against what circuitRF needs

Surveyed at **3.0.0b2** (2026-10-21), a pre-release, by building the 3D Eigenmode example's cavity in it
by hand (`brief-emi-0-overview.md` §2). A finite-element solver for the time-harmonic Helmholtz problem,
written in Python on NumPy/SciPy, compiled sparse solvers and Gmsh's Python module, GPL-2.0-or-later,
published on PyPI with compiled wheels for macOS, Linux and Windows x64.
circuitRF's recipes install the 3.0.10 release, and it is the only version circuitRF tests; what changed on the way is in
`src/Design/RESOLVED.md`, "EMerge 3.0.0" and "EMerge 3.0.10".

**It has:**
- **Driven** S-parameters with lumped ports and an **adaptive (rational-fit) frequency sweep**: the
  cavity's 801-point band from 10–13 solves.
- **Eigenmode**, by shift-invert about a search frequency: it returns modes on **both sides** of that
  frequency, so circuitRF drops those below it (`EmergeResults.FilterModes`).
- Surface impedance on metal, PEC/PMC, first-order absorbing faces, a far-field transform, and the same
  OpenCASCADE geometry calls Palace's `.geo` makes — so a kernel solid's B-rep is imported unchanged.
- **Interchangeable sparse solvers**, which decide its speed (`em-solvers.md` ▸ *Getting the most speed
  from EMerge*): a single-threaded default, multi-threaded ones, and on an arm64 Mac a GPU one.

**It lacks, and each is a design constraint here:**
- **No executable.** Its only interface is Python, so circuitRF drives it through a constant driver script
  of its own in a Python it provisions (§5.2, §7.1).
- **Wave ports and static problems**, as circuitRF needs them: a wave port is refused by name and is the EMW
  sub-series; electrostatic and magnetostatic stay Palace's.
- **A stable API.** 3.0 renumbered its solver enum and changed its far-field return and port API; the driver
  checks its version and warns on an untested one.
- **A multi-threaded eigensolver**: an eigenmode solve is one core whatever is installed.

**Measured against Palace** on the cavity: the mode within 1e-5, the driven notch at the same 5 MHz sample,
and the notch depth 1–1.6 dB deeper (EMI-8's open item, `src/Design/RESOLVED.md`).

---

## 3. openEMS — what it is, measured against what circuitRF needs

Surveyed on 2026-09-24. openEMS is a 3D **finite-difference time-domain** solver (the equivalent-circuit
FDTD formulation) in C++, GPLv3, with its geometry and material description in a companion library,
**CSXCAD** (LGPLv3). It is normally driven from Octave/Matlab or Python scripts that build a CSXCAD
model and write it out as **one XML file**, which the `openEMS` executable then runs.

**It has:**
- **Broadband results from one run.** A Gaussian pulse excites the structure; the port voltages and
  currents are recorded in time and transformed to the frequency domain, so a whole band comes out of
  a single simulation — FDTD's defining strength, and a different answer to "how many frequency
  points" from Palace's reduced-order sweep.
- **Absorbing boundaries: uniaxial PML and Mur** — the PML Palace lacks, and near-field-to-far-field
  transformation for radiation patterns.
- Lumped, microstrip-line and waveguide ports; a **conducting-sheet model** for thin lossy metal (the
  FDTD counterpart of Palace's finite-conductivity boundary); dispersive materials.
- **Cartesian and cylindrical grids, including multi-grid.**
- **Native 64-bit Windows builds**, published with its releases — the property Palace lacks.
- A SIMD, multithreaded engine. Output: port time series as text, field dumps as VTK or HDF5.

**It lacks, and each is a design constraint here:**
- **No mesher that circuitRF can use.** The mesh is a set of grid lines per axis, and in the usual
  workflow the user or a helper script in the scripting interface places them. circuitRF generates the
  grid itself (§6.5) — which is also why the FDTD path carries no GPL mesher at all.
- **Staircased geometry.** Every surface is snapped to the rectilinear grid. Manhattan board geometry
  aligned with the axes is exact; curves and diagonals (a bond wire's arc, a round via barrel, a taper)
  are approximated, and accuracy on them is bought with cells.
- **No adaptive refinement**; convergence is judged by the energy left in the domain (an end
  criterion such as −50 dB) and by re-running on a finer grid. **F0 found that energy criterion
  unreachable** for a structure whose conductors float in an open (absorbing) domain — a via
  transition's ground plane: a static field no port can drain and no absorber can remove keeps the
  energy constant (−0.4 dB after 38 ns), while the port signals are down 129 dB after 1 ns. The
  backend stops on the ports' own decay instead, and reads openEMS's exit code as meaning nothing:
  it is 0 whether or not the criterion was met.
- **No MPI or GPU engine** is listed; one machine's cores are the ceiling.
- **No eigenmode, electrostatic or magnetostatic solver** — the problem types that make Palace a
  package RLC extractor are FEM-only (§4.3).
- **Project health.** openEMS is largely the work of one maintainer, with an irregular release cadence.
  In its favour, its XML format has been stable for years — less version churn than Palace's.

---

## 4. Several solvers, one problem: the solver seam

The user's choice of solver is a choice of **backend**, not a second design. Everything the design means —
the geometry, the materials, which faces are ports, where the air ends — is written once; each solver sees
a lowering of it.

**A solver is one descriptor** (`Em3dSolverDescriptor`, `src/Design/Em3d/Solvers/`), and `Em3dSolvers.All` is
the list of them: Palace, openEMS, EMerge. The descriptor carries the solver's identity and spellings, its
method, its **capabilities** (the problems it solves, fields, a radiation pattern, SAR, a GPU, whether Gmsh
meshes for it), the programs it needs, and its plan and execute steps. Every question asked about a setup's
solver — can it run this problem, which programs must be found, what is its result called — is asked of a
descriptor or of the setup's `Em3dSolverChoice` (one solver, or Compare of several), never by naming a
solver. `SolverSeamTests` scans `src/` for a solver named anywhere else. A fourth solver is a descriptor, its
lowering and its tool rows, and no edit to the code that runs, compares or displays a result.

### 4.1 The solver-neutral 3D problem

The pivot is **not OpenCASCADE's output**: openEMS cannot take a B-rep, and Palace never sees one
either (it sees Gmsh's mesh). The pivot is circuitRF's own **resolved 3D problem** — the 3D
counterpart of the `EmProblem` the planar extractors produce:

- **Named solids**, each a construction object (extruded polygon, box, cylinder, sphere, swept wire,
  boolean result — §6.3), carrying a **material** by name from the technology (§4.1a);
- **named ports** — a port sheet or a pair of named faces, with its reference impedance and, crucially,
  its **reference plane** (§4.4);
- **named boundaries** — the air box and what each of its faces is (absorbing, PEC, PMC, symmetry);
- the **frequency range** and the quantities wanted (S-parameters, fields on named surfaces, far field).

Every number in it is resolved (the rule the circuit side already lives by — **elaborate first**), and
nothing in it names a mesh entity (§6.4). Tier A's generator (§6.3) produces it; Tier B's editor
(§6.3) is a way of authoring it.

| Backend | Lowering | Mesh |
|---|---|---|
| **Palace (FEM)** | problem → `.geo` script → Gmsh with OpenCASCADE → tetrahedral `.msh` + Palace JSON | Gmsh, then Palace's adaptive refinement |
| **openEMS (FDTD)** | problem → CSXCAD XML, written as text | rectilinear grid lines generated by circuitRF (§6.5) |
| **EMerge (FEM)** | problem → `problem.json` (pure data) + the constant driver `circuitrf_emerge.py` + the kernel solids' B-reps | Gmsh inside EMerge's process, sized by EMerge along metal edges |

### 4.1a Materials — the technology, extended, not a second file

**There is no separate 3D materials table.** A 3D problem takes its materials from the same `.ctech` the layout
and the planar solvers already read. *(rev 7: that technology may name `.cmat` material libraries —
see the end of this section — which are the same records in a file of their own, not a second table.)* The format grows; nothing is duplicated. Today a material exists
only as the four numbers written into each stackup entry (`Epsr`, `TanD`, `Mur`, `SigmaSm`), the
bond-wire metals are a list fixed in code (`src/WBond/Materials.cs`), and a `.wBond` carries its own
list beside that — three tables, none able to name a mould compound, a lid or a die attach, and none
carrying a thermal property. The technology gains:

- **`Materials`** — a list of **named** materials: εr, tanδ, μr, σ at 20 °C and its temperature
  coefficient (the pair `WireMaterial` already carries, and the 85 °C evaluation it already does),
  and for §9 thermal conductivity k (optionally k(T)), density and specific heat. Optionally a
  **direction-dependent εr** (xx/yy/zz) for laminates and crystalline substrates, which Palace accepts
  as a tensor. The shipped bond-wire metals — gold, aluminium, copper, silver — become entries in the
  shipped technologies rather than constants in code.
- **`StackupLayer.Material`** — a stackup entry may **name** one. **Decided: an entry that names a
  material uses that material's values**, for every solver, and its own four numbers are not read. An
  entry that names none keeps its own numbers, so every technology written before this reads exactly
  as it did. The editor keeps the entry's own numbers equal to the named material's (so an older build
  reading the file sees the same values), and `check` warns when a hand edit makes them disagree — an
  edited number that nothing reads must not pass silently.
- **`Bodies`** — 3D-only solids the stackup has no row for: mould compound, a lid, a die attach, a
  solder layer. Each names a material, the stackup entry it **sits on** and a thickness, and either
  the drawing layers that give its outline or none, meaning it covers the whole problem laterally (an
  overmold). A separate list rather than a new `StackupKind`, so an older build simply ignores it and
  the planar extractor, which must never see one, has nothing to skip.
- **Lateral extent.** The planar solvers treat every dielectric as laterally infinite; a 3D problem
  cannot. A dielectric entry extends to the board-outline drawing layer when the layout draws one, and
  otherwise to the air box in a 3D EM setup, or to the box round the drawn geometry when the layout is
  placed in a 3D view (`SlabLateralBound`). `PresentWithLayer` — "this film exists only where this mask is drawn" —
  was an approximation the planar extractor made as well as it could; in 3D it is simply true, and the
  film is extruded from the mask. `OpenWithLayer` is its inverse — "this dielectric exists everywhere
  except where this mask is drawn", a passivation's pad openings (PSV-2). Every 3D route subtracts the
  merged openings from the slab's lateral outline (`SlabLateralBound.Subtract`), so the slab stays one
  solid with hole rings or notches rather than relying on an air solid's overlap order; the planar
  extractor keeps the slab everywhere and notes the open fraction. The two ties are exclusive on one
  entry, and an opening resolves only as a drawing layer. A `Conformal` cover follows the metal (PSV-4): three
  disjoint solids, the coat on the floor of the metal's band away from the metal, a wall of the coat's thickness round
  each piece of metal (`SlabLateralBound.Inflate`, square corners), and the coat on the metal's top, each less the
  openings; the dielectric directly above it fills down into what they leave. Disjoint, so no backend's overlap order
  decides the shape.

**Wire metals resolve through the technology in a 3D setup.** A wire's `Material` is looked up in the
technology first. A name only the `.wBond` defines comes from the `.wBond`, which stays
self-contained for kernel W. A name both define differently is reported, and the technology's values
are used, for the same reason a named stackup material wins. Air is implicit: whatever no solid
claims inside the air box.

The fields are additive and nullable, following the pattern of every field the technology has
gained since the stackup existed (`SheetAt`, `Fill`, `PresentWithLayer`, `OpenWithLayer`), so there is no `FormatVersion`
bump. The generated reference page (`circuitrf reference technology`) describes them the day they
exist, with no page to write.

**Frequency-dependent materials (brief-sar-2).** A record may also state a Cole-Cole dispersion (`ColeCole`) or
target values at named frequencies (`DielectricVsFrequency`), as body tissues and phantom liquids need. A 3D problem
evaluates each such material once, before lowering, so every backend still receives constant εr and σ (with tanδ 0).
The record keeps its plain `Epsr`/`Sigma20` at the model's 1 GHz values for an older build, and `check` warns when they
disagree. The model, the frequency rule and the shipped `tissue-materials.cmat` are in [`sar.md`](sar.md) §4.

**Material libraries (`.cmat`) — rev 7, decided 2026-09-26.** A technology may name **material
libraries**: `MaterialLibraries`, a list of paths resolved against the `.ctech`'s own directory. A `.cmat` is
JSON — a `FormatVersion` and a `Materials` list in **exactly** the record schema above, read by the same
reader, unknown keys kept — so a record moves between a `.ctech` and a `.cmat` unchanged. It exists so that
custom materials (a mould compound, a plated finish, a lab-characterised laminate) can be written once and
shared by several technologies.

- **Only a technology names a library.** Not the workspace, not a `.cem`, not a `.c3d`: those reach a
  library only through the technology they already resolve. So one technology resolves identically in
  every workspace and every solver, planar included — its stackup entries, bodies and wires may name a
  library material, and it is resolved on read like any other named material.
- **The technology's own list stays.** A foundry's σ for its gold is process truth; a library adds names.
- **A name defined twice** — in the technology's list and a library, or in two libraries — is fine when the
  resolved values are equal and is a **`check` error and a refusal to load** when they differ. Nothing is
  silently shadowed. Between two *technologies* the §1j rule of the third series is unchanged (merge equal
  values, otherwise qualify `Name@technology`).
- **A missing or unreadable library is a refusal naming its path**, never an empty list.
- **A generic library ships** (decided 2026-09-26): `generic-materials.cmat`, an embedded resource (built:
  `src/Design/resources/technologies/`, BESIDE the shipped technologies, so their one reference spelling
  `"generic-materials.cmat"` is true in the assembly and in a workspace's `tech/` alike) of generic
  metals, ceramics, semiconductors and laminates with a cited `Source` on every record. Every shipped technology
  names it; New Workspace copies it beside the technology it copies, and the copy is the workspace's own file
  from then on — an upgrade never moves a result through it. Names it shares with a shipped technology carry
  identical values, so nothing is shadowed and no answer moves (brief-em3d-53 §8a).

### 4.2 What is shared and what is per solver

The setup document holds the neutral problem **plus one section per solver**, both kept, so switching
solver is picking a section and "run it in both" is one command, not a second setup.

| Shared (written once) | Palace section | openEMS section | EMerge section |
|---|---|---|---|
| Geometry, materials, ports, boundaries, frequency range, requested outputs | Initial mesh size fields and grading; adaptive-refinement tolerance and iteration cap; element order; sweep tolerance | Grid rules (maximum cell size in wavelengths, the thirds rule at metal edges, grading ratio); end criterion (energy decay in dB); maximum time steps | Largest element and edge size; element order; adaptive sweep, its tolerance and sample cap; adaptive mesh passes; saved fields |

A solver section left empty takes circuitRF's defaults for it, so a user who only ever runs one
solver never sees the other's settings.

### 4.3 When each is the right tool

This is the guidance the setup panel gives, not a restriction — a user may run either on anything.

| Problem | Better fit | Why |
|---|---|---|
| Board and connector transitions, Manhattan geometry on a stackup | **FDTD** | Aligned with the grid, so staircasing costs nothing; one run covers the band |
| Radiating structures, antennas, far field | **FDTD** | PML, and a small air box; Palace needs absorbing boundaries far away |
| Very broadband S-parameters | FDTD | One pulse, the whole band; Palace's adaptive sweep narrows this gap |
| Bond wires, curved and diagonal metal, round vias | **FEM** | Tetrahedra follow the surface; FDTD pays in cells for every curve |
| High-Q cavities, filters, package resonances | **FEM** | FDTD must ring down for a long time; Palace's eigenmode finds resonances directly |
| Package RLC extraction (capacitance, inductance matrices) | **FEM only** | Electrostatic and magnetostatic solvers; FDTD's time step is badly matched to near-DC physics |
| Fine features in a large volume | FEM | Adaptive refinement puts elements where the error is; one fine feature sets FDTD's cell size and, through the stability limit, its time step |

**The radiation pattern (brief-em3d-31, built 2026-09-26).** Both backends drive the planar kernel's own
`farfield` cubes through one solver-agnostic stage (`src/Engine/Mom/FarFieldStage.cs`), so nothing downstream
knows which solver made a pattern. openEMS: frequency-domain E/H dumps on a box 3 cells inside the PML and 1 cell
clear of metal, transformed by circuitRF's own surface integral (`src/Engine/Em3d/NearToFarField.cs`, a
conducting floor closed by image) — openEMS's `nf2ff` program was measured and not adopted (same answer to a
definition of radiated power, no faster, and a second program on HDF5 dumps). Palace: its own
`Boundaries.Postprocessing.FarField` (present in 0.18.1), which needs a closed absorbing box and lumped ports,
so a conducting floor or a wave port leaves a Palace run without a pattern and says so. Measured findings and
gates are in `src/Design/RESOLVED.md` §brief-em3d-31.

### 4.4 Compare — what agreement proves

**Compare** runs any set of the installed solvers that can solve the problem, in turn, on one generated
model, and differences each against a **reference** the user picks (Palace when chosen, else the first).
`"Solver3D": "Both"` in an existing file still means Palace and openEMS against Palace. Two discretizations
that share nothing numerically — tetrahedra in frequency, a grid in time — agreeing on one geometry is
strong evidence that each has converged; two FEM programs that share no code agreeing checks the solving
of the same method, and a third answer says which of two that disagree to doubt. Two limits keep that
honest:

- **It is a cross-check, not a reference.** Both backends read the same generated problem, so a bug in
  the Tier A generator appears identically in both and agreement cannot catch it. §10's validation
  rule stands: references are externally generated.
- **Ports decide whether the comparison is fair.** A lumped port in FDTD and one in FEM carry different
  parasitics, and an S-parameter is only defined relative to a reference plane. The neutral port
  definition (§4.1) states its reference plane explicitly and each backend de-embeds to it; without
  that, a user sees a few tenths of a dB between the two solvers and distrusts both.

The comparison is a first-class result: a comparison produces each solver's Touchstone file and one
difference `DataSet` (`<name>.compare_em.npy`) the Data Display can plot like any other. An eigenmode
comparison has no S to difference, so each solver's modes are its own result.

**The 0 Hz row is circuitRF's, not a solver's** (brief-emdc-0…2). No full-wave solver has a DC answer, so a driven
sweep's 0 Hz point is cut from the problem (`Em3dGenerationResult.WantsDc` records that it was asked for) and answered
once per run by `Em3dDcSolve` (`src/Design/Em3d`): steady conduction on a conductor-only Gmsh mesh, every port a
terminal pair as in EMDC-0 §3, S taken straight from the terminated solve. `Em3dDcRow.Prepend` puts that row at the
front of every leg's S group before its `.npy` and `.sNp` are written, so every solver's file carries the same row and
a comparison leaves 0 Hz out of its statistics. A refused solve (no Gmsh, a port with no DC meaning) is a warning,
never a refusal of the run.

### 4.5 Where results land

`EmRunService.ResolveSnpPath` is predictable so that a schematic's SnP reference survives a re-run.
With several backends on one setup, **the solver is part of the path** — otherwise the second run silently
overwrites the first — and a schematic's reference names which solver's result it uses. Re-running the
same solver still lands on the same path.

**The setup's Output name (`SnpOutputPathOverride`) decides every result file** (brief-cosim-pattern-1): `<name>.sNp`,
`<name>_em.npy`, `<name>.fields/` and `<name>.cemr`. A comparison puts each solver's token after the name. The run directory is a
working folder and does not follow it.

**What survives a run that fails.** The S-parameters, the pattern and the fields a schematic reads survive: they are staged and
renamed into place only when the run finishes (`EmResultStaging`). **A 3D field plot of the old run may not**, because the plots live
in the solver's run directory and each solver clears its own when it starts: Palace's `postpro/`, each openEMS port directory and
EMerge's `post/` with its result arrays. That is acceptable for working files, and `src/Design/RESOLVED.md` records exactly what each
clears and when.

### 4.6 Authoring it headlessly — the same documents, the same verbs

**The 3D problem of Tier A is not a new document to author.** It is generated from a layout
(`.clay`), a technology (`.ctech`) and wirebond designs (`.wBond`), and the setup that runs it is a
`.cem` — the planar setup, with a solver choice and one section per solver (§4.2). So a client (a
script, an agent on the MCP server) authors a 3D run exactly as it authors a planar one: **it writes
those files**, then runs `check`, `explain` and `em`. circuitRF's rule for every capability stands —
the format is the contract, and there are no per-primitive edit verbs (no `add-box`, no `set-port`),
because a verb that edits a document is a second writer that drifts from the first.

**What that needs already exists for 2D** (2026-09-24). `circuitrf reference` serves a generated
page for each format — every field, its JSON type, its default, and a whole example that was run end
to end when written — and the MCP server serves the same pages as resources:

| Topic | Format | Example on the page |
|---|---|---|
| `reference layout` | `.clay` | a 50 Ω microstrip through-line with an EM port at each end |
| `reference em-setup` | `.cem` | that line solved 1–10 GHz, ~5 s |
| `reference wbond` | `.wBond` | a two-wire gold array, and the `.cnl` that simulates it |
| `reference technology` | `.ctech` | (existing) |

Each 3D addition therefore lands on a page with no page to write: §4.1a's material fields on
`technology`, §6.6's wire fields on `wbond`, and the 3D setup's solver sections and ports on
`em-setup`. **What is genuinely new for 3D**, and belongs to F1/F1b:

- **3D ports.** A layout pin is a planar port. 3D adds lumped ports between two named objects and wave
  ports as sheets on the air box, declared in the `.cem` and referring to pins or named objects —
  never to a face index (§6.4).
- **A picture without a GPU.** A client cannot check a 3D model it cannot see. `render` on a 3D setup
  draws section views (XY at a stated z, XZ/YZ cuts) and an isometric outline as SVG, through the same
  Skia renderers every other `render` uses — not the GPU viewer of §8, which needs a window.
  Deterministic output, so a test can compare it byte for byte.
- **The size before the run.** `explain` on a 3D setup reports the resolved solids and their
  materials, the ports, and the mesh or grid size and time step each backend would use, so the
  refusal "this will not fit" or "this will take an hour" comes before the hour, not after it.

**Tier B's document (§6.3, F4) is the one real format-design problem**, and it carries one
requirement from the start: a client must be able to write a working construction history from its
reference page alone, which is the test the 2D pages above were held to. *(rev 6: that document is the
`.c3d`, and its reference page is generated as the `.clay` and `.cem` pages are —
`brief-em3d-41-the-3d-view-document.md` §5.)*

---

## 5. Why external processes, and not translations or libraries

### 5.1 Translating them to C# — rejected

Palace's 78,000 lines are the thin part. What makes it good is the stack beneath it: hypre's
auxiliary-space preconditioner, a parallel multifrontal direct solver, MFEM's high-order Nédélec
elements — millions of lines of C, C++ and Fortran with no .NET equivalent. CSparse.NET (single
threaded, no supernodes) cannot factor a 3D FEM system of useful size: 3D fill-in grows as
N^(4/3) in memory under the best ordering. A translation is years of work and a permanent fork of a
project that releases roughly every two months.

openEMS is smaller and FDTD is simpler, but it is **GPLv3**: a translation would be a derivative work
and could not enter an MIT codebase (PRD §15). Writing an independent FDTD engine from the literature
is possible in principle and is not proposed — openEMS's value is years of validated port, boundary
and material models, not the update loop.

The honest version of "write our own FEM in C#" is narrower, and is §9: yes for thermal, no for
full-wave.

### 5.2 Loading them as libraries — rejected

A library would share circuitRF's process with MPI, with solver `abort()`s, and with global state.
Both solvers are already programs — `mpirun -n N palace config.json`, `openEMS model.xml` — so the
worker *is* the solver executable and there is nothing to wrap. Process isolation is the property the
device workers are built on (`tools/DeviceWorkerExample/README.md`, "Why a worker is a separate
process"); it applies here unchanged, and it is also what makes a **remote** run (a Linux workstation,
a cluster) the same code path as a local one.

For openEMS the rule has a sharper edge: **its Python and Octave/Matlab interfaces are not used.**
They link the GPL engine and library into the calling process. circuitRF writes the CSXCAD XML as
text from the format, runs the executable, and reads the text and VTK/HDF5 files it writes — which
means circuitRF does the port post-processing itself (§5.3), the same arrangement §6.1 sets for Gmsh.

**A solver whose only interface is a language is driven by a separate-process DRIVER.** EMerge is a
Python package with no executable (brief-emi-0 D1), so circuitRF ships one constant program of its own,
`circuitrf_emerge.py`, writes it into the run directory beside its data file, and starts the user's
separately installed Python on it. What that program imports is loaded into ITS process, never into
circuitRF's, which is the property this section is about. `tests/Firewall.Tests` holds it: a script
under `src/` is a violation unless it is named in `SeparateProcessDrivers` with its reason, and every
script, named or not, is still scanned for a CSXCAD or openEMS import — openEMS's interfaces stay unused
whatever runs them.

### 5.3 The contract circuitRF holds

- **A short list of validated versions of each solver.** The user installs the solver (§7.1), so
  circuitRF cannot choose the version — it can only refuse one it has not validated. It writes input
  for the version it finds, checks the executable's version before every run, and refuses an
  unvalidated one **naming the versions that are validated**, rather than letting a silently-misread
  key produce a plausible wrong answer. The list is kept short: every entry is a writer to keep and a
  validation set to re-run. Palace embeds a JSON schema for its
  configuration; circuitRF's writer is tested against that schema for the pinned version. openEMS has
  no schema; its writer is tested against the pinned version's own parse of the XML.
- **circuitRF computes openEMS's S-parameters itself.** The engine writes port voltage and current
  time series; the transform to the frequency domain, the incident/reflected split and the
  normalization to the port impedance are circuitRF code in the numeric layer — the work the scripting
  interface otherwise does, written independently. It is small, and it is the right owner: the same
  code sees every port's reference plane (§4.4).
- **Results land where the planar EM run's land**, with the solver in the path (§4.5). Palace's
  `port-S.csv` and circuitRF's openEMS transform both become a `.sNp` and a `DataSet` like any other
  run. Field files are kept for the viewer (§8).
- **A run is a CLI verb before it is a button** (the rule `docs/design/cli.md` states for every run
  verb): `em` on a setup whose solver is 3D, with the backend chosen by the setup and overridable on
  the command line — or a sibling verb, decided when F1 is briefed. §4.6 leans towards `em`: the 3D
  setup is a `.cem`, and a second verb for the same document would split one format's runs in two.

---

## 6. Meshing and geometry — Gmsh and OpenCASCADE for FEM, circuitRF's own grid for FDTD

### 6.1 Gmsh as an external GPL tool (decided)

Palace needs a conforming tetrahedral mesh with every region and surface tagged. The candidates are
Gmsh (GPL), Netgen (LGPL-2.1) and TetGen (AGPL — excluded); writing a robust 3D tetrahedral mesher is
out of the question. **Gmsh is used, and only as a separate program:**

- circuitRF **writes a `.geo` script as text** and runs the `gmsh` executable on it. circuitRF never
  links Gmsh, never loads its library or its in-process API (Python, C, C++, Julia — all of which link
  GPL code into the caller), and never copies its source. Communication is files and a process exit
  code, which keeps the MIT core outside the GPL's reach (PRD §15).
- **Physical groups** in the script become Palace's attributes. The mapping from circuitRF object to
  group number is circuitRF's, written alongside the mesh.
- **Initial mesh only.** Palace's adaptive refinement converges the answer; circuitRF's job is a
  mesh that is valid and not wasteful — graded near ports and fine features, coarse in air.
- **Thin metal is a sheet**, carrying a finite-conductivity or impedance boundary, wherever its
  thickness is small against both skin depth scale and the neighbouring dimensions. This is the
  single largest mesh saving available.
- **The geometry is built once, then read.** The script runs its booleans with no `Delete`, saves the
  fragment's volumes as `built-<hash>.brep` with a `.map` naming them, discards the model and imports the file.
  Deleting a shape is the expensive part of a Gmsh boolean: it searches the whole model once per sub-shape, so
  the cost grows with the square of the outline count. A four-layer board with 28,028 outline points went from
  46 minutes of geometry to under 4, and nothing in this depends on the shapes being planar: wire bonds,
  spheres and imported B-reps pass through the same file. The hash covers only the statements that build
  the shapes, so a run that changes a frequency, a mesh size or a quality reads the file instead. A conductor
  is cut by nothing, since two overlapping voids leave the same space as two cut apart.
- **Gmsh is user-installed** and found like every other external program here (§7.1); circuitRF's
  installers carry no copy, so they carry no GPL source-offer obligation either. Gmsh publishes native
  builds for Windows, macOS and Linux, so it is not part of the Windows problem.

### 6.2 OpenCASCADE, as an external tool

OpenCASCADE Technology (OCCT) is a **library**, not a program — it ships no production command-line
tool (its Tcl test harness is not an interface to build on). It reaches circuitRF as an external tool
in two ways, one immediately and one later:

**Route A — through Gmsh (F1 onward, no new dependency).** Gmsh embeds OCCT as its
`SetFactory("OpenCASCADE")` geometry kernel. A `.geo` script therefore already has OCCT's solid
modelling: boxes, cylinders, spheres, cones, extrusion of arbitrary polygons, pipe sweeps along a
path (a bond wire), boolean union/difference/intersection, **fragments** (the operation that makes
touching solids share faces, which a conforming mesh requires), fillets and chamfers, and STEP
import/export. Choosing Gmsh means OCCT is already in the pipeline, out of process, at no additional
cost. Gmsh's fragment operation reports which output entities came from which input **only through
its API**, which circuitRF may not link; a `.geo` script gets the fragment's output list and no map.
F0 measured the substitute the first series adopts (`brief-em3d-0-overview.md` §1e): conductors made
voids and dielectrics made disjoint before the fragment, the fragment's output list read in input
order so each solid knows its volumes, and every surface recovered by a bounding-box
query against what circuitRF knows of it, counted against what it expected. It works, with caveats
that belong to the writer (`em-3d-f0-findings.md` Q5) — above all that OCCT's own boxes are loose on
curved faces, so the queries need `Geometry.OCCBoundsUseStl`. The background is the box minus every
solid in ONE multi-tool `BooleanDifference`. Cut one solid at a time, every step re-processes the
whole background with its cavities: on a ten-layer board that was 580 s of 650 s of geometry, and
8 s as one cut (brief-em3d-137). A planar extrusion's holes are wound like its outline
(`GmshGeoWriter.PlanarRings`): a clockwise hole in a cut with a second tool makes OCC empty the solid
it is cut from, which is how a solid's volume loses its tag.

The limitation is that Route A is **batch**: each edit re-runs `gmsh`. That is fine at mesh time and
for a read-only preview of generated geometry, and too slow and too coarse-grained for an interactive
modeler that must retessellate and hit-test on every drag.

> **rev 6 (owner, 2026-09-26): Route B is F4b, and it is optional.** Drawing and editing basic shapes —
> boxes, prisms, sheets, polylines, cylinders, polyhedra with planar faces, moving objects, faces and
> vertices, hierarchy — is done by a **managed polyhedral kernel** in circuitRF itself (F4a), with no
> OpenCASCADE and no native dependency. **OpenCASCADE is added in a later series as something the user
> installs**, found and installed the way the solvers are (§7.1, §7.2); installing it **unlocks
> booleans, rounded edges (fillets and chamfers) and STEP import**. Without it those commands are offered
> disabled, saying what enables them, and a document that uses them still opens: its operands draw,
> marked. How circuitRF's own worker program reaches the user alongside a user-installed OpenCASCADE is
> F4b's question. The text below predates that decision; where it says the worker ships in every
> installer, the user-installed direction above supersedes it.

**Route B — a geometry worker (F4, v3).** A small C++ program, `tools/geometry-worker`, links OCCT
and stays running for the life of a modelling session, spoken to over stdin/stdout the way the device
workers are:

- *build* — takes a **fully resolved** construction tree (numbers only; see §6.3) and returns, per
  face, a triangle tessellation tagged with the construction object it came from;
- *pick / measure* — hit-tests and distances against the exact solid, not the tessellation;
- *export* — writes a BREP or STEP file that Gmsh meshes (Route A's pipeline, unchanged), and a
  per-solid triangle surface for the FDTD lowering where CSXCAD's primitives cannot express a shape
  (§6.5).

OCCT's licence (LGPL-2.1 with an additional exception) allows linking it into this worker; OCCT is
shipped as shared libraries beside it, and the worker's own source is MIT. OCCT builds natively on
Windows, macOS and Linux, so — unlike Palace — the geometry worker can ship in every installer. It
is a **native dependency** in the CLAUDE.md sense and is agreed in principle (PRD §17 v1.4); the
build and packaging cost is measured when F4 is briefed, the way `tools/senior-worker`'s was.

**OCCT's role is the same whichever solver the user picks**: it is the modelling kernel of Tier B and
the source of the viewer's tessellation (§8). It is on Palace's meshing path and, for openEMS, only on
the path of shapes the neutral problem cannot state as primitives.

### 6.3 Where the geometry comes from

> The `.c3d` document's specification, and where constructs it does not hold yet would go, is
> `docs/design/c3d-format.md`.

**Tier A — generated from what circuitRF already holds (v2).** The layout (`.clay`), the
technology's stackup (`.ctech`) and kernel W's wirebond parameters already describe most package and
board geometry, and the planar EM extractors already turn them into an `EmProblem`. The 3D problem
(§4.1) is generated from the same inputs, on demand, exactly as kernel W generates a wire's 3D path:
each layer's polygons extruded through its stackup thickness, vias as prisms or cylinders, wire paths
as hexagonal (or round) sweeps with their feet and balls (§6.6), bumps as spheres or truncated spheres,
mould compound and lids from the technology's bodies (§4.1a).
**The user draws no solid.** Every dimension is already a resolved circuitRF value, so a parametric
sweep regenerates and remeshes per point with no new machinery. Tier A's vocabulary is almost exactly
CSXCAD's primitive set, so the FDTD lowering of a Tier A problem needs no OCCT at all.

> **rev 6 (2026-09-26): Tier B is the "3D" cell view and the `.c3d` document** (owner decisions,
> `brief-em3d-40-overview.md` §3). Its coordinates are the `.clay`'s integer DBU, with a placement
> (integer origin, ordered rotations, mirror) per object so that rotation never distorts geometry. Its
> default display unit comes from the cell's `.clay`, else the technology's; the user changes it with
> the layout editor's Unit combobox, which moves nothing. Without booleans there is no history to
> replay, so F4a's document is a **flat, ordered list of named objects**, construction order deciding
> overlap — after the rule that metal takes precedence over dielectric (§6.3a); a boolean (F4b) becomes an object whose operands are other objects. Dimensions become
> expressions in F4a's last brief, with VARs stored in the `.c3d` and linkable to the cell's
> parameters. *(Built, brief 51:)* a named dimension holds `{ "Expr", "Unit" }` beside its number — the
> unit stored so the display unit stays free — and resolves before any geometry (`C3dResolver`); a
> same-name VAR is LINKED by default and then takes the parameter's value, default included (owner
> decision D12 — deliberately not the schematic's order, `src/Core/RESOLVED.md`); an instance
> overrides a child's parameters in its own scope.

**Tier B — a 3D view the user edits (v3).** A new cell view holding a **construction history**:
named primitives and operations (box, cylinder, polygon extrude, sweep, boolean, fragment), each
dimension an **expression** in circuitRF's one expression engine, scoped by the cell's parameters
like every other view. The file is human-readable, as every circuitRF document is; its format and
extension are decided with F4. The rule the circuit side already lives by applies unchanged —
**elaborate first**: circuitRF resolves every expression and hands the geometry kernel numbers only,
just as the numeric layer never sees an unresolved parameter.

### 6.3a Overlap — metal takes precedence over dielectric (owner decision, 2026-09-26)

Where two solids overlap, one of them owns the region. **Metal always takes precedence over dielectric, whatever
order the two were drawn in.** A mould compound drawn over a die, a substrate drawn after the traces on it, a
dielectric block that swallows a pad: the metal stays whole and the dielectric loses the part the metal occupies.
Construction order decides only what the rule leaves open — two metals, or two dielectrics.

- **What is metal:** a conductor solid (`Em3dRole.Conductor`) and every sheet.
- **Air is not dielectric for this rule.** With no booleans (F4a), an air solid drawn after a metal is the only way to
  make a hole in it, and a plated via's bore is exactly that (R-em3d3-5d). So air keeps construction order against
  metal: an air solid drawn after the first metal ranks with the metals, in its own order among them; one drawn before
  every metal — the air above a layout's stack — ranks with the dielectrics. **To hollow a conductor with a filled
  bore** (a coax's dielectric inside its outer conductor) the fill states Role Air with its dielectric material: the
  role decides precedence, the material decides the physics. A dielectric-role fill drawn after an air bore does not
  fill it — a static priority cannot say both "metal over dielectric" and "this dielectric over that air over that
  metal"; F4b's booleans remove the need.
- **One rule, one place:** `Em3dPrecedence` (`src/Engine/Em3d`). openEMS's CSXCAD priorities (§6.5), the gmsh script's
  cut order (Palace, §6.2), the face boundaries layered above every solid, the section and isometric pictures' paint
  order, and the 3D view all read it; nothing re-derives it from `Order`.
- **Stated as a shift, not a renumbering.** The metal band's priority is its order plus the smallest amount that puts
  it above every dielectric — zero for every problem the layout generator writes, whose metals follow its substrates.
  A problem that already obeyed the rule therefore lowers to the same bytes it always did (the Palace and openEMS
  goldens did not move), and only a design with a dielectric drawn after a metal changes.
- **In the 3D view** every solid is drawn whole (the view does no booleans), dielectrics translucent, so a metal inside
  a dielectric already shows through it. What the rule adds is the COINCIDENT face — a pad flush with the substrate's
  top, a trace ending on the board edge: the dielectric's and air's triangles are drawn with a small polygon offset
  (`Scene3DDraw.Behind`, the depth bias on all three GPU backends and the same bias in the CPU picks), so the metal
  face wins the depth test and the pick instead of the two fighting pixel by pixel.

### 6.4 Naming — the problem every history-based modeler has

When a dimension changes, a solid's faces are rebuilt and their indices change. A boundary condition
stored as "face 17" silently moves to a different face. **circuitRF never stores a face or volume
index.** Materials, ports and boundaries attach to **named construction objects** (a solid, or a
named sheet drawn for the purpose — a port sheet, a radiation box face), and the mapping to solver
entities is rebuilt on every run: to mesh groups from what circuitRF knows of each object (in Route A,
bounding-box queries counted against expectation, §6.2 — not a fragment map, which `.geo` does not
expose; OCCT's `Modified`/`Generated`/`IsDeleted` history in Route B), and to CSXCAD properties by
name, since each named object becomes one or more named CSXCAD primitives. A named object that no
longer yields any face is a refusal naming the object, never a guess. A sheet is recovered from the
surfaces inside its own world bound; where one sheet's bound contains another's on the same plane, the
smaller is claimed first, so a claim never takes a face another sheet needed.

**An object that names no material is not in the problem** (3D editor round 2, 2026-09-26): the solver
ignores it, the run and `check` say so as a **warning**, and it neither sizes the air box nor gives a port
or a wire anything to land on. A half-finished design therefore still runs; only a design whose every
object has no material has nothing to solve, and is refused as such. An object naming a material its
technology does **not** define is different — a broken reference, not an unassigned object — and stays a
refusal.

### 6.5 The FDTD lowering and its grid

**Geometry.** Each named solid becomes CSXCAD primitives on a property named after it: extruded
polygons, boxes, cylinders, spheres, wires and curves cover Tier A. CSXCAD has **no booleans**; where
primitives overlap, the one with the higher **priority** wins the cell. A subtraction therefore
becomes a higher-priority solid of the surrounding material, and circuitRF assigns priorities from
`Em3dPrecedence` — metal over dielectric, then construction order (§6.3a) — so the FDTD result means what
the construction tree means, and the same thing Palace's cut order means. Shapes no primitive can
state (fillets, general booleans from Tier B) are tessellated by OCCT (§6.2) and read by CSXCAD as a
polyhedron from a triangle file. CSXCAD reads both STL and PLY (`PolyhedronReader`, verified at F0).
**A file it cannot open is not an error**: openEMS prints `Warning: No primitives found in property`
and solves without the solid, exit code 0 — so the backend checks the file itself before a run.

**The grid is circuitRF's to write, and it is the real work of this backend.** FDTD's accuracy is
decided almost entirely by where the grid lines fall:

- lines **on every metal edge**, and the **thirds rule** at the edge of a strip (lines placed one
  third inside and two thirds outside the edge, where the field singularity lives);
- a **maximum cell size** of a fraction of the shortest wavelength in each material;
- **smooth grading** — neighbouring cells differ by no more than a fixed ratio;
- **alignment**: every port and every thin sheet exactly on a line.

It is a one-dimensional problem per axis — collect the required lines, then fill and smooth between
them — so it is ordinary managed code in the numeric layer, MIT, testable headlessly, and the reason
the FDTD path has no mesher dependency. The count of cells it produces, and the time step the
stability limit then allows, are reported before a run starts; a grid that would not fit in memory is
a refusal naming the feature that set the cell size.

### 6.6 Bond wires in 3D — cross-section, feet and loop height

Kernel W treats a wire as a thin filament with a radius; its cross-section never appears. A 3D model
has to state one, and the shape of the wire where it lands on a pad decides whether the model can be
meshed at all.

**The cross-section: a flat-bottomed hexagon by default.** A regular hexagon with a flat top and a
flat bottom, swept along the wire with "up" held fixed, so the bottom face stays parallel to the pad
along the whole wire. That flat face is the point: a round wire resting on a flat pad touches it along
a **line**, and a line contact is the zero-thickness sliver that breaks a tetrahedral mesher (§12's
mesh-robustness risk, in its worst form). A flat face lands **face to face**, the pad and the foot
share a surface after the fragment operation, and the contact has a real area. **Round** stays
available per wire.

**Sizing — decided: perimeter-matched.** Above a few hundred megahertz the current in a bond wire is
confined to a skin a few microns deep (δ ≈ 2.7 µm in gold at 1 GHz and 85 °C, against a 12.7 µm
radius), so resistance is set by the **perimeter** the current flows around, not by the area. The
hexagon is therefore sized so its perimeter equals the round wire's, πd:

| Quantity | Round, diameter d | Perimeter-matched hexagon |
|---|---|---|
| side | — | πd/6 ≈ 0.524 d |
| height, flat to flat | d | (√3π/6) d ≈ 0.907 d |
| width, corner to corner | d | (π/3) d ≈ 1.047 d |
| perimeter | πd | πd |
| area | 0.785 d² | 0.712 d² (−9.3 %) |

The cost is stated rather than hidden: **the cross-section area is 9.3 % smaller**, so DC resistance —
and the low-frequency end of the transition, below about 200 MHz for a 1 mil gold wire, where the
current still fills the section — reads about 10 % high, and a thermal solve (§9) sees 9.3 % less
conduction along the wire. A polygon also crowds skin-regime current into its corners, which raises
its resistance somewhat above the equal-perimeter circle's; F0 measures that against a round wire of
the same length rather than assuming it small. The height, flat to flat, is not the diameter — which
is why the loop height below is defined on the wire's actual top and bottom surfaces, never on d.

**Bond style — per END: wedge (the default) or ball.** A wedge–wedge wire is the default and the
dominant case; a ball–wedge wire has a ball at its first bond and a wedge at its second.

- **A wedge end has a foot**: a horizontal run of the wire lying flat on the pad, its bottom face on
  the pad's top surface. **The foot exists only in the 3D model.** It extends from the wire's end point
  **outward, away from the loop**, along the plan direction of the wire's end, so the loop a `.wBond`
  describes is untouched and kernel W — which never sees a foot — is unchanged. Its length is a
  parameter, **the foot length**: how far the wire stays bonded to the pad or lead. A process default
  lives in the assembly rule file (`.wasm`, owner decision D2, 2026-09-25: a bond process is a
  property of the assembly line, and the `.wasm` is that line's own document), overridable per array
  or per wire. A starting default of about twice
  the wire diameter is to be checked at F0 against assembly data, not assumed.
- **A ball end lands vertically.** The wire meets the top face of the ball — a flattened sphere or a
  disc, its diameter and height again a process default in the `.wasm` — and either cross-section
  works there, because a vertical wire lands end-on, face to face. If the `.wBond` path does not
  arrive vertically, the 3D model adds the vertical neck; kernel W is again unchanged.

**Loop height — decided: the assembly definition.** In a 3D model, **loop height is measured from the
bottom of the foot — the top surface of the pad or lead it is bonded to — to the TOP surface of the
wire at its apex.** That is what an assembly team measures optically: the pad or lead height, then
the top of the wire. On feet at different heights it is measured from the lower one, as the bonder is
set up. It is the number a manufacturing specification states, so it is the number the most accurate
wire model accepts and reports.

It differs from wBond's own definition (§3.1a of `wbond.md`: the maximum minus the minimum z of the
wire's polyline, which kernel W reads as the filament axis) by about **one wire height** — the
apex's top surface lies half a height above the axis and the foot's bottom half a height below it. For
wBond's Grover-and-thin-wire approximation that difference is inside the model's own accuracy, and
wBond's definition is left as it is. When a 3D wire comes from a `.wBond`, its polyline is read as the
axis, each foot is placed with its bottom face on its pad, and the loop height the 3D setup reports,
and accepts as an override, is the assembly one.

**Where the new fields live.** Cross-section and bond style per end are per-wire fields in `.wBond`
(additive and nullable; absent means hexagon, wedge–wedge). Foot length and ball size are process
defaults in the `.wasm` (D2), the foot length overridable per array or per wire. **The ball/wedge designation was
removed from wBond on 2026-08-18 because nothing read it** (`src/WBond/LoopShape.cs`); it returns
here because the 3D generator does, and a `.wBond` written in between reads as wedge–wedge.

**A wire drawn in a `.c3d` (brief-em3d-50).** A `.wBond` belongs to one layout, so it cannot join a die pad
inside a placed cell to a lead in its package. A `.c3d` therefore has its own `Wire` object: an axis in the
document's DBU (world points — a wire has no placement, because it spans things that each have their own),
a diameter, a section, and a style and optional foot length per end; `Points` are the only truth about its
shape, as in wBond. Each end lies on its pad's top surface, and **the pad is looked up, not stored**: the
elaborated conductor whose top contains the end's plan point at the end's z, within 1 DBU, the highest where
tops stack. The wire then goes through the same resolution a `.wBond`'s wires do (`Em3dWires.Resolve`, split
from the `.wBond` reader and held byte-identical to it), so the same points give the same rings. When a pad
moves, the wire keeps its points and elaboration refuses it by name and end — re-routing it silently would
change its inductance — and *Re-Seat Wire Ends* is the explicit vertical fix. The loop height typed when
drawing is the assembly one above, solved against the resolved solid, so the number typed is the number
measured. Its foot length and ball size resolve as a `.wBond`'s do less the array level: the end's own field,
then the `.wasm` the workspace's `DefaultAssemblyRef` names, then built in (no `.ctech` states a bond value).

**A row of wires (3D editor round 4).** A drawn wire may carry an `Array` — a `Count` and a `Pitch`
vector — and is then that many identical wires, each moved one more pitch from the drawn one. It is one
object to edit (Array… on one wire sets it; the Properties Inspector edits the number of wires and the
pitch, either as an expression) and N wires to the solver: each element is resolved on its own, named
`w1[k]`, and refused by that name when its ends miss a pad. It is one-dimensional, unlike an instance's
three-count array, because a bonded row is a number of wires and a pitch — and the vector pitch lets the
row run along a die edge that is not an axis.

**For openEMS** the hexagon becomes a polyhedron (circuitRF generates the mitred prisms itself; it
does not rely on a sweep in CSXCAD). Where the grid's cells are much larger than the wire, the
cross-section is below the grid's resolution and the backend models the wire as a thin conductor with
the matched perimeter; the viewer shows which was done (§8.5).

---

## 7. Where the solvers come from, where they run — and Windows

### 7.1 circuitRF distributes no solver and no mesher

**Palace, openEMS, EMerge and Gmsh are installed by the user, never shipped by circuitRF** — no binary in an
installer, no image, no first-use download, on any platform. This is the arrangement circuitRF already
has for the Verilog-A compiler (`VerilogACompilerDiscovery`, `src/Core/RESOLVED.md`), and it is
adopted for the same reasons, plus two of its own:

- **Licences stay the user's and upstream's, not circuitRF's.** Starting a separately installed
  program, handing it circuitRF's own files and reading what it writes is use, not derivation or
  distribution — the position `src/Core/RESOLVED.md` records for the compiler. circuitRF takes on no
  GPL source-offer obligation for openEMS or Gmsh, and **the ParMETIS restriction (§2) never reaches
  circuitRF**, because circuitRF redistributes nothing. `THIRD-PARTY-NOTICES.md` gains no entry.
- **No build farm.** No per-platform solver builds, no carried patches, no re-validation of a
  circuitRF-made binary at every Palace release — each of which the native Windows route would
  otherwise have required.
- **circuitRF works without them.** With none installed, every 3D run is a refusal and nothing else
  changes — schematic, planar EM, HB, loadpull and thermal (§9, managed code) are untouched.
- **EMerge's Python environment is the same arrangement, not an exception to it.** EMerge is a Python
  package, so what the install assistant installs for it is a whole environment: `uv` (a single static
  binary, checksummed) provisions its own CPython and a virtual environment inside the solver home, and
  installs a hash-locked set of wheels into it. No system Python is read, needed or changed, nothing is put
  on `PATH`, and uninstalling is deleting the home. Discovery takes that environment's interpreter, or one
  the user names in Settings or `CIRCUITRF_EMERGE` — **never a Python from `PATH`**, which is far more likely
  to be the user's own environment than one meant for circuitRF. The faster sparse solvers it builds on an
  arm64 Mac are built there from their upstream source, and circuitRF redistributes nothing.

What circuitRF does instead is make a user-installed solver **easy to point at and impossible to
misuse**:

- **Discovery, in the compiler's order:** a path the user names in Settings, then an environment
  variable, then `PATH`, then the handful of directories a GUI-launched process cannot see through
  `PATH` (the finding `src/Core/RESOLVED.md` records for the compiler: a Finder-launched app's `PATH`
  holds only the four system directories). **A named program that does not work is reported, never
  silently replaced** by one found elsewhere. The candidate command names live in one list per tool,
  the only place in circuitRF that names it. *Built in brief-em3d-24:* the full order is Settings, the
  environment variable, **a copy the install assistant installed** (read from its install record, and
  only once that record exists), `PATH`, the default directories, Spack's install database, then
  **conda environments** (`$CONDA_PREFIX/bin`, and `envs/*/bin` under the conda installers' default
  folders) — the route that picks up a community Palace package with no circuitRF change.
- **Version check before every run** against the validated versions (§5.3). An unvalidated version is
  a refusal naming the versions that are validated — for Palace this matters, because its
  configuration changes meaning across versions.
- **A capability probe, not just a version string.** Palace built without an eigensolver cannot solve
  wave ports; circuitRF finds that out at setup time and refuses a wave-port setup by saying so, rather
  than letting the solver fail minutes into a run. *Decided in brief-em3d-23:* at 0.18.1 no build lacks
  an eigensolver (CMake refuses to configure without SLEPc or ARPACK), so the eigenmode probe is a dry
  run; what a build CAN lack is **GSLIB**, which a wave port's voltage path — and so its impedance —
  needs and which only a run reaches, so the wave-port probe adds a one-element solve (0.2 s). A user-built Palace can be configured in ways a shipped
  one never would be, so this check earns its place.
- **An install assistant** that downloads each program from its own upstream source and runs its
  installer on the user's request (§7.2) — and an installation page per platform for anyone who
  would rather do it by hand, both kept current with the validated versions. A Settings row per tool
  shows what was found, where, which version, and how.
- **The licence note is the user's to read, and circuitRF puts it in front of them.** Palace's default
  build includes ParMETIS, whose terms allow commercial use for evaluation only (§2). A user who
  installs Palace accepts those terms directly; the assistant's consent step and the installation page
  both say so in one sentence rather than leaving a commercial user to discover it.
- **The solvers are named.** Unlike the Verilog-A compiler, whose dialogs, refusals and doc pages
  name no product, circuitRF's user-facing text names Palace, openEMS and Gmsh (owner's call,
  2026-09-24): an assistant that installs three separate programs, and a page that tells a user how
  to install them by hand, cannot be written without their names. The candidate command names still
  live in one list per tool.

The alternative — a circuitRF-distributed Palace — was set aside (owner's call, 2026-09-24) for the
cost it carries: a ParMETIS-free rebuild on every platform, a native Windows port to maintain, and a
release per upstream release. The saving has a price, and it is paid in installation effort, mostly on
Windows (§7.4); the assistant (§7.2) is how circuitRF pays most of it on the user's behalf.

### 7.2 The install assistant

**circuitRF offers to install the solvers; it does not ship them.** Offered from the refusal a 3D run
gives when a solver is missing, and from the solver's Settings row: *Install Palace…*. With the user's
consent, circuitRF downloads the program **from its own upstream source** — openEMS's and Gmsh's
published archives, Palace through its package manager (Spack today; a binary package once one exists,
§7.4) — and runs the upstream installer or build. The bytes come from upstream, under upstream's
licence, onto the user's machine at the user's request: circuitRF still redistributes nothing (§7.1).

- **Consent names what will happen**: the program and version, where it comes from, where it will go,
  roughly how long it takes (for a from-source Palace build, hours — said up front), how much disk it
  needs, and the licence note (§7.1). Nothing is downloaded before the user says yes.
- **It installs per user**, under circuitRF's per-user state (`AppDataRoot`, the home the compiled
  Verilog-A models already have), never into a system directory and never needing administrator
  rights — except for the one step circuitRF cannot do for a Windows user, enabling the Linux
  subsystem (§7.4), which it explains and does not attempt. On Windows, Palace is installed into the
  user's own Linux subsystem distribution, inside its Linux filesystem.
  *Built in brief-em3d-24:* `<state>/solvers/<tool>/<version>/`, one self-contained home per validated
  version, Palace with its own Spack clone, configuration, caches and install tree inside it. **On macOS
  the state directory is `~/Library/Application Support/circuitRF`, and autotools will not build under a
  path containing a space** (`configure: error: unsafe srcdir value`, measured) — so where the state
  directory's path has whitespace the solvers go to `~/.circuitRF/solvers` instead. A redirected state
  directory is never escaped.
- **A downloaded archive is verified** against the checksum upstream publishes, where it publishes one;
  where it does not, the installation says so rather than implying a check it did not make.
- **It runs in the background, with progress and cancellation**, on the same `RunControl` the EM runs
  use: a day-long build must not hold a window hostage. Cancelling leaves nothing half-installed where
  discovery would find it.
  *Built in brief-em3d-24:* a home counts only once its `install.json` exists. An upstream archive is
  built in `<home>.partial/` and renamed into place; **a source build cannot be renamed** — Spack and
  CMake write every library's absolute path into the binaries (measured on F0's Palace) — so it is
  built in place and published by writing its record last. Whatever an earlier attempt left is removed
  at the next attempt.
- **What it installed is what discovery finds.** On success circuitRF names the installed program in
  the tool's Settings row, runs the version and capability checks (§7.1) against it at once, and
  reports the result. An install is not called a success until those checks pass.
- **Recipes are data, per validated version.** The commands for each tool, version and platform live in
  one versioned recipe file, not in code, so adopting a new validated version (§5.3) is a recipe edit
  and a validation run.

**When an installer fails, circuitRF reports it — and does not try to be clever.** The report says
which step failed, gives the upstream tool's own output **verbatim** (the line that failed is the whole
value of a build error, the rule circuitRF already follows for Verilog-A compiler diagnostics), and
keeps the full log at a path it prints. It does not silently retry, switch recipes, or patch anything.
Where the failure matches one **circuitRF's own installs have already met**, the report adds that
case's known remedy — a missing build tool in a fresh Linux distribution, a build started on the
mounted Windows drive, a checksum failure from an unreliable dependency mirror (reported upstream as a
transient that clears on retry). That table of known failures is **learned, not guessed**: it is
seeded by installing each solver several times on each platform during F0 (§10), and grows from
failures users report. A failure it does not recognize is reported as unrecognized, with the log, and
nothing more.

**What the assistant installs, it can uninstall.** A user who no longer needs 3D EM gets the disk
back — and a from-source Palace build, with the package manager's downloaded sources and build cache
beside it, runs to gigabytes.

- **Only what circuitRF installed.** Every install writes a record of what it put where; uninstall
  removes exactly that and nothing else. A solver the user installed themselves — found on `PATH` or
  at a path named in Settings — has no Uninstall action at all, and circuitRF never deletes it. The
  Settings row says which kind each tool is: *installed by circuitRF* or *found at …*.
- **On Windows**, Palace was installed into a circuitRF-owned directory inside the user's Linux
  subsystem distribution; uninstall removes that directory. The distribution itself is the user's and
  is never removed, and neither are system packages the user installed on circuitRF's advice (the
  build tools of §7.4) — the confirmation says those remain and are the user's to remove.
- **The confirmation shows the space it will free**, measured, before anything is deleted. Removal
  is permanent; getting the tool back is a reinstall — for Palace, the same hours-long build — and the
  confirmation says so.
- **"Remove all 3D solvers"** is one action for the user who is done with 3D EM, beside the per-tool
  ones.
- **Refused while in use**: a solver that a run or an install is using is not removed from under it;
  the refusal names what is using it.
- **Documents are never touched.** Setups, meshes, Touchstone results and field files live in the
  user's workspaces, not in the per-user folder, and uninstalling a solver leaves every one of them.
  Afterwards a 3D run is a refusal offering *Install…* again, exactly as before the first install.
- **Superseded versions are not left behind silently.** When the assistant installs a newly validated
  version (§5.3), a circuitRF-installed older version is listed with its size and offered for removal,
  rather than accumulating unseen.

**Uninstalling circuitRF uninstalls the solvers it installed — with a warning, wherever the platform
lets circuitRF give one** (owner's call, 2026-09-24). The warning says the solvers will be removed and
that reinstalling circuitRF later means reinstalling them — for Palace, the hours-long build again.
Whether circuitRF can give that warning depends on how the user removes it, and circuitRF's packages
are removed four different ways:

| How circuitRF is removed | Can it warn? | Can it remove the solvers? |
|---|---|---|
| **Windows `.msi`**, from the system's Apps list | **Not reliably.** Windows runs an MSI uninstall with its reduced interface — a confirmation and a progress bar, not the package's own dialogs — and a silent uninstall by an administrator shows nothing at all. | **Partly.** A perMachine uninstall runs elevated as the system account, which cannot reach the user's per-user folder or their Linux subsystem, where Palace lives. |
| **macOS**, the app dragged to the Trash | **No.** No circuitRF code runs when an app is trashed. | **No.** |
| **Linux `.deb`**, through the package manager | **No.** Removal is non-interactive by Debian convention. | **No.** Its removal script runs as root, and Debian policy forbids a package from touching users' home directories. |
| **Linux `.tar.gz`**, `install.sh --uninstall` | **Yes** — circuitRF's own script, run by the user. | **Yes.** |

So the design is:

1. **No in-app *Uninstall circuitRF…* command.** One shipped (brief-em3d-25) and was withdrawn
   (owner's call, 2026-09-26): no ordinary application uninstalls itself from its own Help menu —
   users remove an application the way their platform removes applications. The removal of the
   solvers on their own is Settings ▸ Solvers (*Uninstall …* per tool, *Remove all 3D solvers*), which
   is where the warning below sends a macOS or `.deb` user who wants the space back.
2. **On Windows, the Apps-list uninstall runs circuitRF's own warning and solver removal**, then the
   MSI uninstall (`circuitRF.exe --uninstall`). The perUser layout already
   has a stub `circuitRF.exe` that never changes (`packaging/windows/circuitRF.wxs`); the uninstall
   entry Windows shows points at it, and the stub runs the MSI uninstall after the warning. This is
   the ordinary Windows pattern for an application that must ask something on uninstall, and it is a
   packaging change to design with the scripts; perMachine gets the same treatment through the
   installed executable.
3. **An upgrade never removes the solvers.** A perMachine install is updated by running a newer `.msi`
   — updates there are notify-only (`circuitRF.wxs`) — and Windows Installer's major upgrade works by
   uninstalling the previous version first. Anything attached to uninstall runs only on a real removal,
   never inside an upgrade; otherwise every update would delete a day-long Palace build. The same holds
   for the perUser updater's version swap and the macOS bundle exchange, which are not uninstalls and
   must never be treated as one. This is a gate, not a note: an upgrade that removes a solver is a bug.
4. **Where no warning is possible — the Trash on macOS, the package manager on Linux — the leftovers
   are made useful, not hunted down.** The solvers stay in the per-user folder with their install
   record; a later reinstall of circuitRF **finds them and uses them without reinstalling**, and their
   Settings rows still carry *Uninstall*. The installation page and the Settings page say so, and
   say that *Remove all 3D solvers* before removing circuitRF is how to get the space back.
5. **An uninstall reaches only the account running it.** On a shared machine, solvers another user
   installed stay in that user's folder; the warning says so, and each user's own *Remove all 3D
   solvers* is how they go.

**A headless spelling** is part of the design, as it is for every capability here (`docs/design/cli.md`):
a build machine installs — and uninstalls — a solver the same way the GUI does, from the same recipe
and the same install record. *Decided in brief-em3d-24:* one verb with nouns, `circuitrf solver list` and
`circuitrf solver install <tool> [--yes]` (owner decision D1), calling the same
functions the Settings rows call; brief-em3d-25 added `circuitrf solver remove <tool> [--version <v>] [--yes]`
and `solver remove --all [--yes]` (`SolverUninstaller`). `docs/design/cli.md` §22. *Decided in brief-em3d-25:*
the Windows Apps-list routing hides the MSI's own entry (`ARPSYSTEMCOMPONENT`) and writes one whose
Uninstall runs `circuitRF.exe --uninstall`, because Windows never reads an MSI entry's
`UninstallString`; the solver removal is the application's, so the `.wxs` carries no removal-time custom
action for an upgrade to trip. On Linux the tarball's install root IS the per-user folder, so
`install.sh --uninstall` removes only what it laid down and never the directory wholesale.

### 7.3 Locations

| Location | Platforms | Notes |
|---|---|---|
| **Local, native** | Palace: Linux, macOS. openEMS and Gmsh: all three | The user's own install, found by §7.1's discovery. |
| **Local, the user's Linux subsystem** | **Windows**, for Palace | circuitRF drives a Palace the user installed inside it (§7.4). |
| **Local container** | Windows, macOS, Linux | An image the user builds or obtains (Spack generates container recipes); for build machines more than desktops. |
| **Remote host** (SSH) | any client | Mesh and configuration go out, CSV and fields come back. The route for problems a laptop cannot hold (§7.5). |

Every location runs the same input files, so a result does not depend on where it was computed.
**Automatic** is the default setting: it uses the first location that is available, in the table's
order, and when none is, the refusal names the one action that would make one available.
*Built in brief-em3d-26:* the setting is Palace's alone and shown on Windows only — *Automatic*,
*Native*, or *Linux subsystem: &lt;distribution&gt;* (`PalaceLocation`, stored as `em3d_palace_location`).
A path named in Settings or in `CIRCUITRF_PALACE` still outranks every location. The container row is
not built. The remote row is built for Palace, EMerge and openEMS (brief-em3d-145, §7.5), and it is never
part of *Automatic*: a run goes to a host only when Settings ▸ Remote or `--host` says so.

**openEMS and Gmsh pose no location problem** — both publish native builds for Windows, macOS and
Linux, so on every platform installing them is downloading an archive and, at most, naming it in
Settings.

### 7.4 Windows and Palace

This is the one place the rule costs something, and the design's job is to make that cost as small as
it can be without circuitRF distributing anything.

**What circuitRF does: drive the user's own Linux subsystem.** Palace's maintainers recommend the
Windows Subsystem for Linux to Windows users. circuitRF treats a Palace inside it as a first-class
location:

- it **finds** it — lists the user's distributions and runs §7.1's discovery inside each, so a user who
  installed Palace in the subsystem configures nothing on the Windows side;
- it **stages the run inside the Linux filesystem**, not on the Windows drive the subsystem mounts,
  where file access across the boundary is slow: mesh and configuration copied in, `port-S.csv` and
  the requested field files copied out, large field files only when the viewer asks for them;
- it **checks memory against the subsystem's**, not the machine's — the subsystem's virtual machine
  gets a fraction of host memory by default — and a refusal names the setting that raises it;
- compute inside the subsystem runs at close to native speed, so the cost is the file transfer the
  staging above keeps to inputs and results.

*Built in brief-em3d-26* (`src/Design/Em3d/Wsl/`; every gate runs against a fake `wsl.exe`, and the
runs on real Windows are the owner's, logged in `testdata/em3d/f0/README.md` §Install):
- **One door.** Every question goes through `wsl.exe -d <name> [--cd <dir>] --exec <program> <args>`,
  an argument list; the two shell strings are constants (the login-shell `command -v`, and the
  process-group wrapper). `wsl -l -v` is UTF-16LE when redirected and is decoded as such.
- **Discovery inside** each WSL 2 distribution, in `wsl -l` order: circuitRF's own home
  (`~/.circuitrf/solvers`), Spack trees, conda, then a login shell's `PATH`. The first distribution with a
  VALIDATED Palace wins. Version and capability probes run inside; the capability cache key carries the
  distribution. A WSL 1 distribution is refused, naming `wsl --set-version <name> 2`.
- **A run** stages `model.msh` and `config.json` into `~/.circuitrf/runs/<run key>/` through the
  `\\wsl.localhost\` share, runs Palace there under the Spack-linked `mpirun` beside it on the
  SUBSYSTEM's physical cores, and copies back every CSV and every `palace.json`. Any requested field
  directory comes back only AFTER the results are published, as one `tar` stream on wsl.exe's standard
  output (the share copy is the fallback), counted in MB on its own stage. Its memory check uses `free -b` inside and names `.wslconfig`'s `memory=`, with a value from the
  HOST's memory (less max(2 GB, ¼)), and only where that value would make the run fit; the file is the
  Messages row's reveal link (`EmRunResult.MessageFiles`), printed after the sentence by the CLI.
- **Cancelling** signals the process group a constant `setsid -w` wrapper leads (TERM, then KILL after
  5 s), because killing `wsl.exe` leaves every Linux process it started running.
- **The install** runs brief 24's Linux recipe inside the distribution through an install TARGET, the
  same installer code natively and inside, and mirrors its record on the Windows side under
  `<state>/solvers/wsl/<distro>/`.

When the subsystem is missing, the refusal says which of its two preconditions is missing
(virtualization in firmware, or the Windows feature, which needs administrator rights once) and what
enables it. Some managed corporate machines forbid both; there, remote (§7.5) and openEMS (§4.3) are
what remain.

**What installing takes, today: a build from source.** No binary package of Palace exists for any
platform as of 2026-09-24. Palace's documented install is **Spack, which compiles the whole stack from
source** — reported in Palace's issue tracker as taking most of a day inside the Linux subsystem, and
in that report ending in a build failure. That is the real gap, and it is **not Windows-only**: a
macOS user installs the same way. The install assistant (§7.2) runs that build for the user, inside
their own distribution and its Linux filesystem, with the preconditions that trip people up checked
first (the build tools a fresh distribution lacks; building on the mounted Windows drive, which is
where the failed report was building). It shortens the user's part to one consent and a wait; it does
not shorten the build.

**What closes the gap without circuitRF distributing anything: upstream packages.** A community
package-manager recipe for Palace (conda-forge) is open and awaiting review, **linux-64 only**, at
v0.18.1. Once it lands, installing Palace inside the Linux subsystem is a binary package install —
minutes, not a day — and the installation page switches to it. It is the lever with the most reach,
so it is where circuitRF's effort on this problem goes: helping that recipe land, then extending it
to macOS and, eventually, a native Windows variant. Contributions upstream are not distribution by
circuitRF; the binaries are the package manager's, under its terms.

**A native Windows Palace is an upstream matter, and more feasible than it was.** In 2023 the stated
obstacle was PETSc, then used for all of Palace's complex-valued linear algebra. Reading the v0.18
source (2026-09-24), Palace has its own complex vector and operator types and compiles its PETSc
header only under `PALACE_WITH_SLEPC`: **PETSc is now reached only through SLEPc**, and a build with
ARPACK as the eigensolver leaves PETSc out entirely. A minimum configuration for what circuitRF runs —
driven S-parameters with lumped and wave ports, electrostatic, magnetostatic, eigenmode:

| Keep | Leave out | Why out |
|---|---|---|
| MFEM, hypre, libCEED, METIS, SuperLU_DIST, ARPACK-NG, BLAS/LAPACK, the header-only JSON, formatting and Eigen libraries | SLEPc and PETSc, STRUMPACK, MUMPS, libxsmm, MAGMA, SUNDIALS, GPU backends | SLEPc/PETSc: the historical Windows blocker, replaced by ARPACK. STRUMPACK/MUMPS: further direct solvers, and Fortran. libxsmm/MAGMA: optional accelerators. SUNDIALS: Palace's time-domain solver, which circuitRF does not use. |

GSLIB belongs in the Keep column too since brief-em3d-23: a wave port's impedance, which its S-parameters are
renormalised from, is only reported through it. Fortran is then needed for ARPACK-NG alone, and two open-source toolchains build native Windows
binaries with one (LLVM with Flang; MinGW-w64 with gfortran). Windows has a freely redistributable
MPI runtime; whether it covers every call the stack makes is untested. This is recorded as what a
Windows port **would need**, offered upstream as a finding — not as work circuitRF commits to, and not
as a binary circuitRF would ship if it built one.

### 7.5 Remote host

Mesh and configuration go out over SSH, CSV and fields come back. It is the route for problems a
laptop cannot hold, and **it is the same on every client operating system** — a Windows user with a
Linux workstation or a cluster has the full Palace, including multi-node MPI, with nothing installed
locally at all. circuitRF holds no credential for it, on the terms `history`'s network operations
already follow: it uses whatever SSH is configured with, and a prompt is a refusal, not a hang.

*Built in brief-em3d-145* for Palace, EMerge and openEMS. One host is one computer running Linux, macOS or Windows (Palace there in its Linux subsystem, driven by its own circuitRF); a cluster's scheduler and multi-node MPI
are not built.

- **Two parts.** `src/Design/Remote/` is the transport, the host's limits, its queue and the jobs on it, and names no solver.
  `src/Design/Em3d/Hosts/` is what each 3D solver sends, runs and brings back. The other kinds of run (brief 146) use the first part.
- **The platform's own `ssh` program**, with `BatchMode=yes`. There is no SSH library, and no password or key is ever held.
- **With circuitRF on the host as well as the solver** (and Gmsh, for Palace), the whole run is made there by its own `em`, so a job of several ports or setups goes
  on to its results with nobody connected (brief-em3d-146, `HostEmRun`). Otherwise the solver's steps are sent one at a time, as described here. The run's first
  note says which.
- **Solvers are looked for on the host only.** A run that goes there needs none here, and on Windows no Linux subsystem. Every enabled setup of the `.c3d` is checked
  against the host before the first one is meshed.
- **Nothing is installed on the host** by a run. The shell scripts in `src/Design/Remote/Scripts/` are sent with each run into a folder of its own. A
  supervisor started from them outlives the login, waits in the queue, runs the steps it was ordered, and records how each ended.
- **The connection is not the run.** The client follows a run by reading files, so it can go away and return, after a restart too: every run
  has a record on the client (`RemoteRunRecord`) and the run folder here holds what the solve was made from. A results folder is published
  by the same code as a local run's.
- **What stays here**: the model, Gmsh's mesh, reading and checking the results. EMerge makes its own mesh, so it meshes on the host, and its
  memory is judged there between its mesh and its solve. openEMS gets all its ports at once and works through them with nobody connected; the
  watch that ends a decayed port early is the client's, so it works only while connected.
- **Memory is the host's**, in every check, with the host's `host.conf` limits. Settings ▸ Solvers ▸ Cores and Memory limit are this computer's.
- **The queue** is a folder of numbered tickets behind one lock. A ticket holds memory, cores, a time and the solver's name, never a person, a
  design or a path. Start times come from the history the host keeps of its own runs, and with none they are *unknown*.
- **A finished run holds no place.** The next one starts at once, and the results wait for collection for `keep_results_days`.

### 7.6 The Windows position, in order

1. **FDTD is native on Windows** — openEMS publishes Windows builds, so for the problems §4.3 gives it
   a Windows user has the same local solver as everyone else, installed by unpacking an archive.
2. **Thermal (§9) is managed code** and needs no install anywhere.
3. **FEM runs in the user's own Linux subsystem**, which circuitRF drives end to end (§7.4), with
   Palace installed there by the install assistant (§7.2) — a from-source build until an upstream
   package lands, run for the user rather than by them.
4. **Remote (§7.5)** gives the full Palace with no local install.
5. **A native Windows Palace** arrives only from upstream or a package manager (§7.4); circuitRF's
   part is contributing to it, and its discovery picks it up as a local native install the day it
   exists.

---

## 8. The 3D viewer — hosted in Avalonia, and fast

**The bar is interactive feel, not just correctness**: orbiting, hovering and selecting should feel as
immediate as the snappiest open-source 3D modelling tools (Blender is the reference the owner named).
Everything in this section follows from one rule: **the screen never waits on geometry.**

### 8.1 Avalonia hosts the viewport, not OpenCASCADE

OpenCASCADE computes shapes; circuitRF's own renderer draws them. OCCT's bundled visualization layer
is **not** used: it would put OCCT back in circuitRF's process (the geometry worker of §6.2 exists to
keep it out) and it owns a native window, which is the hosting option §8.3 rejects. The worker hands
back triangles tagged by construction object; the renderer never calls the kernel.

**Not SkiaSharp.** Skia is a 2D rasterizer with no depth buffer; its 4×4 matrix only puts 2D layers in
perspective. Software depth sorting draws a wireframe of a few hundred solids and fails at what the
viewer must show: intersecting translucent solids, and fields on 10⁵–10⁶ elements.

### 8.2 What makes a 3D tool feel fast, as requirements

1. **Geometry is GPU-resident.** Tessellations are uploaded once as vertex buffers; orbit, pan and
   zoom change one camera matrix and upload nothing. Draws are batched per object and material, never
   per face.
2. **Picking is done by the GPU.** Object and face IDs are drawn into an offscreen buffer and the pixel
   under the cursor is read back, so hover and selection cost the same at 10 objects as at 10,000.
   Hover highlighting is a shader state change, never a retessellation. *(Brief 44:)* the read-back is an
   N × N **patch** around the cursor, one snap radius each way, with its depth: the faces in it are
   everything a snap may examine, and its depths say which of their features are visible. A backend that
   reads back one texel leaves the patch to the CPU, which renders it from the objects near the cursor's ray.
3. **A drag is a preview.** Moving, rotating or resizing transforms what is already drawn; the kernel
   rebuild happens once, on release. The rules the PCell parameter handles already follow
   (`pcell-parameter-handles.md`) govern a drag on a dimension bound to an expression — *(brief 51:)* the
   drag writes the NAME (a bare VAR, a parameter's default, or the one name an affine expression is solved
   for, by measured slope) and everything using it previews and moves; anything else is refused at the
   grab with *Replace with Number*. *(Brief 47:)* a face
   or vertex drag cannot be a rigid transform, because the neighbours change shape: each move runs the
   managed kernel on that ONE object and re-tessellates and uploads it alone, from a snapshot in which the
   edited object stands in for the document's; the document is written once, on release (§8.6's rev-6 gate).
4. **Heavy work is off the drawing path.** The viewport always draws the last *finished* geometry; a
   rebuild in flight never blanks or stalls it.
5. **Keyboard-first, no modal dialogs mid-gesture** — a value can be typed while dragging. *(Brief 45:)* a
   digit typed mid-gesture opens an inline field at the cursor in the 2D overlay, prefilled with the
   dimensions the next click fixes; Tab moves between them, Enter takes the step, Esc returns to the mouse,
   and an entry that does not parse stays in the field, red, and writes nothing. A tool's rubber band is
   overlay lines too, so a gesture edits nothing and uploads nothing until it commits. The drawing grid is a
   shader over one quad on the plane — an orbit changes uniforms only.

A mesh modeller works on triangles; a B-rep kernel's booleans and tessellation take tens of
milliseconds to seconds. The kernel cannot be made that fast, so the design makes sure **nothing ever
waits for it**.

### 8.3 How Avalonia hosts it

Checked against Avalonia 12.0.3 (the version this repo builds with) on 2026-09-23:

| Option | How | Verdict |
|---|---|---|
| **Composition GPU interop** | circuitRF's own GPU device renders on its own thread into a shared texture; the compositor imports it (`CompositionDrawingSurface` — IOSurface + Metal shared events on macOS, D3D11 or Vulkan handles on Windows, DMA-BUF or Vulkan on Linux) and only composites it | **Chosen direction** |
| `OpenGlControlBase` | Avalonia supplies an OpenGL context inside its own render pass | Simplest to prototype; OpenGL is frozen at 4.1 on macOS |
| `NativeControlHost` | A native child window with its own swapchain | **Rejected**: Avalonia content cannot draw over it, and Dock's floating panels re-parent windows, which a native child survives badly |
| Skia | 2D only | Rejected (§8.1) |

**Why composition interop, in this repo specifically.** circuitRF has already measured that **an
application has one compositor**: a 1,500 ms layout frame took the Project Tree, the Messages panel and
File ▸ Quit down with it, and the only cure was bounding the frame (`src/Ui/RESOLVED.md`, "The whole
UI crawled…"). With composition interop the compositor's share of a 3D frame is placing a finished
texture. A 3D frame still rendering, or a kernel still rebuilding, means the previous image stays up —
it cannot starve the rest of the window.

The GPU API behind the shared texture was decided on the F2 spike (§8.6, §11): **each platform's own
API — Metal, D3D11, Vulkan — with one WGSL shader source cross-compiled offline**; WebGPU over
wgpu-native is the secondary route, built at once only on a platform where the native route fails,
and eventually on all three.

### 8.4 Three loops at three speeds

1. **Frame loop** — GPU, at display refresh WHILE something changes, and idle otherwise (2026-10-02: with nothing changing it
   kept Avalonia's render thread blocked in Metal holding the compositor lock — `src/Ui/RESOLVED.md`; a live window resize
   still stutters, brief-em3d-99): camera, hover, gizmos, selection outline. Near-zero
   managed work per frame, which also keeps the Debug build (the one the owner runs) responsive.
2. **Input loop** — UI thread: turns pointer and key events into small messages to the frame loop and
   the kernel loop. It computes no geometry.
3. **Kernel loop** — the out-of-process geometry worker (§6.2), asynchronous:
   - every edit carries a **generation number**; a result for a superseded generation is discarded;
   - a **coarse tessellation first**, refined afterwards;
   - each construction-history step is **cached**, so an edit rebuilds only the steps after it.

Keeping OCCT out of process is therefore a responsiveness property as well as an isolation one: kernel
work physically cannot block the UI thread.

### 8.5 Split across the firewall

As `src/Render` is today: tessellation buffers, the scene model, colour maps, camera and picking
geometry live below the UI firewall (no Avalonia); only the GPU device and the composition surface
live in `src/Ui`. That keeps a headless `render` of a 3D view possible later without a second renderer.

**One 3D view (3D editor bugs round 5).** A setup's Show 3D view is the 3D editor's own view
(`C3dEditorView`) over the editor's view model built in a VIEW-ONLY mode around the setup's
`Viewer3DViewModel` — whose scene still comes from the setup's generator. Nothing can edit by construction:
the pane has no edit host, the editor's document is an empty one that is never saved, and the dock document
stays the non-undoable, never-dirty `Viewer3DDocument`. Its tree lists the scene's objects, and a tick is the
view's visibility. There is one set of chrome, so what the editor gains, the viewer has.

**What it shows, in order:** the generated geometry (Tier A preview), the mesh — Palace's tetrahedra
or openEMS's grid lines, which is where an FDTD user sees whether the grid landed on the metal edges —
then fields read from either solver's output (Palace's VTK XML, openEMS's VTK or HDF5 dumps) — |E|,
surface current, and for thermal, temperature — on boundary surfaces and clip planes (never the
volume's millions of elements directly). With both solvers run on one setup, the same surface can show
either field or their difference.

### 8.6 Proving it before building it

- **Spike first (opens F2):** one Avalonia pane on composition interop that orbits a million triangles
  and GPU-picks under the cursor, on all three operating systems, before any viewer code is written.
- **Gates are counters, not timings** (timing tests measure the machine and flake): *an orbit uploads
  zero bytes*, *a hover makes zero kernel calls*, *a drag makes zero kernel calls until release*,
  *a superseded generation's result is never drawn*. *(rev 6: "zero kernel calls until release" was
  written for an OpenCASCADE rebuild taking tens of milliseconds. F4a's in-process kernel edits one
  small solid in microseconds, so for a face or vertex drag the gate is **one object re-tessellated and
  uploaded per move, and no other**; a whole-object move still makes zero until release.)*
- **Feel is judged by hand.** A headless session can build and test the viewer but cannot see it;
  "does it feel fast" is an owner check on real hardware, recorded as such.

---

## 9. Thermal — native C# FEM

### 9.1 Why this one is written, not borrowed

Neither Palace nor openEMS solves heat flow. Steady conduction, ∇·(k∇T) = −q, is the easiest problem
FEM has: one unknown per node, a symmetric positive-definite matrix, solved by conjugate gradients
with an algebraic multigrid or incomplete-Cholesky preconditioner. Linear or quadratic tetrahedra on
the **same Gmsh mesh pipeline** (§6) are enough. It needs no MPI, no curl elements and no external
solver, so it can be ordinary managed code in the numeric layer and run on every platform circuitRF
ships on — Windows included, with no route to choose.

### 9.2 The physics that decides channel temperature

- **Scale span of ~10⁵** — a sub-micron heat source under a field plate, a centimetre-scale heatsink.
  Handled by graded meshing, and where that is not enough by sub-modelling: solve the package
  coarsely, then the die region finely with the coarse solution as its boundary.
- **Temperature-dependent conductivity** — the substrate materials of RF FETs lose conductivity as
  they heat. The Kirchhoff transform linearises this exactly for a single material; with several,
  Picard iteration on k(T).
- **Where the heat is** — dissipation concentrates at the drain-side edge of the gate, not uniformly
  over the channel; the source geometry is an input the FET cell supplies, not a guess.
- **Interfaces** — thermal boundary resistance between epitaxial layers and substrate, die attach, and
  voids are surface conditions, not meshed layers.
- **Boundaries** — fixed temperature, convection (a heat-transfer coefficient), insulated.
- **Material properties** — k, k(T), density and specific heat come from the technology's named
  materials (§4.1a), the same entries the electromagnetic solve reads.

### 9.3 What it produces that only circuitRF can use

The FET models already expose a **thermal node**, and the network behind it is the host's to build
(the models ignore their own lumped thermal parameters). Thermal FEM builds it:

- an **N×N thermal-resistance matrix** across the fingers of a multi-finger device, including mutual
  heating;
- the **thermal impedance Z_th(jω)**, from the frequency-domain heat equation
  ∇·(k∇T) − jωρc·T = −q — which stays inside circuitRF's no-transient scope;
- fitted to a **Foster or Cauer RC network** attached to the thermal node, so DC, harmonic balance
  and loadpull see the package's real self-heating.

That coupling is the reason thermal belongs in circuitRF rather than in a separate thermal tool.

**Built (brief-em3d-80, 2026-09-28):** the matrix, Z_th(jω), a non-negative **Foster** fit (Cauer is not built) and a
radar pulse train's peak in closed form from it, all with homogeneous boundaries; each source's network is **written** as a
`.cnl` subcircuit, not yet attached to a thermal node (owner: later). Findings in `src/Thermal/RESOLVED.md`.

---

## 10. Phases

| Phase | Content | Version |
|---|---|---|
| **F0** | Spike, no product code: Palace, openEMS and Gmsh installed by hand; hand-written models of one bond-wire-over-ground case and one via transition, **run through both solvers**; compared against kernel W, planar MoM and each other. Measures install cost, laptop run time and memory, agreement, **FDTD's cost on the curved bond wire** (the case §4.3 expects it to struggle with), **installing each solver several times on each platform** — how long it takes, every failure met and what fixed it, which seeds the install assistant's recipes and its table of known failures (§7.2), whether CSXCAD reads a triangle file (§6.5), **the hexagon's corner-crowding resistance against a round wire of equal perimeter** and **a default foot length** (§6.6) — and produces **externally generated reference data** for the existing MoM kernels, useful even if nothing further is built. | any time |
| **F1** | The solver-neutral 3D problem (§4.1) and the Palace backend, CLI first: Tier A → problem → `.geo` → Gmsh → Palace → `.sNp` + `DataSet`. The technology's named materials and bodies (§4.1a); bond wires with the hexagonal cross-section, bond styles, feet and the assembly loop height (§6.6); 3D ports, `render` sections and `explain`'s size report (§4.6). Driven S-parameters, plus electrostatic/magnetostatic for package RLC. Discovery, version and capability checks (§7.1); the install assistant, its uninstall, and their CLI spelling (§7.2); the solver-location setting (§7.3), including driving the user's own Linux subsystem on Windows (§7.4); the installation page. | v2 |
| **F1b** | The openEMS backend on the same problem: CSXCAD writer, the grid generator (§6.5), circuitRF's own port post-processing (§5.3); run-both and the difference `DataSet` (§4.4); solver in the result path (§4.5). | v2 |
| **FU** | Upstream, not product code: help the community Palace package recipe land (linux-64), then extend it to macOS; offer §7.4's Windows findings to Palace. Whatever lands, §7.1's discovery picks up with no circuitRF change — once discovery looks in conda environments (`brief-em3d-24`). **Deferred (owner, 2026-09-25):** nothing is posted publicly until circuitRF's Palace integration has been demonstrated; it blocks nothing in F2–F4. | after F2 |
| **F2** | Read-only 3D viewer: geometry, mesh or grid, fields from either solver — opened by the hosting spike of §8.6. | v2 |
| **F3** | Native thermal FEM on the F1 mesh pipeline; thermal-resistance matrix and Z_th(jω) fitted to a network on the FET thermal node. | v2 or v3 |
| **F4a** | Editable 3D view (Tier B): the "3D" cell view and `.c3d` document; draw, select (object / face / vertex), snap, edit with a **managed polyhedral kernel** and no OpenCASCADE; hierarchy of 3D and layout instances; ports, boundaries and simulation from the document; dimensions as expressions. **Briefed 2026-09-26** as the third series (`docs/sonnet-briefs/brief-em3d-40-overview.md`, briefs 41–52). | v3 |
| **F4b** | OpenCASCADE as a capability **the user installs** (§6.2 Route B): booleans, rounded edges, STEP import. Not briefed. | v3 |

Whether F1 or F1b ships first is F0's call, not a prior decision: F1 carries Palace's broader problem
set, F1b a solver every Windows user runs natively.

### Validation

Per CLAUDE.md, references are externally generated. For F1 and F1b: closed forms (coaxial and
rectangular waveguide impedance and cutoff, cavity eigenfrequencies, parallel-plate capacitance) and
F0's hand-built runs of each solver, re-run for every version added to the validated list (§5.3).
For F3: the one-dimensional slab and the analytical spreading-resistance
solutions for a rectangular source on a layered substrate. FEM-vs-FDTD and FEM-vs-MoM agreement on
shared geometry are cross-checks, not references — all of them are circuitRF-driven (§4.4).

---

## 11. Decisions

**Made (2026-09-23):**
- 3D full-wave EM is a **v2-or-later** capability; the PRD's v1 non-goal stands for v1 (PRD §2, §17 v1.4).
- Full-wave solvers are **external processes** — not translated, not linked.
- **Gmsh is used as an external GPL program only** (§6.1).
- **OpenCASCADE is the geometry kernel** — through Gmsh first, through a native geometry worker when
  the editable modeler lands (§6.2).
- Thermal FEM is **native C#** (§9).
- The 3D viewer is **hosted in Avalonia through composition GPU interop**, drawn by circuitRF's own
  renderer, never by OCCT's viewer; the kernel is never on the drawing path (§8).

**Made (2026-09-24):**
- **Two full-wave backends, chosen by the user per setup**: Palace (FEM) and openEMS (FDTD), over
  **one solver-neutral 3D problem** circuitRF owns (§4). Running both on one setup is supported.
- **openEMS is used as an external GPL program only** — its XML written as text, its executable run,
  its scripting interfaces never used (§5.2).
- **The FDTD grid is generated by circuitRF**, in managed code (§6.5).
- **circuitRF distributes no solver and no mesher** — Palace, openEMS and Gmsh are user-installed and
  found as the Verilog-A compiler is, on every platform (§7.1).
- **User-facing text names the solvers**, unlike the Verilog-A compiler's (§7.1).
- **circuitRF offers to download and install the solvers from upstream**, and reports a failed install
  verbatim, with remedies only for failures its own installs have met (§7.2).
- **What circuitRF installed, circuitRF can uninstall** — only that, never a user's own install, and
  never a document (§7.2).
- **Uninstalling circuitRF removes the solvers it installed, with a warning, where the platform's own
  uninstall runs circuitRF code** — the Windows Apps list and the Linux tarball's `install.sh
  --uninstall`; never during an upgrade; and where the platform allows no warning (macOS Trash, `.deb`),
  leftovers are reused by a reinstall rather than hunted down, and Settings ▸ Solvers removes them (§7.2).
  There is no in-app *Uninstall circuitRF…* command.
- **Windows users are not shut out of FEM**: circuitRF drives a Palace in the user's own Linux
  subsystem; openEMS runs natively; remote runs need nothing local (§7.4–§7.6).

**Made (2026-09-24, rev 4):**
- **No new materials file**: the technology gains named materials and 3D-only bodies; a stackup entry
  that names a material uses that material's values (§4.1a).
- **Bond wires in 3D are flat-bottomed hexagons by default, perimeter-matched** to the round wire; round
  remains available per wire (§6.6).
- **Bond style per end, wedge by default**; a wedge foot exists **only in the 3D model**, with a foot
  length parameter; a ball end lands vertically (§6.6).
- **3D loop height is the assembly definition**: bottom of the foot to the top of the wire at its apex.
  wBond's own definition is unchanged (§6.6).
- **3D runs are authored headlessly through the same documents as planar ones**; the `.clay`, `.cem`
  and `.wBond` reference pages exist (§4.6).

**Made (2026-09-25):**
- **FU waits until Palace is demonstrated inside circuitRF** — no upstream issue, pull request or post
  before then. FU blocks nothing in F2, F3 or F4; what deferring it costs is install time (a from-source
  build) and Windows reach (no native Palace). The second series
  (`docs/sonnet-briefs/brief-em3d-20-overview.md`) carries F1's remainder and F2; F3 is not briefed yet.
- **The 3D viewer's GPU API (D3, Open 2): each platform's own API is the primary route** — Metal on
  macOS, D3D11 on Windows, Vulkan on Linux — behind composition GPU interop, with **one WGSL shader
  source** cross-compiled offline to MSL/HLSL/SPIR-V and the generated shaders committed. Decided on
  the F2 spike's evidence (`em-3d-f2-spike-findings.md`), before the Windows and Linux halves were
  tested. **WebGPU through wgpu-native is the secondary route**: implemented immediately only on a
  platform where the native route does not work, and implemented on all three later. Its native
  library is accepted for that use.

**Made (2026-09-26), by the owner:**
- **The editable 3D view is a fourth cell view, "3D", in a `.c3d` document** (sub-folder `3d/`),
  accepting that the extension is shared with a motion-capture format outside circuitRF.
- **No OpenCASCADE in F4a.** Basic shapes are drawn and edited without it. **OpenCASCADE comes later
  (F4b), installed by the user**, and unlocks booleans, rounded edges and STEP import (§6.2).
- **In the 3D editor, O / F / V select Object / Face / Vertex mode**, F included, knowingly unlike the
  other editors, where F fits the view. Fit is Home in every 3D pane.
- **The `.c3d` uses the `.clay`'s DBU.** Its default display unit comes from the cell's `.clay`, else the
  `.ctech`; the user changes it with the layout editor's Unit combobox.
- **Metal takes precedence over dielectric where solids overlap**, by default and whatever the construction order —
  in both solvers' geometry and in every rendering of it (§6.3a). Air keeps construction order against metal, so an
  air solid can still bore a hole.
- **A 3D view's air box is filled with Air by default** (the technology's, else built in), and the user changes it —
  to Vacuum, say — through the box's material (`AirBoxMaterial` in the `.c3d`; both solvers' background reads
  `Em3dAirBox.Material`). The box is drawn once a solid or a sheet exists, with no setup too (a new setup's default);
  never before. Whether it is shown is document state like an object's `Hidden` (`AirBoxHidden` in the `.c3d`, written
  only when true; drawing only — a run solves in the box either way).

**Open:**
1. The run verb's shape — `em` with a 3D setup, or a sibling verb (§5.3; §4.6 leans towards `em`).
2. *Decided 2026-09-25 — see "Made (2026-09-25)" above (native per platform first, WebGPU second).
   Kept here so the numbering the briefs cite still holds.*
3. *Decided 2026-09-26 — the `.c3d` (see "Made (2026-09-26)"). Kept here so the numbering holds.*
4. Where the thermal solver lives in the source tree — `src/Engine` or a project of its own.
5. Whether F1 (Palace) or F1b (openEMS) ships first (§10).
6. The install assistant's CLI spelling, install and uninstall (§7.2).
7. The default foot length, ball diameter and ball height (§6.6) — F0, against assembly data.

## 12. Risks

- **Palace version churn** — configuration incompatible across versions; mitigated by a short
  validated-version list and a schema test (§5.3), at the cost of a writer and a validation run per
  version adopted. Because users install Palace themselves, circuitRF adopts new versions on its own
  schedule and refuses the rest by name — a user who upgraded early is told which version to use.
- **Installation burden** — until an upstream binary package exists, installing Palace means building
  it from source on every platform, a process reported to take most of a day and sometimes to fail
  (§7.4). The install assistant (§7.2) runs it for the user but cannot make it shorter or make it
  succeed; a user whose build fails and who gives up never runs an FEM solve at all. Mitigated by
  the known-failures table, by working upstream (FU) for a binary package, and by openEMS, thermal
  and remote runs, which are unaffected.
- **Windows machines that forbid virtualization** have no local Palace; remote (§7.5) and openEMS
  (§4.3) are what remain there, and a native Windows Palace depends on upstream (§7.4).
- **User-built configurations** — a user's Palace may be built without a feature circuitRF needs (an
  eigensolver, a direct solver); the capability check (§7.1) turns that into a refusal at setup time
  instead of a failure mid-run.
- **openEMS's maintenance** rests largely on one person; its stable XML limits the damage of a
  slowdown, and the neutral problem (§4.1) means losing it costs a backend, not the design.
- **FDTD grid quality** — a poor grid gives a plausible wrong answer; the grid generator's rules
  (§6.5) are tested against closed forms, and the viewer shows the grid (§8.5).
- **Cross-solver disagreement read as a bug in circuitRF** — mitigated by explicit port reference
  planes (§4.4) and by saying in the difference view which solver §4.3 expects to be more accurate for
  the geometry at hand.
- **Mesh robustness on real designs** — extruded layouts produce slivers, near-coincident faces and
  tiny gaps that a CAD-drawn model does not. A geometry clean-up pass (snap, heal, merge) before
  fragmenting is likely required and is the least predictable part of F1. The FDTD grid has the
  mirror-image problem: two nearly coincident edges demand two nearly coincident lines, and one tiny
  cell sets the time step for the whole run.
- **Problem size on a laptop** — a package model with an air box reaches millions of unknowns quickly;
  the remote location (§7.5) is how that is answered, and the refusal when a local run will not fit must
  name that remedy.
- **The GPL boundary** — enforced the way the UI firewall is: a test that fails if any circuitRF
  assembly references a Gmsh or openEMS library, and a scan that no Gmsh or openEMS source enters the
  tree.

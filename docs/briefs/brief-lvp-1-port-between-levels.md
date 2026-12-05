# LVP-1 — a planar port between two metal levels

**Tag:** `R-lvp1-<n>`. One brief; no series overview.

**Status (2026-12-05): built.** (a), (b), (d), (e) and (g) pass on the fixture. (c) passes on a hand-built copy of it in
`LevelPortTests` (1.1e-16) rather than a `gap-via/` fixture. (f) is held by the existing internal, delta-gap, via-wall and
DC-point test classes, all green, not by re-running every fixture. Measured tables in `src/Engine/Mom/RESOLVED.md` §LVP-1.
**LVP-2 (2026-12-05): built** — non-adjacent levels, through a via chain; `RESOLVED.md` §LVP-2, fixture `testdata/em-lvp/chain`.

Read:
- `src/Engine/Mom/CLAUDE.md` §3.4 (ports: the three kinds, the two-cut port, the internal via port) and §7 ("A port ON a
  via" under refused-by-name);
- `src/Engine/Mom/PlanarPort.cs`: `PlanarPortReference` (its `ViaBetweenLevels` member), `PlanarPorts.TryResolve`,
  `ViaPortRefusal`, `TryResolveInternal`, `TryResolveTwoCut`;
- `src/Engine/Mom/PlanarBasisFunctions.cs`' header (the via is a rooftop one dimension over; the ground-attachment half
  basis and its sign convention), `PlanarGroundPath.cs`, `PlanarProblem.CanSolve` (the via checks);
- `src/Design/Layout/Em/EmPortExtraction.cs` (RP-2b's return block, ~l. 535–680; the internal port's grown path,
  ~l. 335–400) and `src/Design/Layout/LayoutModel.cs` (`LabelShape`'s port fields, `LayoutPortReference`);
- `src/Design/Layout/Em3d/Em3dGenerator.cs` `PadToPlanePort` and `ReturnWalk` — the 3D port this one must match;
- `testdata/em-lvp/level-port/README.md` — the fixture and every number quoted below.

## Why

A planar EM solve is often one half of a hybrid simulation: internal ports are placed through the structure, the EM run
writes an N-port, and lumped parts are connected to those ports in a circuit simulator to tune the design. A field
request asked for the case where the part sits between metal on two different levels (a capacitor between a pad on the
top level and a pad on a buried level, for example). The planar kernel cannot build that port.

| Port type | + terminal | − terminal |
|---|---|---|
| Edge (calibrated or Uncalibrated) | a line's end | the ground plane; drawn metal on the SAME level (RP-2c); another level is refused |
| Internal delta gap | a cut across a conductor | the ground plane, or a second cut in drawn metal, on any level (RP-2a/2b) |
| Internal (via to plane) | the metal at the label | the ground plane only — naming a return is refused |

The delta gap's second cut is not this port: it puts two SERIES sources in two lines and drives them against each
other. A part between two levels is one terminal pair, the metal on one level against the metal on the other.
`PlanarPorts.ViaPortRefusal` refuses that object by name and calls it later work.

The 3D solvers already build it. A 3D internal (pad-to-plane) port is a vertical lumped sheet from its pad to the metal
of another level, and its `Ports3D` `Return` may name any conductor layer, including a buried pad.

**The planar kernel also gives a wrong answer today without a warning.** An internal port on an upper-level pad that
has metal of a lower level under it grows its path straight down to the plane, through the lower pad without
connecting to it. Nothing reports the lower pad. On the fixture, against EMerge, port 3's reflection is off by VSWR 2.0
and the worst |ΔS| is 0.67 (`README.md`, last section). 3D refuses the same path, naming the level.

## The fixture — `testdata/em-lvp/level-port`

Two levels on PSV-3's one-region stack (ground, 100 µm εᵣ 3, `M1`, 200 µm εᵣ 3, `M2`). A 1 mm line on `M1` runs into a
300 µm pad, the same pad on `M2` sits over it, and a 1 mm line leaves on `M2`. Ports 1 and 2 are the line ends.
- `via/` joins the pads with a 150 µm via (a two-port).
- `gap/` has no via. Port 3 is an internal port at the pads' centre on `M2`, returning through `M1`.

References, all at 1, 5 and 10 GHz, each EMerge run 5–9 s:

| Pair | 1 GHz | 5 GHz | 10 GHz |
|---|---|---|---|
| EMerge Accurate vs fine, `gap` | 0.0027 (S33 VSWR 1.005) | 0.0134 (1.023) | 0.0252 (1.044) |
| Planar vs EMerge fine, `via` (the solvers' baseline) | 0.0024 (S11 1.005) | 0.0118 (1.024) | 0.0201 (1.043) |
| EMerge fine, `gap` with port 3 shorted vs `via` | 0.0011 (S11 1.002) | 0.0056 (1.010) | 0.0105 (1.018) |

Worst |ΔS| over every entry, and the complex VSWR between the two reflections. **Closed form at low frequency:** with
ports 1 and 2 in 50 Ω, port 3 drives the two lines in series through their loads and the plane, so it sees 100 Ω:
S33 = 1/3, S31 = −S32 = −2/3 for a + terminal on `M2`. EMerge fine at 1 GHz: S33 = 0.334 + 0.005j, S31 = −0.665 + 0.046j,
S32 = 0.666 − 0.026j.

## Decisions

**Decided (2026-12-05): D1 (a), D2 (a), D3 (a) and D4 (refuse now).** Non-adjacent levels (D3 (b)) are expected to be
wanted and follow as LVP-2 once the adjacent port passes its gates.


- **D1 — where the − level is stated.** (a) **On the port label** (recommended): `LabelShape.PortReturnLevel`, the
  stackup conductor's NAME, set in the port's Properties. A port's return is a property of the port on the planar side
  (R-rp2b-1), the port's type already lives on the label, and one drawn port then means the same thing in a planar and
  a 3D setup of one layout — which is what a hybrid flow and this brief's benchmark both need. (b) In the `.cem`, beside
  each port's Z₀, as `Ports3D` `Return` is for 3D. That splits one port's identity across two files, which RP-2b refused
  to do.
- **D2 — a 3D setup whose `Ports3D` `Return` disagrees with the label's level.** (a) **Refuse, naming both**
  (recommended; the same rule as the `.cem`'s two current-model keys disagreeing). (b) `Ports3D` wins as an override,
  with a note.
- **D3 — non-adjacent levels.** (a) **Adjacent analysis levels only** (recommended): the vertical basis pairs a cell with
  the cell directly above it (`CanSolve`'s "skipping a level" rule), and a port across an intermediate level is a via
  chain plus a gap, with the question of where the gap is. Refused by name. (b) A chain through every level between,
  with the gap at the label's own level. A further brief if the owner wants it.
- **D4 — drawn ground vias that cross metal on a level between.** Part A step 4 audits it. Recommended: refuse by name
  in this brief, split into a chain in a later one.

## Part A — what exists (counts and checks, no solves)

1. Confirm the vertical bases of an interior via (`PlanarBasis` with `Direction = Z`, not `AttachesToGround`): their
   cells, levels, sign (current +z, lower cell + pulse), and that `TryResolveInternal`'s 4-connected footprint walk can
   run over them unchanged except for the filter.
2. Confirm the grown path: `PlanarGroundPath.Extend` adds a ground attachment of the default via size under an internal
   port with no via. Write down where a second kind of grown path (between two levels) fits.
3. Confirm today's defect on `gap/em/planar.cem` with `circuitrf check`: port 3's note says it returns to the plane, and
   nothing names `M1`.
4. **Audit drawn ground vias.** Does any shipped example or testdata layout have a ground via (attachment) whose
   footprint overlaps metal on an analysis level between its own level and the plane? Count them. Report before Part B
   changes any behaviour.

## Part B — build

### R-lvp1-1 — The label states the other level

`LabelShape.PortReturnLevel` (string, a stackup conductor name; omitted from the `.clay` when null, so every existing
file is byte-identical). Meaningful only on an `Internal` port; on any other kind it is a check WARNING naming the port
and the kind. `LayoutGeometry`'s clone copies it. Never inferred: an internal port with no level stated returns to the
plane as today.

### R-lvp1-2 — The engine port

An `Internal` `PlanarPort` with `Reference = PlanarPortReference.ViaBetweenLevels` and `NegativeLayerIndex` set is driven
across the INTERIOR via bases joining `LayerIndex` and `NegativeLayerIndex` at the label's footprint: the same incidence
row, the same `Y = BᵀZ⁻¹B`, the same 4-connected footprint walk as `TryResolveInternal` over attachment bases, with
`Kind = Internal` and `FootprintAreaM2` reported. **The + terminal is the label's own level** — `IncidenceSign` flips
when that level is the LOWER one, since every vertical basis carries its current +z. It is not de-embedded
(`IdentityBox`), as no internal port is.
`ViaPortRefusal` stays for what it describes (a port asked to sit on a via with no levels stated); its sentence no longer
says nothing provides one. Refused by name: the two levels not adjacent (D3); the stated level equal to the label's; no
interior via basis at the label (worded as `TryResolveInternal`'s two cases); a level not among the analysis levels.

### R-lvp1-3 — The path between the levels

The port drives the via the user drew between those two levels under the label, when there is one. Otherwise the run
grows one, on `PlanarGroundPath`'s terms: a square of the technology's default via drill, else its default pad, at the
label, and a note giving its size and saying its inductance is in the answer. **The other level must have metal across
the whole footprint**; if not, refuse, naming the level and what it has there, in the 3D generator's wording. A drawn via
under the label that joins a different level pair is a refusal naming both pairs.

### R-lvp1-4 — The path to the plane must not cross metal

An internal port returning to the PLANE whose grown path would cross metal on an analysis level between its level and
the plane is refused, naming that level. When that level's metal covers the footprint, the refusal names the remedy:
set the port's Return to that level. This is what turns the fixture's silent wrong answer into a sentence. Drawn ground
vias: per D4.

### R-lvp1-5 — The Properties inspector

For an `Internal` port, a **Return** row: *Ground plane* (the default, writing nothing) and each other analysis
conductor of the technology, top to bottom, by stackup name; the same rows as the 3D port table's Return column, less
*Automatic* and *Same layer*. Hidden for edge and delta-gap ports, whose return stays the existing reference combo and
picked point. One undo entry. Visual check with `tools/UiSnapshot` (the inspector with each kind of port selected), and
the canvas port glyph unchanged.

### R-lvp1-6 — The 3D setup reads the label

`Em3dGenerator.PadToPlanePort` takes the label's `PortReturnLevel` as the stated return when the port's `Ports3D` row
states none, with a note "as the port's label states". A disagreement is handled per D2. With the label stating `M1`
and `Ports3D` stating nothing, `gap/em/emerge.cem` must write an `.s3p` byte-identical to `refs/gap-emerge.s3p`, apart
from the provenance stamp and write time.

### R-lvp1-7 — Headless

`check` reports the port's level pair; `explain` lists each port's + and − terminals. The layout format reference page
gains the key, and the MCP `reference` text with it. No new verb and no new flag.

### R-lvp1-8 — Documentation

`docs/user/src/reference/mom-engine.md`: the port-type table gains the port between levels; the co-simulation section
gains "putting a component between two levels" beside the series and to-ground cases, and the − terminal is the other
level's metal. `em-setup.md`/`em-3d.md`: the Return column and the label agree as D2 decides. Regenerate each page
edited with `DocGen --page`. `src/Engine/Mom/RESOLVED.md` §LVP-1 gets the measured tables; `src/Engine/Mom/CLAUDE.md`
§3.4 and §7 change only where they state what is refused.

## Gates

Ports 1 and 2 de-embedded as `gap/em/planar.cem` states, 1, 5 and 10 GHz, against `refs/gap-emerge-fine.s3p`.

- **(a) Closed form.** At 1 GHz: |S33| within 0.01 of 1/3; |S31| and |S32| within 0.01 of 2/3; Re S31 < 0 < Re S32.
- **(b) Against 3D.** Worst |ΔS| over all nine entries ≤ 0.006 / 0.025 / 0.045, and S33's VSWR against EMerge's ≤ 1.01 /
  1.05 / 1.10, at 1 / 5 / 10 GHz. These are about twice the planar–EMerge baseline on `via/` plus EMerge's own mesh
  spread; the sheet in 3D is 300 µm wide and the planar path a 150 µm square, which is a real difference in the port's
  own inductance and is reported, not tuned away. Give the pairwise matrix of planar, EMerge Accurate and EMerge fine
  (|ΔS| and S33 VSWR). A miss is reported with the numbers, never closed by changing the fixture.
- **(c) Short is a via, exactly.** Add `gap-via/`: `gap/`'s artwork with `via/`'s via drawn under port 3. Without the label it is
  `via/`'s artwork, so assert first that the two meshes are identical; then its three-port with Γ₃ = −1 reproduces
  `via/`'s two-port to < 1e-9 in every entry.
- **(d) Structure.** Reciprocity |S − Sᵀ| ≤ 1e-9; σ_max(S) ≤ 1 + 1e-3 at every point.
- **(e) The defect.** `gap/em/planar.cem` with port 3's Return left at the plane is refused (R-lvp1-4), naming `M1`.
- **(f) Bit-identity.** Every existing planar fixture with an internal port, a delta gap or a ground via solves bit for
  bit as before (the ground-via audit's own counts excepted, per D4).
- **(g) 3D.** R-lvp1-6's byte identity.

**Test tiers.** (c), (d) and (e) can run on a hand-built engine problem at one frequency with Uncalibrated edge ports,
and belong in the routine gate if each measures under 5 s; so can (a) if it holds on Uncalibrated ports, whose launch is
in the result. (b) solves the de-embedded fixture (`via/` takes
18 s for three points) and is `Category=Benchmark`. No timing assertion anywhere.

## Out of scope

Non-adjacent levels (D3 (b)). Component ports (`EmCoSimCuts`) for a part whose two pads are on two levels. An edge port
between levels: its calibration standard would carry a via, and a standard is a uniform line with none (`Mom/CLAUDE.md`
§7). Differential and
multi-mode ports.

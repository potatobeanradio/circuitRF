# 3D Package

Two dies in two packages, in one workspace:

- **DFN Thru** — the recommended way. A GaAs die in a **DFN-3x4-12** from the **Package** component, on a
  20 mil RO4350B board with a via farm under the exposed pad. One cell carries it from **schematic** to
  **layout** to **3D view**, and **Bench** plots S21 from the circuit model and from an **EMerge** solve side
  by side.
- **Package** — a lidded ceramic package drawn by hand in the 3D editor and solved with **Palace**. The Help
  chapter **The 3D Editor** (**Help ▸ circuitRF Documentation**) teaches the editor through it and quotes the
  same numbers as this file.

## DFN Thru: one cell from schematic to 3D

**The schematic** (`DFN Thru/schematic`) is the design: a 44 mil, 300 mil long 50 Ω line and a 40 mil taper down
to 0.22 mm on each side, the **Package** `PKG1` (*DFN-3x4-12*, Density *Nominal*, Flange *Typical*), its exposed
pad (pin 13) to ground, and the die **Thru die** `U1` bonded to the inside of leads 3 and 10. Every other step
starts from it:

1. **Layout ▸ Update Layout from Schematic** draws the lines, the package's land pattern, the ground pour on the
   bottom copper and a ground via under the exposed pad.
2. **The die**, moved onto the package's exposed pad: it now stands inside the package. **The via farm**: eight
   more 24/12 mil vias drawn under the pad.
3. **The bond wires**, drawn on the layout from each lead's bond spot to the die's pad: 1 mil gold.
4. **Layout ▸ Update Schematic from Layout** adds the wires to the schematic as `W1`.
5. **LVS** compares the two. Recognition must be on (**Recognize** in the LVS panel, `--recognize` on the
   command line) so the die's line is read as its transmission line: `tech/mmic-gaas.ctech` recognises Metal1
   under its *Line Marker* layer.
6. **Layout ▸ New 3D View from Layout** makes `DFN Thru/3d`: the board with the package in the solve, mould
   compound, leads and the die inside it, and a lumped port at each line's end. Its setup **EMerge** sweeps
   0.5–10 GHz.
7. **Bench** places the cell twice: `U1` with *Model* **Circuit** (P1, P2) and `U2` with *Model* **EM** (P3, P4),
   which runs the cell's 3D view. Its measurements give each instance an S matrix of its own with a port range,
   `S_circuit = SP1.S(1:2, 1:2)` and `S_em = SP1.S(3:4, 3:4)`, so **S21_circuit** and **S21_em** are both an
   S21: `dB(S_circuit(2,1))` and `dB(S_em(2,1))`. **S11_circuit** and **S11_em** read the same way.

The die is a `TLIN` in its schematic rather than a microstrip on GaAs, because the line is short and its
substrate is the die's own. The board's technology is the workspace default; the die keeps its GaAs process.
LVS and the 3D view read each in its own technology.

**Circuit and EM, side by side** (Bench, 0.5–10 GHz). The EM solve took 25 s on the machine below, about 4 GB:
39,838 tetrahedra, 279,196 unknowns, 13 solves for the 20 points.

| | 1 GHz | 3 GHz | 5 GHz | 8 GHz |
|---|---|---|---|---|
| S21, circuit | −0.07 dB | −0.30 dB | −0.69 dB | −0.84 dB |
| S21, EM | −0.09 dB | −0.36 dB | −0.62 dB | −0.30 dB |
| S11, circuit | −23.1 dB | −13.2 dB | −9.2 dB | −8.4 dB |
| S11, EM | −24.4 dB | −13.2 dB | −10.4 dB | −37.7 dB |
| VSWR between the two S11 | 1.03 | 1.15 | 1.43 | 2.16 |

To 5 GHz the two agree within 0.1 dB in S21. EM's S21 lags by about 6° per GHz, though, and above 5 GHz the two
part: EM finds a match near 8 GHz that the circuit model does not have. **The Package's leads are an estimate
from typical dimensions** (0.106 nH and 0.015 pF here). The EM solve sees the real land, lead and mould
compound. This is what EM is for: replace an estimate where it matters.

Two settings keep the circuit honest against EM:

- The wires' **er = 3.9** on `W1`, the mould compound's permittivity, because a DFN's wires sit in its moulded body.
  With er = 1 (air) the circuit's S21 at 5 GHz read −1.0 dB.
- The wires carry the `.wBond`'s operating temperature, 125 °C. The 3D solve evaluates gold at 20 °C, which
  changes the wires' loss and nothing visible at this scale.

---

## Package: a ceramic package drawn in the 3D editor

An MMIC die in a ceramic package with a lid on, **drawn in circuitRF's 3D editor**: the package in mil, the die's
layout in µm, placed inside it, and bond wires from the die to the package's leads. Two setups solve it with
**Palace**: the S-parameters through the package, and the resonances of the cavity under the lid.

## You can draw without a solver

The 3D editor is circuitRF's own. **Opening this workspace, orbiting, selecting, editing, placing cells, drawing
wires and ports, `check` and `explain` all work with no solver installed.** Only **Run** needs a solver: Palace
for **Package**, EMerge for **DFN Thru** and **Bench**. The first time you press it without one, the run is refused
with **Install …** — the expected first step, not a fault. Palace is built from source, which took 52 minutes on the reference machine below.

## What is here

| Cell | View | What it is |
|---|---|---|
| **Thru die** | schematic, symbol and layout, µm, `tech/mmic-gaas.ctech` | A 1000 × 600 µm GaAs die, 100 µm thick with a gold back side: a 75 µm line between two 100 µm pads. Both packages place it |
| **DFN Thru** | schematic, symbol, layout and 3D view, `tech/pcb-2layer_RO4350B_20mil_1oz.ctech` | The DFN board above |
| **Bench** | schematic | The circuit-against-EM comparison |
| **Package** | 3D view, mil, `tech/ceramic-package.ctech` | The package, drawn: floor, alumina base, die-attach pad on four vias, two leads, the die placed as `U1`, two bond wires, two ports, four walls and a lid |

The two technologies are different on purpose: a die is made in one process and packaged in another. A 3D view
places a layout through the layout's own technology, so the GaAs die sits in the alumina package exactly as
drawn.

**The package, dimension by dimension** (the cell's parameters and the 3D view's VARs, in the Variables panel):

- The cavity is `cav_w` × `cav_l` × `cav_h` = **400 × 320 × 40 mil** — three **cell parameters**. The floor, the
  base, the walls and the lid are written in terms of them, so changing one redraws the package; the die, its
  pad, the leads, the wires and the ports stay where they are.
- Walls `wall` = 20 mil thick, the floor `floor_t` = 2 mil, the lid `lid_t` = 5 mil (VARs). The floor, walls and
  wires are gold; the lid is a lid alloy of σ = 2 MS/m.
- The base is 5 mil of alumina (εr 9.8) over the whole cavity floor. The leads are 5 mil wide and 0.2 mil thick
  on it — 50 Ω — and 170 mil long, stopping 4 mil short of the walls.
- The die sits on a 46 × 30 mil gold attach pad, 0.5 mil thick, joined to the floor by four gold vias 4 mil across.
- Each wire is 1 mil gold, a ball on the die pad and a wedge on the lead, with an 8 mil loop.
- Each port is a 5 × 5 mil sheet at a lead's outer end, from the floor up to the lead: **floor (−) to lead (+)**.

**How the package was drawn** — every gesture is one the editor offers:

1. **Variables panel**: *Add* `cav_w`, `cav_l`, `cav_h`, `wall`, `floor_t`, `lid_t`; *Promote to Cell Parameter*
   on the first three.
2. **Box** (Shift+A B), material from the toolbar: one click, then the width, depth and height **typed**, as
   expressions (`cav_w + 2*wall`, Tab, `cav_l + 2*wall`, Enter, `floor_t`, Enter). The corner and the name typed in
   **Properties**. So for the floor, the base, the attach pad and the two leads.
3. **Cylinder** (Shift+A Y) for one via — radius `2`, height `5` — then **Array…**, 2 × 2 at 36 × 20 mil.
4. **Place Cell Instance…**: *Thru die*, View *Layout*, with the **bottom-centre** handle on the attach pad;
   renamed `U1`.
5. **Wire** (Shift+A W), ball–wedge: a click on the die pad, a click on the lead, `8` typed for the loop height.
   Properties' *Start* point then put each ball on its pad's centre line.
6. **Port**, on the YZ drawing plane at each lead's end: two corners.
7. **Box** again for the four walls and the lid — last, so they did not hide the inside while the rest was drawn.
8. **Simulate ▸ Setup Analyses…**: *Add* twice; *Driven* 2–30 GHz, 1,121 points; *Lid modes* set to
   *Eigenmode*, 1 mode above 20 GHz; on each, Quality *Draft*, element order `2`, "At metal and ports" `1`, Linear
   solver *Direct*; and every face of the air box set to **PEC** with **no padding**, from the box's face menu.

## First: why the air box is flush with the metal

The package is its own shield: floor, walls and lid enclose everything. So each setup's air box is set to lie
**exactly on the package's outer faces** — every face PEC, padding 0 — and nothing outside the metal is meshed.
Each face of that box lies wholly inside the floor, a wall and the lid, and circuitRF recognises a face covered
by metal and asks the mesh for none of it.

## The numbers, and where they come from

Every time and memory figure below was **measured once**, on an Apple M4 with 10 cores and 16 GB, running macOS
27.0, Palace 0.18.1 on 10 processes, and Gmsh 4.15.2. A time is the wall clock for the whole run, Gmsh and
Palace together; a memory figure is Palace's own peak over all its processes. Your machine will differ.


**`check`** on this workspace reports no error and four warnings, all expected. Two say that a cell's schematic
declares no analysis: the Bench does. Two say that the bonding tool has 103 µm beside the die where bond wires `w1`
and `w2` land, and needs 135 µm. The 135 µm is circuitRF's starting value; set your assembly house's own in the
assembly rule file.

## Driven: S-parameters through the package

Palace, 2–30 GHz, 1,121 points: **4 min 46 s**, peak **6.4 GB**. |S21| is **−0.41 dB** at the band centre, 16 GHz.
At 22.15 GHz it falls to **−5.35 dB**: a notch about 50 MHz wide. That notch is the lid's cavity mode below — the
package coupling the line to itself — and it is why the sweep has 25 MHz steps; at 0.5 GHz steps it is invisible.

## Lid modes: the cavity's resonance

Palace eigenmode, the one mode above 20 GHz: **35 s** of Palace, peak **4.0 GB**. The mode is at **22.16 GHz**
with a Q of **318** (the gold, the lid alloy and the two ports' 50 Ω all load it). It is the same resonance the
driven sweep's notch shows.

**The external check.** A rectangular cavity 400 × 320 mil and 40 mil high with a 5 mil alumina slab (εr 9.8) on
its floor has its lowest mode, from the closed form for a layered cavity, at **22.23 GHz**. That is the one
number here that is not circuitRF's own output. The package's mode is 0.3 % below it: the die, its attach pad, the
leads and the wires are what the closed form leaves out. The run of the package without its die, which would
split that difference, was not made.

## The settings traded away, and what they cost

Both setups use **Draft with element order 2**, "At metal and ports" (`EdgeRefinement`) **1**, and the **Direct**
linear solver — chosen so each runs in under five minutes on the machine above. What the alternatives measured:

| Setting | Driven | Lid modes |
|---|---|---|
| As shipped | 4 min 46 s, 6.4 GB | 35 s, 4.0 GB |
| Linear solver *Iterative* | 7 min 46 s, 3.5 GB; the same S-parameters | not finished after 10 min |
| Element order 1 (plain *Draft*) | 25 s, 1.9 GB; **no notch**, and \|S21\| up to 1.2 dB and 60° away | not run |
| "At metal and ports" 0.2 (the default) | not run | 2.16 M unknowns: not finished after 12 min |
| *Standard* (two refinement passes) | stopped after 14 min, in its second pass | not run |

The shipped settings refine nothing at metal because every wall here is metal, so the default refinement would
fill the whole 1 mm-high cavity with fine elements; the wires keep their own curvature sizing and the ports their
own. Order 2 is what resolves the resonance. *Direct* is what makes it fast enough.


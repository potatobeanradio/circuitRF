# DOH-7 (spike) — two dies in one package, from schematic to 3D

**Status: written 2026-12-17, not started.** Series overview: `brief-doh-0-overview.md`. Depends on nothing else in the series.
Fixes small defects it finds; anything larger goes to DOH-8 with a measured case.

Read: `docs/design/doherty-designer.md` §8.7 (the in-package output match and baseband), §8.9 (wire temperature), §8.10 (the
package); `docs/design/package-library.md` §4, §5.1; `docs/briefs/brief-package-3d-bodies-and-cutouts.md`; the **3D Package**
example (`DFN Thru` is the one-die version of this spike); `src/Design/Schematic/PackageInterior.cs`,
`src/Design/Layout/Footprints/{PackageBonds,InsideParts,PlacedPackages}.cs`, `src/Design/Layout/Lvs/PackageWires.cs`;
`docs/design/wbond.md` (arrays, return plane, wire temperature).

## Why

Every part of the Package component has been tested with one die. A Doherty puts two dies, two or four capacitor dies and up to
ten wire arrays in one package, with wires from die to die as well as die to lead, and a baseband network on the video leads. Phase
5 of the tool (DOH-12) will write exactly this as ordinary cells, so it must work by hand first. Only the circuit model of the package
has been checked for this case so far: harmonic balance through two of its leads matches the same leads drawn as L and C.

## What to build

A scratch workspace, not a test and not committed, holding one product cell:

- **Package:** CER-780S-4-2 in a board cutout on a 20 mil laminate board, flange grounded.
- **Two dies** of a die technology of their own: main and peaking, each with gate and drain pads and a grounded back. Sizes in the
  ratio of §5 (25 and 45 mm periphery), scaled down in pad count if that keeps the files small.
- **In the package:** a Cshunt capacitor die beside each die, and a 10 nF decoupling part behind each, with its series resistor.
- **Wire arrays:** gate leads to gates; drains to drain leads (series); drains to Cshunt (shunt); Cshunt to the decoupling part; the
  decoupling part to a video lead.
- **On the board:** 50 Ω lines to each lead, a quarter-wave bias line with its RF capacitor on each drain lead, and the video leads
  taken to a capacitor.

Then, in this order, each step through its CLI verb and once in the GUI:

| Step | Must hold |
|---|---|
| `check` on the schematic | No error; the flange warning absent |
| Update Layout | The package and the board are placed; the inside parts are reported as inside and not placed |
| Place the dies and capacitors on the flange | Each stands on the flange, in its own technology; overlapping parts stack in order |
| Draw the wire arrays | Each foot snaps to a bond spot or to a die pad at the right height; die-to-die arrays are computed over the flange |
| `lvs --recognize` | Clean: inside pins joined through the wires, both dies read in their own technology, the shunt and baseband nets matched |
| HB of the cell with ideal devices | Wire temperatures for every array, at average power; the shunt arrays hotter than the series ones at average power, as §8.9 predicts |
| New 3D View from Layout | Package body in the solve, dies on the flange, every wire standing on its spot; `em dryRun` lists the problem and refuses nothing |
| One EM solve, 2 GHz, one setup | Optional, and only with the machine free: S-parameters of the two drain paths, lead to lead |

## Report

A table of each step: worked, worked with a workaround (say which), or failed (with the smallest case). For each failure, whether it
is fixed here or sent to DOH-8. Also measure, from the dry run, what the 3D problem of a two-die package costs, so DOH-12 knows whether
an EM run of the whole package belongs in phase 5.

## Out of scope

Tests, except one for each small defect fixed here when it could return in silence. A real device model, optimization, the tool itself.

## Findings

Built in a scratch workspace: CER-780S-4-2 in a board cutout on the 20 mil two-layer board, main and peaking dies (3.0 and
5.4 mm, GaAs technology of their own, back metal), a 100 pF Cshunt die and a 10 nF + 0.5 Ω decoupling part beside each,
ten wire arrays (84 wires), 50 Ω lines, quarter-wave bias lines with 12 pF and 10 uF, video leads to 10 uF.

| Step | Result |
|---|---|
| `check` on the schematic | Worked. No error, no flange warning (S on ground) |
| Update Layout | Worked, CLI and GUI identical: package in its cutout, carrier pocket 0.92 mm, "6 parts inside PKG1 are not on the board". The GUI also seeds the `.wBond` sidecar; `new layout --from-schematic` does not (DOH-8) |
| Place on the flange | Workaround: the six placements written into the `.clay` (no headless place). In 3D every part stands on the flange top in its own technology. Stacking of overlapping parts not exercised here (held by `ADieStandsOnWhatIsUnderIt`) |
| Draw the wire arrays | Worked, through the layout editor's own wire tool, headless. Every array computed over the flange plane. **Fixed:** a foot beside a die's top pad took the height of the die's back metal, 100 µm down inside the die (two wires). Workaround: no headless Update Schematic from Layout; the drawn design was embedded by script |
| `lvs --recognize` | Clean with `--flat` after two fixes. **Fixed:** feet on a die with back metal were all on the back metal's net (gate shorted to drain); a 12 pF 0603 and a 10 uF 1206 in parallel reduced on the schematic but not on the board. Hierarchical: each die whose schematic is a model is descended into and its model elements reported missing, 9 errors (DOH-8) |
| HB, ideal devices | Worked, 0.4 s. Main at 20 dBm (25 V drain swing on 28 V), peaking off: HM (shunt) 218 °C, SM (series) 150 °C, the others 150 °C. At 30 dBm HM runs away (steady only to 74 % of its current). Shunt hotter than series, as §8.9 says |
| New 3D View from Layout | Worked with two workarounds: four edge port labels drawn by hand (Update Layout draws none for the schematic's pins) and a driven setup added by hand (the view is made with none). Package body in the solve, every die on the flange, every wire end on its lead or pad. `em --dry-run`: 0 errors, refuses nothing; 68 warnings are foot overhangs on the scratch dies' 100 µm pads, correct |
| EM solve | Not run: too large for this machine (below) |

Also fixed: `check`'s DRC and the Gerber export resolved a die's technology from the wrong folder, so its pads were checked and
exported as board copper. `check` now reports such a die as drawn against another technology, as the GUI does.

**What the 3D two-die package costs** (EMerge, one setup at 1.8 to 2.2 GHz, board 51 × 74 mm, 84 wires). The dry run takes 0.8 s and
gives no element count for EMerge, so the mesh was made alone (`--mesh-only`): 157,412 tetrahedra, 231,827 edges, 347,683
triangles, about 1.2 M unknowns at second order; 7 min 11 s, 5.7 GB peak. By the dry run's own rates a direct solve needs about
21 GB and an iterative one about 14 GB, against 17.2 GB here. A whole-package EM run does not belong in phase 5 on a 16 GB
machine; a region round the package, or a remote host, would.

**For DOH-8:**

1. `new layout --from-schematic` does not write the `.wBond` sidecar that the GUI's Update Layout seeds (`WBondCellSeeding`, in `src/Ui`).
2. The CER-780S-4-2 video-lead lands keep acute slivers where the bent lead meets the keep-out: two Top Copper Min Width errors.
   Smallest case: the land pattern alone on the two-layer board, `check`.
3. In 3D a foot on a top pad's far edge lands on the die's back metal and is lowered inside the die (`Em3dWires.PadUnder` takes the
   highest piece containing the point; the edge is outside the pad). Smallest case: a die with back metal, one foot on the pad's
   maximum-y edge.
4. Hierarchical LVS descends into a die whose schematic is a behavioural model and reports every model element missing. A die needs
   a way to be read as a leaf (owner's decision); `--flat` is the workaround.
5. The steps still need four workarounds the gate forbids: no headless placement, no headless Update Schematic from Layout, no layout
   pins or port labels from the schematic's pins, and a 3D view made with no setup.

Outside the series: the DC operating point of an HB run reports non-convergence (residual 1.1e-6) on a 28 V supply through a bias
line, a tee, an open 100 mil line and a 300 mil line to a 10 Ω Port; without the Port it converges. HB proceeds and converges.

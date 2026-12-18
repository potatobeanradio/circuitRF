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

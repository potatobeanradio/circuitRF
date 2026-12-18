# DOH-16 — user page and three examples

**Status: part a done 2026-12-18 — R-doh16-1 (user page), R-doh16-3 (note), and the first example of R-doh16-2 (a packaged device on a board). Part b done 2026-12-18: staged runs bound to the workspace's technology, example 1 re-made, the MMIC and the module examples built; all of R-doh16-1 to 3 done, with the limits each example states.** Series overview: `brief-doh-0-overview.md`. After the rest; each example can be written as
soon as the briefs it shows are done.

Read: `docs/design/doherty-designer.md` §1.1 (who it is for), §11.4, §13 step 10, §14 ("for the build"); the shipped examples and
`examples/examples.json`; the user-doc sources in `docs/user/src`.

## What to build

**R-doh16-1. A user page**: each phase with its plots, the decisions D-1 to D-13 in plain words, and the derivations behind every number
the Explain button shows (§11.4), so a designer can reproduce any of them by hand.

**R-doh16-2. Three examples**, each a workspace under `examples/`, with a README whose numbers the example's own test checks:
- **A packaged device on a board**: the B3 + B1 two-way of §5.3, in a cutout package with shunt wires and baseband network, placed and
  simulated. The first complete example (§14).
- **An MMIC**: a two-way on a die, combining node on the die.
- **A module with its driver**: two devices in one leadless package, with a driver stage.

**R-doh16-3.** Update the note: mark built what is built, and move the numbers the build measured into it.

## Gate

- Each example opens, runs and matches its README, through the GUI and the CLI, with no solver beyond what it states. One test per example checks its headline number.
- No example names a manufacturer, product or kit; the repository's vendor-name check passes on every file.

## Findings (part a: the user page, the note, the packaged example)

**R-doh16-1.** `docs/user/src/reference/doherty-designer.md` (in `_nav.txt` after the LC Filter Designer): opening it, the
window and every plot tab, D-1 to D-13 as thirteen rules in plain words, each step with its pages and buttons, the four
linearized levels, every Explain row's working (`src/Doherty/Working.cs`: steps 1, 2 and the driver), what is not built,
and the command line. No figures (the owner regenerates figures at the end of the series). DocGen run for this page and
`examples/index.md` only; it reports 13 other pages that would change (the neighbours' previous/next links and the
example's own README page, `examples/doherty-packaged/index.html`), left for the full regeneration, so the abstract's link
to the README page resolves only after it.

**R-doh16-3.** The note's status line, §13 with a Built column, a new §13.1 with each brief's measured numbers, §11.4 and
§14 marked. Nothing in the design was rewritten.

**R-doh16-2, example 1: `examples/Doherty Packaged`** (index row, a new "Doherty Designer" group, the abstract on the
examples page). Made only by the plugin, headless, through `circuitrf plugin run` with `--save-as`, `--action physical`,
`--action designInput` and `--place` (the README gives the commands); the only hand edits are deleting the `.cnl` beside
each drawn schematic and turning `ShowAirBox` on in the 3D view. 29 cells. Defaults except the package (CER-780S-4-2) and
the wires, 24 / 2 / 36 / 2 (main series, main shunt, peaking series, peaking shunt).

| Check | Result |
|---|---|
| `circuitrf check .` | 0 errors; 21 warnings, each a block's "no analysis" (as in the Hierarchy example) |
| `circuitrf lvs Doherty_pkg` | 0 errors, 1 warning (the flange: copper with no pin) |
| `circuitrf em Doherty_pkg.c3d --dry-run` | exit 0, nothing refused |
| `circuitrf hb Doherty_pkg_driveup.csch` (50 points) | 18 s Debug, 155 MB; at full drive 9.1 / 6.8 / **24.9** / 43.4 / 40.2 W and 16 / 15 / **41** / 56 / 49 % at 1805 / 1896 / 1987.5 / 2079 / 2170 MHz |
| README headline (test) | 24.9 W, 41 % at 1987.5 MHz: `DohertyPackagedExampleTests` runs that one HB point cold (1 s) and holds 22.5 to 27.5 W, 35 to 47 % |
| Designer's own numbers | Make physical: main series 0.29 nH (wants 0.05), main shunt 0.88 (met), peaking series 0.22 (wants 0.05), peaking shunt 1.19 (wants 2.12); Design input: "peak 22 W, worst η 0 %"; evaluator with the network's own values 57.3 dBm, 62 % at 8 dB |

**Traps found building it** (also in `examples/RESOLVED.md` and `src/Doherty/RESOLVED.md`):

1. **The Designer's staged runs do not take the workspace's board** (fixed in part b, below). Design input's path bench and Run (Packaged) simulate a
   staged `.cnl` outside the workspace, and `--workspace` does not bind a technology to a netlist outside it, so the
   product's 44 mil MLIN board lines take the default 1.6 mm, εr 4.4 substrate; the placed cells take the workspace's 20 mil
   board. The same netlist read 28.5 / 29.4 / 25.8 / 24.0 / 23.0 W staged against 10.0 / 2.3 / 38.5 / 42.8 / 39.8 W in the
   workspace (32/2/40/2 wires). So Design input matched the gates to the wrong board lines, and the Packaged Run's
   "HB / ev" table is not the placed design's. Not fixed (a platform change: bind the session's workspace technology in
   `simulate`, or have the plugin name the technology in its staged netlists). Stated in the README and the user page.
2. **The drawn product does not simulate the plugin's wires.** `derive` re-seats the wires from the layout
   (`SchematicFromLayout`), so the drawn `Doherty_pkg.csch` carries 7-point wire profiles with feet at the layout's die
   top, not the plugin's 4-point wires 0.1 mm up; HB of the drawn bench (24.75 W at the centre) and of the kept `.cnl`
   (38.5 W) differ. The example ships the drawing (examples carry no `.cnl`), so its numbers are the drawn design's.
3. **Wire counts past the pad fail LVS with no warning from the Designer.** Wires are spread across the whole die width,
   but the pad stops 50 µm short of the die's edge: 32 or 28 main series wires (16 or 14 per 12.6 mm die) put the
   outermost feet off the pad (LVS: "lands where there is no copper"), as did 40 peaking. 24 and 36 pass. Make physical's
   advice ("more or shorter wires") leads straight into it. DOH-13's packaged gate used 32/2/40/2 and never ran LVS.
4. **Placement keeps a `.cnl` beside every drawn schematic**, which `ExampleWorkspacesTests` refuses in an example; deleting
   them changed nothing `check`, `lvs` or `hb` reads.
5. **The bare amplifier carries the packaged input match**, so `Doherty_driveup` reads about 3 W in this workspace; the
   README says to read the packaged bench.
6. **The two shunt wires overheat**: thermal runaway reported in the shunt arrays at full drive near the centre (the
   scoreboard already showed the main shunt at 396 °C).

**Tests run:** `DohertyPackagedExampleTests` 1/1 (1 s); `ExampleWorkspacesTests` with it 25/25; `ExampleReadmeToolPromisesTests`,
`ExampleWorkspaceLoadsTests`, `ExampleWorkspacesOpenWhereTests` 11/11.

## For part b (the MMIC two-way, and the module with its driver)

- Make each with the plugin, headless, as part a did (`circuitrf plugin run … --save-as`, `--action …`, `--place .`),
  with `CRF_PLUGIN_PATH` at `src/Doherty.Plugin` and the plugin allowed in a scratch `CRF_STATE_DIR` preferences file; then
  delete the `.cnl` files and run `check`, `lvs` on each cell with a layout, and `hb` on the bench the README names.
- Build: *MMIC* and *Module*. Place's die technology is `../../tech/mmic-gaas.ctech` relative to a cell's layout
  (`PackagedSpec.DieTechRef`), so copy that technology into the workspace's `tech/`.
- Trap 1 above applies to any design with microstrip lines in what the Designer stages; an MMIC whose lines are TLIN is
  not affected, one with MLIN or a die-technology line is.
- Run LVS after Make physical's advice: more wires per die than the pad holds fail with no warning.
- Keep the headline test to one cold HB point (about 1 s here), and check that it lands where the swept run does.

## Findings (part b)

**Staged runs on the workspace's technology (part a's trap 1).** `PluginHostServices.Simulate`, which every staged
`simulate` passes through (Design input, Run, Make physical, Extract), now writes `technology "<the session workspace's
default>"` at the top of a staged netlist that names no technology and lies in no workspace of its own. Written into
the file, so the CLI on the same file with `--workspace` still reads what the host ran (PLG-4 Gate 1), and an opened
staged netlist resolves the same board. `--workspace`'s meaning for the run verbs is unchanged. Test:
`PluginHostServicesTests.AStagedLine_IsSimulatedOnTheWorkspacesTechnology` (an MLIN staged outside a GaAs workspace
reads the same Touchstone data as inside it; fails without the fix, 0.2 s).

**Example 1 re-made** with the same commands (24/2/36/2): Make physical unchanged; Design input now "peak 30 W, worst η
0 %, AM-PM 93°" (was peak 22 W). 13 schematics and the `.cdoherty` changed. HB of `Doherty_pkg_driveup`, highest over
the drive sweep (full drive): 136 W 41 % (same) / 90.6 W 36 % (same) / **27.3 W 29 % at 0.8 drive** (5.9 W, 5 %) /
44.7 W 48 % (same) / 37.6 W 57 % (same), 1805 to 2170 MHz; before: 9.1 / 6.8 / 24.9 / 43.4 / 40.2 W at full drive. The
Designer's own Packaged Run, HB / ev peak: 176/195, 91/89, 12/10, 44/44, 37/36 W, now close to the placed drawing (the
rest is trap 2). The centre's output falls past 0.8 of full drive (27 W to 6 W), stated in the README. `check` 0 errors,
21 warnings; `lvs Doherty_pkg` 0 errors, 1 warning (as before). The headline test now runs drive 0.8 at 1987.5 MHz cold
(27.32 W, 29.1 %, as the sweep) and holds 24.5 to 30 W, 25 to 33 %. `Doherty_driveup` (bare) reads about 9 W, not 3.

**Example 2: `examples/Doherty MMIC`** (index row in the "Doherty Designer" group, abstract on the examples page, linked
from the user page). Made only by the plugin, headless: n78 (3300 to 3800 MHz, one band), 5 W average, 28 V GaN at
28 V, Build MMIC, no package, Baseband on, one 5 W product, every Chain segment absent (both paths' wires and lead);
Design input ("worst η 62 %, peak 30 W, AM-PM 30°"), Place (18 cells). The README gives the commands; the only hand
edit is deleting Place's 18 `.cnl` files. Workspace made with `new workspace --tech mmic-GaAs_2LM_100um` (Place wrote no
layout, so the die technology `mmic-gaas.ctech` was not needed).

| Check | Result |
|---|---|
| `circuitrf check .` | 0 errors; 11 warnings, each a non-bench cell's "no analysis" |
| `circuitrf lvs .` | 0 compared, 18 skipped (no layouts), 0 errors |
| `circuitrf hb Doherty_driveup.csch` (50 points) | 1.6 s; peak 27.3 / 35.2 / **38.8** / 34.3 / 27.5 W, η at peak 54 / 60 / **65** / 66 / 64 %, η 8 dB below peak 60 / 61 / 59 / 63 / 59 % at 3300 / 3425 / 3550 / 3675 / 3800 MHz |
| README headline (test) | 38.8 W, 65 % at 3550 MHz full drive: `DohertyMmicExampleTests` runs that HB point cold (0.5 s; 38.76 W, 64.7 %, as the sweep) and holds 36 to 42 W, 60 to 70 % |
| Designer's own numbers | peak 32 W (45.0 dBm) designed; worst average η 64.9 % at 3300 MHz; main 4.0 mm, peaking 7.1 mm |

**Limits found:** (1) the Build choice changes nothing (Build is read and never used; the chain is what locks
segments); (2) Place writes no die layout and no on-die line without a package: an "MMIC" is a schematic of ideal lines
and lumped parts, and its combining node is a schematic node, so nothing uses the GaAs technology; (3) the input is the
assumed ideal transformer to each gate. All three are stated in the README and the first two on the user page.

**Example 3: `examples/Doherty Module`** (index row, abstract, linked from the user page). Made only by the plugin,
headless: B41 (2496 to 2690 MHz), 8 W average, 28 V GaN at 28 V, Stages *with driver*, Build Module, no package,
Baseband on, one 8 W product, each path's Lead row 0.224 nH (one pad of DFN-7x10-10, from the `package` host call);
Design input ("worst η 62 %, peak 53 W, AM-PM 49°"), Place (24 cells: the Doherty's, plus driver input, device, output,
interstage, `Doherty_doh` and the `Doherty_lineup` bench). Workspace from `new workspace` with its default board
technology. Hand edit: Place's 24 `.cnl` files deleted.

| Check | Result |
|---|---|
| `circuitrf check .` | 0 errors; 16 warnings, each a non-bench cell's "no analysis" |
| `circuitrf lvs .` | 0 compared, 24 skipped (no layouts), 0 errors |
| `circuitrf hb Doherty_lineup.csch` (100 points) | 82 s, exit 2: 2 points unconverged (vn 0.24 at 2544.5 and 2593 MHz). Top drive: 57.7 / 60.6 / **63.3** / 65.4 / 66.7 W, η from the one supply 50 / 51 / **51** / 52 / 54 %, 38 to 35 % at 8 dB below peak |
| `circuitrf hb Doherty_driveup.csch` (50 points) | 1.8 s; full drive 45.4 / 48.1 / 51.8 / 56.0 / 60.9 W, 47 to 52 %; 52 to 62 % at 8 dB below peak |
| README headline (test) | 63.3 W, 51 % at 2593 MHz, top drive (vn 0.3): `DohertyModuleExampleTests` runs that point cold (1.2 s; 63.26 W, 51.5 %, as the sweep) and holds 58 to 69 W, 46 to 56 % |
| Designer's own numbers | peak 50 W (47.0 dBm) designed; driver 2.4 mm class AB, K 0.49 to 0.53 (potentially unstable), its load chosen for 4 W (4.9 W delivered at the top drive) |

**Limits found:** (1) a leadless package cannot be named: the plugin wants drain leads named D1/D2 and the leadless
rows number their pads (so the package is only a lead inductance here); (2) as for the MMIC, no layout without a
package, and Build changes nothing; (3) 2 of the lineup's 100 points do not converge, so `hb` exits 2; (4) the driver
is potentially unstable and driven past its 4 W design load. All stated in the README; (1) on the user page.

**Tests run (part b):** `PluginHostServicesTests` 9/9 (the new one fails without the fix); `PluginCliVerbTests`,
`PluginFailureTests` 19/19; `DohertyPackagedExampleTests`, `DohertyMmicExampleTests`, `DohertyModuleExampleTests`,
`ExampleWorkspacesTests`, `ExampleReadmeToolPromisesTests`, `ExampleWorkspaceLoadsTests`, `ExampleWorkspacesOpenWhereTests`
38/38; `Firewall.Tests` 83/83. DocGen run for the two edited pages only; the three examples' README pages
(`examples/doherty-*/index.html`) wait for the full regeneration.


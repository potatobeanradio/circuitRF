# Brief VCK-1 — VACASK: discovery and install

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck1-<n>` · **Depends on:** — · **Design note:** `vacask-and-snp2le.md` V-1,
§2.1, §2.1.1, §2.2
**Area:** `src/Design/Em3d/SolverDiscovery.cs`, `src/Design/Em3d/Install` (recipes, installer, status, uninstaller),
`src/Design/Circuit` (a `VacaskLocator` beside `NgspiceLocator`), Settings ▸ Solvers (the Circuit group),
`src/Cli` (`solver`), the MCP `solver` tool, `src/Design/RESOLVED.md`.

## The gap

circuitRF finds and installs ngspice and the EM solvers, but has no way to find, install or remove VACASK, and no way to
build a solver whose upstream publishes no binary for the platform it runs on.

## Requirements

**R-vck1-1 — Discovery.** `SolverTool.Vacask`, appended to the enum so no stored value changes, and added to the
circuit tools list beside `Ngspice`. Search order as ngspice's: Settings path, `CIRCUITRF_VACASK`, PATH, the default
install folders, circuitRF's own solver home. The version comes from the program itself; find the flag that prints it
(and record it in `src/Design/RESOLVED.md`) rather than assuming one. A copy counts as usable only when it runs and
answers: on Linux the C-library floor is checked first, as the EM kernel's is, and a copy below it is reported with the
version it needs. VACASK's own Verilog-A compiler, which its packages carry beside `vacask`, is located too and reported
on the row; a copy without it is usable for everything except circuitRF's own Verilog-A devices (VCK-2).

**R-vck1-2 — Binary recipes**, on the existing schema, pinned to upstream release 0.3.4, every download checksummed:
- Linux x64: upstream's `linux-x86_64.tar.gz`, unpacked into the solver home (never the `.deb`: no root).
- Windows x64: upstream's `windows-x86_64.zip`.
- Windows arm64: the x64 archive with `"emulated": true`, which the row and the consent say, as ngspice's does. Tested on
  the arm64 Windows machine.
- Linux arm64: `ByHand`, naming upstream's build instructions.

**R-vck1-3 — The macOS source-build recipe** (note §2.1.1), one per architecture, on the pattern of
`palace-0.20.0-macos-arm64.json`:
- **Prerequisites**, each checked before anything is fetched and each missing one named with its remedy command:
  Apple's command-line tools, git, Homebrew, the Homebrew packages upstream's build names (LLVM of the version its
  compiler links, CMake, Ninja, bison, flex, SuiteSparse, OpenBLAS, Boost, a TOML parser, FFTW) and Rust at the version
  upstream names. The recipe never runs the package manager.
- **Steps**: clone VACASK at the release tag and check its commit; clone VACASK's Verilog-A compiler at the revision that
  release was built with (find it from the release; record where in the recipe's comment) and check its commit; build
  the compiler; configure and build VACASK against it with generic code generation (no AVX-512, as upstream's packages);
  install both into the solver home; write the record last, as Palace's recipe does, so a failed build is never found.
- **Progress** through the existing `lines` progress; the whole build's output in the install log; a failed step named
  with its last lines; **Cancel** kills the build and removes the partial home.
- **Measured** minutes and disk, from the real build on the development Mac (arm64), filled in from that run.
- Discovery runs the built `vacask` before reporting it usable, because it loads Homebrew libraries at run time.

**R-vck1-4 — Settings ▸ Solvers.** A VACASK row in the Circuit group under ngspice: where it was found, its version,
whether its compiler was found, Install…, Uninstall, the path field and its picker. On macOS the consent and the row say
"builds from source", with the measured time and disk, and list missing prerequisites with a copy button per remedy.
Uninstall removes the solver home and nothing else; on macOS its confirmation says the Homebrew packages are left as they
are. The Auto Convert Touchstone checkbox is VCK-7's, not this brief's. UiSnapshot PNG of the row found, not found, and
with missing prerequisites, looked at.

**R-vck1-5 — CLI and MCP.** `circuitrf solver` lists VACASK; `circuitrf solver install vacask` and `uninstall vacask`
run the same recipe, with the same progress lines and the same refusal for a missing prerequisite (each remedy
printed). The MCP `solver` tool reports it.

## Gates

1. **Recipe schema.** Every new recipe parses and checksums every download (the existing recipe tests).
2. **Discovery.** With a fake `vacask` on a temporary PATH answering with a version, the row and `circuitrf solver`
   report it; with one that fails to run, it is reported broken, not usable.
3. **Install, discover, uninstall** on Linux x64, Windows x64 and Windows arm64 (manual, recorded in
   `src/Design/RESOLVED.md` with the versions found).
4. **The macOS build**, run for real on the development Mac: installs, is discovered, runs a one-resistor deck, and
   uninstalls. Time and disk measured into the recipe. A cancelled build leaves no home and no record.
5. **Missing prerequisites.** With Homebrew's path stubbed absent, the install refuses before fetching anything and
   names each remedy.

## Not here

Running VACASK (VCK-3), the deck (VCK-2), the Auto Convert checkbox (VCK-7), a Linux arm64 build recipe.

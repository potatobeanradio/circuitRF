# Brief VCK-3 — The Solver row, and running VACASK

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck3-<n>` · **Depends on:** VCK-1, VCK-2 · **Design note:** `vacask-and-snp2le.md`
V-2, V-4, V-7, §2.3, §2.4, §2.6, §2.9
**Area:** `src/Core/Design/Analysis.cs` (the `Solver` key), `src/Engine` (a `VacaskRunner` beside
`src/Engine/Transient/NgspiceRunner.cs`), `src/RfCore/Spice/RawFileReader.cs`, the analysis cards
(`TranBodyViewModel`, `SpBodyViewModel`, the DC card), `NgspiceAvailability` (generalised), `src/Cli` (`dc`, `sparam`,
`tran`, `check`, `explain`), the MCP `run` tool, `src/Design/Remote`, `src/Engine/RESOLVED.md`.

## The gap

A VACASK deck can be written but not run, its results cannot be read back, and the cards have no way to choose it.
The transient card shows a greyed ngspice choice on a machine that has no ngspice at all.

## Requirements

**R-vck3-1 — The key.** `Solver=native|ngspice|vacask` on `dc`, `sparam` and `tran` (the others in VCK-4/5).
Absent means native. A value the analysis type cannot use (`Solver=ngspice` on `sparam`, for now) is refused by name.

**R-vck3-2 — The row's visibility** (note V-4). The Solver row is shown on a card when at least one external solver that
runs that analysis type is discovered, or the bench already names one. Otherwise there is no row and no space reserved
for one: the card is exactly today's card. When shown, its choices are native plus each discovered external solver that
runs the type, labelled with its version, tooltip naming its path. It follows discovery live (an install or uninstall
finishing, a path set in Settings) without reopening the card. A bench that names a solver that is not found keeps
`transient.md` D2's behaviour: shown, disabled, the note beneath, a run refused with the install verb, never native.
`NgspiceAvailability` becomes one availability source per external solver. The transient card's existing ngspice choice
follows the same rule, so its greyed state disappears on a machine with no external solver.

**R-vck3-3 — The runner.** `VacaskRunner` runs VCK-2's deck in a scratch folder under the run's output directory, on the
run's `RunControl` (killed on cancel, exit 130 from the CLI), VACASK's messages relayed verbatim and prefixed with its
name and version. A failed run (non-zero exit, a missing rawfile or vector) is a refusal carrying VACASK's last message.

**R-vck3-4 — Reading back.** `RawFileReader` reads each analysis's rawfile (binary and ASCII, real and complex), renames
through the map, and fills the native analysis's cubes (V-7): `OP.V` and the DC sweep's cubes; `S[freq, i, j]` with each
port's reference impedance; the transient cubes on the output grid, as the ngspice route does. Provenance carries
`Vacask.Version`, the deck's path and every approximate translation's note.

**R-vck3-5 — Sweeps.** A `parametric_sweep` around a VACASK analysis runs one VACASK process per point through the existing
sweep engine, with the directive override rule the CLI already follows.

**R-vck3-6 — `check` and `explain`.** Under `Solver=vacask`, `check` reports every refusal VCK-2's writer would make and
whether VACASK is found; `explain --analysis` names the solver and the program's path.

**R-vck3-7 — Remote.** A run with `host=<host>` and `Solver=vacask` runs there: `remote action=check` reports whether the
host has VACASK (found by the same discovery), and the deck's folder travels as a circuit run's inputs already do. A host
without it refuses before anything is sent.

## Gates

1. **Against VACASK** (skip with a reason when not discovered; run on the development Mac after VCK-1's build and on the
   Linux x64 VM): a lumped two-port's S-parameters native against `acsp`, complex VSWR 1.000 at every port with |ΔS|
   beside it; an RC and an RLC transient against `tran` on the output grid; a diode's and a BJT's operating point
   against `op`.
2. **Rawfile.** A committed VACASK binary and ASCII rawfile of the same run read to identical cubes.
3. **The row.** With discovery stubbed to find nothing: no Solver row on DC, S-parameter or transient cards, nothing
   moved; with VACASK stubbed found: the row, enabled, without reopening; a bench naming VACASK with none found: the
   disabled row and note, and the run refused. UiSnapshot PNGs, looked at.
4. **Cancel** leaves no process behind and writes no result.
5. **Unchanged.** Every existing bench with no `Solver` key gives the same cubes, value for value.

## Not here

AC (VCK-4), HB and oscillator (VCK-5), noise (VCK-6), Touchstone (VCK-7), VACASK's own sweep.

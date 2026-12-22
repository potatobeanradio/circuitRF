# Brief VCK-2 — The bench as a VACASK deck

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck2-<n>` · **Depends on:** — (VCK-1 only for the live gate) · **Design note:**
`vacask-and-snp2le.md` V-5, §2.5, §2.8; `transient.md` D7, §9.2
**Area:** `src/Core/Netlist/Spice` (the element and device tables, `SpiceDeckWriter`, `SpiceNames`), a new
`src/Core/Netlist/Vacask` writer, `src/Cli/Netlist.cs`, Generate Netlist in `WorkspaceViewModel`, the MCP `netlist`
tool, `docs/design/cli.md` (§46's neighbour), `src/Core/RESOLVED.md`.

## The gap

A bench can be written as a SPICE deck for ngspice's transient, and as nothing else. There is no VACASK deck, and the
element table that decides what translates exactly is written for one dialect.

## Requirements

**R-vck2-1 — One table, two writers.** The element table and the device parameter tables become dialect-neutral: each
row says what the element is, what it needs, and whether each dialect can express it exactly. `SpiceDeckWriter` keeps
writing exactly what it writes today (the ngspice decks are the gate), and a `VacaskDeckWriter` writes the same rows in
VACASK's dialect. A row one dialect cannot express is refused by name for that dialect only.

**R-vck2-2 — What VACASK's dialect needs**, each confirmed against upstream's documentation and recorded in
`src/Core/RESOLVED.md`:
- Sources, controlled sources (all four), mutual coupling and behavioural sources are built in.
- Resistors, capacitors, inductors and the SPICE-family devices are Verilog-A models that ship with VACASK, loaded by
  name with `load`. Their parameters are the SPICE3 ones the existing device tables map, so the same table decides what
  is exact. A resistor with `Noise=off` (S2L-3; until then, none exist) is written `noisy=0`.
- circuitRF's own Verilog-A devices are loaded from their `.va` source so VACASK's own compiler builds them; the deck's
  folder carries the sources. A copy of VACASK with no compiler (VCK-1) refuses such a bench by device.
- Harmonic-dependent terminations (a `P1Tone` with a non-default `Z[k]`, a Tuner, a harmonic-termination block) are
  refused by name.
- Names: sanitised and mapped as `SpiceNames` does, the map in the deck's header, each element line carrying its
  circuitRF path as a comment.

**R-vck2-3 — The analyses.** One deck holds every analysis the bench asks of VACASK in one control block, each writing its
own rawfile named after the analysis. This brief writes DC (`op`, and a DC sweep as VACASK's sweep), S-parameters
(`acsp`, each Port as a source plus series resistor; a complex or frequency-dependent port impedance refused) and
transient (`tran`). Later briefs add AC (VCK-4), HB and shooting (VCK-5) and the noise analyses (VCK-6) as rows of the same
writer. The approximate translations `SpiceLines=rlgc` and `SpiceFit=yes` are written for VACASK exactly as for ngspice,
with the same notes.

**R-vck2-4 — `netlist` writes it.** `circuitrf netlist <bench> -o out.sim` writes the VACASK deck; `--dialect vacask|ngspice`
says it outright and overrides the extension; `--analysis A1,A2` limits the analyses; by default every analysis of the
bench that VACASK can run is written, whatever its card's solver. Beside the deck: the Verilog-A sources it loads and a
one-line `README` naming the bench and circuitRF's version. An analysis the dialect cannot run is listed on stderr as
skipped, and a bench with none is refused. MCP `netlist` takes `dialect` and `analyses`.

**R-vck2-5 — Generate Netlist.** Writes the `.cnl` as today, and when the bench has an analysis whose solver is VACASK,
also `<bench>.vacask.sim` and its files beside it; likewise `<bench>.ngspice.cir` when one names ngspice. One Messages line
per extra file. With no external solver named, it writes exactly what it writes today.

## Gates

1. **ngspice unchanged.** Every committed ngspice deck test passes unchanged, byte for byte.
2. **Golden decks.** One small bench per VACASK table row, its deck committed under `testdata/vacask/` and compared as
   text.
3. **Refusals.** Every row refused for VACASK refuses by name, in `netlist` and in `check`.
4. **Live** (skips with a reason when VACASK is not discovered): every golden deck runs to completion under VACASK with
   exit 0.
5. **Generate Netlist.** A bench with one VACASK analysis gets the extra file; a native-only bench gets none.

## Not here

Running the deck and reading results (VCK-3); Touchstone conversion (VCK-7); keeping the hierarchy as subcircuits.

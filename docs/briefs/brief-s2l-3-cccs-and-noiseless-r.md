# Brief S2L-3 — Current-controlled sources and a noiseless resistor

**Series:** S2L-1 … S2L-6 · **Tag:** `R-s2l3-<n>` · **Depends on:** — · **Design note:** `vacask-and-snp2le.md` S-5,
§4.5
**Area:** `src/Core/Devices` (new `CccsModel`, `CcvsModel`; `ResistorModel`), the component-model factory, the library
palette and symbols, the noise engines (`SParameterNoise.Sources` and the HB noise sources), the transient engine, the
SPICE and VACASK writers and the SPICE reader, `testdata/`, `src/Core/RESOLVED.md`.

## The gap

A lumped-element model written by an external fitter uses a current-controlled current source and resistors that must
not count as noise sources. circuitRF has neither, so such a model cannot be drawn as a circuitRF cell and run by every
engine.

## Requirements

**R-s2l3-1 — `CCCS` and `CCVS`.** Two components on `ComponentModel`, each controlled by the current through a named
`IProbe` (`Probe="<instance>"`), gain `F` (A/A) or `H` (Ω), linear stamps for DC, S-parameters, AC, HB and transient.
Symbols in the library palette beside `VCCS`/`VCVS`. Noiseless, as the voltage-controlled ones are. A missing or
non-`IProbe` control is refused by name at elaboration. Read and written by the `.cnl`, the SPICE reader and writer
(`F`, `H`) and the VACASK writer (`cccs`, `ccvs`).

**R-s2l3-2 — `Noise=off` on `R`.** A resistor whose thermal noise no engine counts: S-parameter noise, HB noise, the
oscillator's phase noise, and every external deck (`noisy=0`). Default `on`; a bench without the key is unchanged. On the
resistor's parameter list, under its advanced keys.

**R-s2l3-3 — Golden references.** For each source, a two-port whose S-parameters are known in closed form, and a
transient against its analytic answer.

## Gates

1. Both sources' golden tests at 1e-9.
2. A `Noise=off` resistor in an attenuator: the attenuator's native noise falls by exactly its share; with every
   resistor `Noise=off`, zero.
3. Round trip: `.cnl` → SPICE deck → reader gives the same netlist for both sources.
4. Every existing noise test unchanged.

## Not here

A noiseless capacitor or inductor (they carry no noise already).

## Status (2026-12-21)

Done: R-s2l3-1 (`CCCS`, `CCVS`: models, factory, palette and symbols, the `.cnl`, the SPICE reader and writer, the VACASK writer), R-s2l3-2 (the switch was
already the elaborator's for every part and every noise engine; the external decks now say `noisy=0`) and R-s2l3-3 (closed-form two-ports at 1e-9, a transient
against its analytic answer, DC and harmonic balance). Gates 1 to 4 are `tests/Ui.Tests/CurrentControlledSourceTests.cs`, `NoiseOffResistorTests.cs`, the round trip
in `Transient/SpiceDeckWriterTests.cs`, and the existing noise tests unchanged. Detail: `src/Core/RESOLVED.md`.

# Brief VCK-5 — Harmonic balance and shooting on VACASK

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck5-<n>` · **Depends on:** VCK-3 · **Design note:** `vacask-and-snp2le.md` V-3,
§2.3, §2.4, §2.7
**Area:** `src/Core/Design/Analysis.cs` (`Method`, `TStab`), VCK-2's VACASK writer, `VacaskRunner`, the HB and oscillator
result writers, `HbBodyViewModel`, `OscBodyViewModel`, `src/Cli` (`hb`, `osc`), the MCP `run` tool.

## The gap

Nothing in circuitRF finds a periodic steady state by integrating one period in time, which hard-switching circuits and
dividers need when harmonic balance would need very many harmonics, and nothing lets a harmonic-balance result be
checked against a second engine.

## Requirements

**R-vck5-1 — Keys.** `Solver=vacask` on `hb` and `osc`. `Method=hb|shooting` on `hb` (default `hb`), and on `osc` only
`shooting`, which is VACASK's only free-running method. `TStab` (the stabilisation transient's length; default ten
periods). `Method` and `TStab` are refused with `Solver=native`.

**R-vck5-2 — `Method=hb`.** VACASK's `hb` with the bench's tones as `freq`, `MaxHarm` as `nharm`, the IM order as
`immax` with the truncation that matches the native spectrum's. Its phasors go into the native HB's spectra, by the same
frequency grid; a frequency the two grids do not share is a refusal naming it, never an interpolation.

**R-vck5-3 — `Method=shooting`.** VACASK's `pss` with `tper` = 1/fundamental, `maxharm` = `MaxHarm`, `tstab` = `TStab`.
Every recorded voltage and current of the period is taken through the FFT onto harmonics 0…`MaxHarm` and written as the
native HB writes them, plus the period itself as `V[net, time]` and `I[probe, time]`. More than one incommensurate tone
is refused: one period has to contain the drive. A drive sweep runs one shooting solve per point and may warm-start each
from the last (VACASK's stored solution), recorded in `src/Engine/RESOLVED.md` if used.

**R-vck5-4 — Oscillator.** `pss oscillator=1`, `tper` from the card's frequency guess, kicked off its operating point by an
initial condition on the card's oscillator node. The result fills the native oscillator analysis's cubes (frequency,
spectra at the found frequency). Phase noise is VCK-6's.

**R-vck5-5 — The cards.** Under VACASK the HB card shows the **Method** row (harmonic balance / shooting) and, with
shooting, **TStab**; the oscillator card shows TStab. Neither row exists with native, so no native card changes. UiSnapshot
PNGs, looked at.

**R-vck5-6 — Measurements and presets** work unchanged on both methods: Pout, gain, PAE and the HB preset read the same
cubes.

## Gates

(Skip with a reason when VACASK is not discovered.)
1. **Diode multiplier**: harmonic powers, native HB against VACASK `hb` and against shooting, within ±0.01 dB.
2. **Switched mixer**: native HB at a high harmonic count against shooting, conversion gain within ±0.01 dB.
3. **Oscillator**: a cross-coupled LC oscillator's frequency and fundamental amplitude, native against shooting, within
   0.1 % and ±0.05 dB.
4. **Refusals**: two incommensurate tones under shooting; `Method` with native; a frequency not on both grids.
5. **Unchanged**: every existing HB and oscillator bench gives the same cubes, value for value.

## Not here

Small-signal sidebands and noise (VCK-6); loadpull and pursuit on VACASK (refused: note §2.3).

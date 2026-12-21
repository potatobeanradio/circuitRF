# Brief VCK-6 — Small-signal and noise analyses on VACASK

**Series:** VCK-0 … VCK-8 · **Tag:** `R-vck6-<n>` · **Depends on:** VCK-3, VCK-5 · **Design note:**
`vacask-and-snp2le.md` §2.3, §2.7; `hb-noise.md` §5, §6, §10; `sparameter-noise.md`; `stability-wsprobe.md` §10.1
**Area:** VCK-2's VACASK writer, `VacaskRunner`, the S-parameter noise cubes (`src/Engine` beside `SParameterNoise`),
the HB small-signal and noise result writers, the oscillator phase-noise writer, the cards, `src/Engine/RESOLVED.md`.

## The gap

A VACASK run gives large-signal and linear answers but none of circuitRF's noise or small-signal results: an
amplifier's noise parameters, a mixer's conversion gain and noise figure through a switching LO, a transient with noise,
an oscillator's phase noise. All of these are v1.

## Requirements

**R-vck6-1 — HB small-signal sweep.** The HB card's existing `SSStart`/`SSStop` (and their companions) write VACASK's
`hbac` under `Method=hb` and `pac` under `Method=shooting`, the input at the bench's small-signal source and every
sideband the native small-signal result carries. Filled into the native small-signal cubes.

**R-vck6-2 — HB noise.** `Noise=yes` with `NoiseIn`, `NoiseOut` and `NoiseSideband` writes `hbnoise` (under `hb`) or
`pnoise` (under `shooting`), output and input at the spurs or harmonics those keys name. Output noise and gain give the
NF exactly as `hb-noise.md` §5–§6 defines it, from the same quantities; a quantity VACASK does not report is refused by
name rather than estimated.

**R-vck6-3 — S-parameter noise.** `Noise=yes` on `sparam` with `Solver=vacask`. VACASK's `noise` gives one output's
noise density at a time, not the correlations between ports, so the deck adds noiseless sensing outputs from which
circuitRF assembles the ports' noise correlation matrix:
- the ports terminated in their reference resistance with `noisy=0`, so only the circuit's own noise is counted;
- for each port voltage, one output; for each pair (i, j), one output of their sum and one of v_i plus a scaled time
  derivative of v_j (a noiseless controlled-source network: the derivative supplies the quadrature, its scale known at
  each frequency and divided out), from which the real and imaginary parts of the cross-density follow;
- with the S-parameters from the same deck's `acsp`, the noise-wave correlation matrix, and from it the native cubes
  (noise parameters, NF at the ports' impedance) by the formulas `sparameter-noise.md` already uses.
Derive the combination exactly in `src/Engine/RESOLVED.md` before writing it.

**R-vck6-4 — Transient noise.** `Noise=yes` on `tran` with `Solver=vacask` writes VACASK's transient noise
(`noisefmax` from a new `NoiseFMax` key, default the highest frequency the output grid resolves; `NoiseSeed`, default 0,
so a run repeats). Refused with native and ngspice.

**R-vck6-5 — Oscillator phase noise** (note §2.7). `pnoise` on the oscillator's shooting solution, run with the
oscillator flag set to a value that suppresses its own warning, gives the far-from-carrier phase noise. circuitRF
completes it close to the carrier: the phase-diffusion constant c = L(Δf)·Δf²/f0², read where the curve falls at
20 dB/decade, gives the Lorentzian f0²·c / ((π·f0²·c)² + Δf²). Below ten times its half-width π·f0²·c the result is the
Lorentzian; above, VACASK's curve as it is. Into the native phase-noise cubes, with the note "far from the carrier:
VACASK pnoise; close in: circuitRF's completion below <f>". A curve with no 20 dB/decade region inside the offsets asked
for is refused with the reason, rather than fitted.

**R-vck6-6 — The cards.** No new rows: these are the keys the native cards already show; under VACASK they are enabled
where this brief supports them, and `NoiseFMax`/`NoiseSeed` appear under More on the transient card with VACASK.

## Gates

(Skip with a reason when VACASK is not discovered.)
1. **Passive two-port noise**: a lossy attenuator's noise parameters, VACASK against native and against kT(I − S·Sᴴ),
   VSWR between the two Γopt values and |ΔNFmin| below 0.01 dB.
2. **Active two-port**: a BJT stage's NFmin, Rn and Γopt, native against VACASK.
3. **Mixer**: conversion gain and NF of a diode or switching mixer, native HB against `hbac`/`hbnoise`, and against
   `pac`/`pnoise` under shooting, within ±0.1 dB.
4. **Oscillator phase noise**: an LC oscillator's L(Δf) native against the VACASK route at offsets from 1 kHz to 10 MHz,
   within 1 dB far out and 2 dB close in; the join note present.
5. **Transient noise**: a resistor's noise voltage spectrum from a VACASK transient against 4kTR, within the scatter of
   the record, stated in the test.

## Not here

AC noise; phase noise from a transient-noise record.

## Status (2026-12-21)

VACASK 0.3.4, the version the installer fetches, has no `pac`, `hbnoise` or `pnoise` (its analyses are `op`, `dcinc`, `dcxf`, `ac`,
`acxf`, `acstb`, `acsp`, `noise`, `tran`, `pss`, `hb`, `hbac`). Owner decision: build what 0.3.4 supports and refuse the rest by name.

- **Done:** R-vck6-1 under `Method=hb` as S-parameters under drive (`SParams=yes`, `hbac` per excited port); R-vck6-3; R-vck6-4;
  R-vck6-6 (Noise, NoiseFMax and NoiseSeed on the transient card under More, enabled with VACASK; the HB card's Noise box and the
  S-parameter card's per-part box are off with VACASK). Gates 1, 2 and 5, and an `hbac` gate, in `tests/Ui.Tests/Vacask/VacaskNoiseTests.cs`.
- **Refused by name, waiting on a VACASK that has the analysis:** R-vck6-1 under shooting (`pac`), R-vck6-2 (`hbnoise`, `pnoise`),
  R-vck6-5 (the oscillator's phase noise and its close-in completion), and with them gates 3 (the mixer) and 4.
- Derivations and measured numbers: `src/Engine/RESOLVED.md`, "Noise, small-signal and the VACASK that is installed".

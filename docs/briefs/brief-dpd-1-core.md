# Brief DPD-1 — DPD DSP core in RfCore (Phase 1)

**Design:** `docs/design/dpd.md` §2 (layering, RfCore row) and §4 (drive, D10). Scope: the pure DSP library and its
synthetic-plant tests only. No engine call, no analysis card, no UI (those are DPD-2).

## Built (`src/RfCore/Dpd/`)
| File | Content |
|---|---|
| `DpdBasis.cs` | `DpdModelSpec` (memoryless, MP, GMP; odd-only), term list, Φ columns, Φc, memory span, FLOP estimate |
| `DpdSolve.cs` | column-scaled complex Householder QR; LS (back substitution) or ridge (SVD of R, λ fixed or GCV); cond Φ, ‖c‖ |
| `DpdAlign.cs` | integer + fractional delay (cross-correlation, parabola, golden section), complex gain; spectral or Kaiser-sinc shift |
| `DpdModel.cs` | fitted model (spec + coefficients), Fit / Apply, JSON save / load |
| `DpdMetrics.cs` | NMSE against the original x, binned AM-AM / AM-PM, mean power (PSD/ACLR/CCDF stay in `SignalMeasure`) |
| `DpdLearning.cs` | `DpdDrive` (Pin, or target Pout in one step from a probe run, D10), `DpdIla` (indirect learning, gain modes) |
| `DpdSyntheticPa.cs` | Wiener-Hammerstein (FIR - Saleh - FIR) plant, seeded GMP-truth plant |

## Requirements
- **R-dpd-1** GMP basis exactly as `dpd.md`/build prompt (indices from 0, lagging and leading blocks). MP = aligned block.
- **R-dpd-2** LS and ridge (λ relative to unit column energy; auto by GCV); cond Φ and ‖c‖ returned with every fit.
- **R-dpd-3** Alignment to ±0.01 sample and complex gain, periodic and non-periodic records.
- **R-dpd-4** ILA with TargetPout / SmallSignal / PeakPreserving gain; training and validation on different halves.
- **R-dpd-5** Drive by Pin, or by target Pout reached approximately in one step (no matching loop); actual vs target reported.
- **R-dpd-6** Deterministic: same input, bit-identical coefficients and metrics.

## Tests (`tests/RfCore.Tests/Dpd/DpdCoreTests.cs`, all pass)
AT1, AT2, AT3, AT4, AT5 (4 cases), AT6 (MP, GMP), AT11, D10. `DpdReportDump` writes the gate-report data when
`DPD_REPORT_DIR` is set. The 16 internal-invariant exception texts are on the firewall allow-list; user input will be
validated by the card with coded Diagnostics (DPD-2).

## Finding carried into DPD-2
The result is limited by PA headroom (saturated output over G·peak of x), not by the model, solver, order or sample rate:
at −1.5 dB headroom ACPR1 stops near −54 dBc with ACPR2 regrowth and coefficient growth; at +0.3 / +1.8 dB it reaches
−71 / −79 dBc (GMP −82). DPD-2 shows the headroom per run and warns when it is negative.

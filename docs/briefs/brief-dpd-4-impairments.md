# Brief DPD-4 — transmitter / observation impairments and IQ-imbalance-aware DPD (Phase 4)

**Design:** `docs/design/dpd.md` §9.

## Built
| File | Content |
|---|---|
| `src/RfCore/Dpd/DpdImpairments.cs` | `DpdTxImpairments`, `DpdOrxImpairments`, `DpdImpairments` (DAC, ZOH, Butterworth, IQ imbalance + skew, LO leakage, phase noise, CFO, AWGN, ADC, shared LO), `DpdIqCorrector` |
| `src/RfCore/Dpd/DpdBasis.cs` | conjugate block `Kq`/`Lq` (`DpdTerm.Conj`) |
| `src/Core/Design/DpdAnalysis.cs` | keys ConjK, ConjM, IqCorrector, IqTaps, Tx*, LoShared, Orx*, ImpSeed |
| `src/Engine/Dpd/DpdRunner.cs` | TX blocks in the plant, ORx on the identification's view, corrector, `Image_dBc`, CFO-tracked EVM |
| `src/Ui/...DpdBody*` | Impairments section (IQ-aware DPD, TX, ORx) |

## Requirements
- **R-dpd4-1** Every switch off = bit-identical to the ideal path.
- **R-dpd4-2** Image level = −IRR of the set imbalance; filter, ZOH, quantisation and phase noise follow their equations.
- **R-dpd4-3** Metrics on the true PA output; the identification sees the ORx view.
- **R-dpd4-4** With TX IQ imbalance, conjugate DPD beats plain DPD on image and EVM (acceptance test 9).

## Tests (`tests/RfCore.Tests/Dpd/DpdPhase4Tests.cs`, all pass): IMP, AT9, SEN.

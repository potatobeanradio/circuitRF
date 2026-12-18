# Brief DPD-3 — model library, pruning, learning, solvers, model sweep (Phase 3)

**Design:** `docs/design/dpd.md` §8. Builds on DPD-1 (RfCore core) and DPD-2 (the `type=dpd` analysis).

## Built
| File | Content |
|---|---|
| `src/RfCore/Dpd/DpdBasis.cs` | `DpdModelKind.Volterra` / `Ddr`, `DpdTerm` product lags, `DpdModelSpec.R` and `Keep`, `FullCount`, `IdentityIndex`, term labels, FLOPs per term |
| `src/RfCore/Dpd/DpdSolve.cs` | `DpdSolver.Rls` / `Lms`; `Omp`, `Lasso` term selection (`DpdSelection`) |
| `src/RfCore/Dpd/DpdLearning.cs` | `DpdDla` (damped Gauss-Newton), `DpdIla.Prune`, pruning in the loop, ILC + model fit (`DpdIlcOptions.FitModel`) |
| `src/RfCore/Dpd/DpdSweep.cs` | candidate grid, offline post-inverse scoring, OMP path, Pareto marking |
| `src/Core/Design/DpdAnalysis.cs` | keys R, IlcFit, Forgetting, LmsStep, Epochs, Prune, PruneTerms, Sweep, SweepModels, SweepK, SweepM, Verify |
| `src/Engine/Dpd/DpdRunner.cs` | model / solver / learning dispatch, model-size and list checks before any run, `Sweep` cube, ILC bound cubes |
| `src/Engine/Dpd/DpdDiagnostics.cs` | `dpd.model.too-large`, `dpd.sweep.bad-list` |
| `src/Ui/...DpdBody*` | Volterra / DDR / DLA / rls / lms in the lists; DDR R and Prune on the card; RLS / LMS and the model sweep under More |
| `src/Cli/Dpd.cs` | prints the `Sweep` table |

## Requirements
- **R-dpd3-1** Volterra = all odd-order products up to K over M lags; DDR R >= K equals Volterra; R = 0 and M = 1 equal the odd memoryless polynomial.
- **R-dpd3-2** OMP / LASSO keep the linear term and exactly PruneTerms terms.
- **R-dpd3-3** RLS with forgetting 1 returns the LS answer.
- **R-dpd3-4** DLA uses the true plant error; ILC is the upper bound of every parametric model (acceptance test 7).
- **R-dpd3-5** The sweep costs no circuit runs unless Verify > 0.
- **R-dpd3-6** No input that is refused may start a circuit run first.

## Tests (`tests/RfCore.Tests/Dpd/DpdPhase3Tests.cs`, all pass)
VOL, PRN (OMP, LASSO), ADP, DLA, AT7 (with ILC fit), SWP. DPD total 26 / 26.

## Not built
Orthogonal MP, LUT, Hammerstein / Wiener / W-H models, EMP (Tier-1 table): not part of the Phase 3 gate.

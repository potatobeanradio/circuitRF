# PCM-8 — refine where the solved current says so (Part A spike, Part B build)

Series overview: `brief-pcm-0-overview.md`. Depends on PCM-6. Read `PlanarAdaptiveSweep.cs` (adaptive
in frequency, for its stopping logic), `PlanarLocalGrid.cs` (how a block splits), `SymmetricFactorization.cs`,
and `src/Engine/Mom/CLAUDE.md` §5 on what the mesh frequency trades.

## Why

Every planar mesh today is set before the solve: cells per wavelength, cells across a conductor, the
edge fan, the mesh frequency. Those are good defaults, but they cannot know where the current is
actually changing, so the user tunes density by hand and re-runs to see whether S moved. Discussion
95's point 4 asks for refinement only where it is needed. The local grid does that from the geometry.
This brief does it from the solution, and stops when S stops moving.

## What makes it cheap here

The MoM matrix is complex-symmetric (that is why the solve is an LDLᵀ). For an S-parameter target
S_ij, the adjoint problem's solution is the forward solution driven at port i, which the run already
has. A target-weighted error indicator per element needs **no extra solve**. It costs only the
residual of the coarse solution tested against a refined basis, weighted by the adjoint current.

## Part A — spike

1. **Indicators.** On three fixtures (the GaAs starter line with a stub, `MCurvePCell`, the
   chamfered pad), compute per element:
   - (i) a smoothness indicator: the jump of the solved surface charge between neighbours, times the
     element size;
   - (ii) a target-weighted residual: split each element into its children (a block into its 2×2, a
     triangle into 4, a rotated rectangle into 2 along the edge), fill only the child–coarse
     interactions, and weight the coarse solution's residual on the children by the adjoint current.
   Measure the cost of (ii): the extra fill is O(N_children × N).
2. **Does the indicator point at the right place?** For each element, refine it alone and measure the
   true change in S. Rank-correlate that against each indicator. Report the correlation and the
   fraction of the true change captured by refining the top 10 % / 20 % by each indicator.
3. **Convergence.** Run the loop (solve at the mesh frequency → indicator → refine the top fraction
   with 2:1 balance kept → re-solve) to a stopping tolerance on S. Stop when the complex VSWR between
   successive reflections is ≤ 1.005 and |ΔS| ≤ 1e-3 on every entry. Compare N and total time against
   uniform refinement reaching the same S, and against today's default mesh.

**Gates for Part B.** The best indicator captures ≥ 70 % of the true change from refining its top
20 %. The loop reaches the tolerance with fewer total unknowns than uniform refinement on all three
fixtures. Total time (all passes) is reported against a single run at today's default. No pass mark on
time; the owner weighs it.

## Part B — build (only if Part A passes)

- **R-pcm8-1** — An opt-in setting, `AdaptiveMesh` (off), with a maximum pass count and the stopping
  tolerance in the units above. `.cem` keys, the panel, the CLI reference. When off, nothing changes.
- **R-pcm8-2** — Refinement acts through the existing machinery: a local-grid block splits toward its
  elementary cells, a band element splits within the band with the quality bound kept. Elementary grid
  cells may split below the grid only if Part A showed it was needed, and that is its own decision.
- **R-pcm8-3** — Between passes, fill entries for pairs whose elements did not change are carried
  over, keyed on the elements' geometry. The factorisation is redone each pass.
- **R-pcm8-4** — The run reports a pass table (N, the S change, time) as a finding, and the result's
  provenance carries the final mesh hash and the pass count. A run that hits the pass limit before the
  tolerance says so in its findings. It does not stop silently.
- **R-pcm8-5** — Preflight: the dry run reports the first pass's N and the worst-case N at the pass
  limit, against the machine limit, so the verdict is honest before the run starts.
- **R-pcm8-6** — Cancellation at pass boundaries, with progress shown as passes.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §PCM-8 (Part A's correlation and convergence tables first).

# PCM-6b — the band on layered stacks, on several levels, and in the accelerated solve

Series overview: `brief-pcm-0-overview.md`. After PCM-6. **Part A comes before PCM-7**, which builds via walls on a
multi-level band. Part B can be built on its own.

Read first:
- `src/Engine/Mom/RESOLVED.md` §PCM-4 (the band fill), §PCM-6 (what a band run solves today, and what it refuses), and
  §MIM-3, §MIM-8 and §P12 (the layered fill, its shallow images, the bordered accelerator);
- `PlanarBandFill.cs`;
- `PlanarFill.MultiLevelPairings` and `FillMultiLevelLower`;
- `ShallowImageCore.cs`, `ViaZIntegral.cs`;
- `PlanarAim.cs`, `PlanarAimGeometry`, `PlanarAimBordered.cs`.

## Why

A band run solves today only on one conductor level over one dielectric, with the dense solve. Two gaps follow.

**Gap 1: no band on a layered stack or on more than one level.** `PlanarBandFill` takes one `PlanarKernelPair`. A
problem that needs the general kernel is refused by name (`PlanarBandMesh.MultiLevelRefusal`, in both the run and the
preflight): more than one level, a via, or a stack of several dielectrics. That covers:

- **every layout on the shipped MMIC technology**, whose stack is layered even for a single-level line. MCurvePCell, the
  curve the series was started for, is refused on its own technology.
- every multi-level board. In PCM-6's every-example table, Balun and Interdigital were refused this way.
- PCM-7 too: it assumes a band on two levels.

**Gap 2: no band in the accelerated solve.** Its auxiliary grid projects rectangles and their rooftops; a band element is
refused by name (`AcceleratedRefusal`). The accelerated solve is how a large board runs at all past the dense ceiling.
Those boards are also where the band saves the most: Unequal 13,552 → 9,829 unknowns and Broadband 14,626 → 10,504 in
PCM-6's table.

Neither gap may be closed by approximation. A band element read as its bounding rectangle, or a layered pair filled with
the one-slab terms, gives a smooth, plausible and wrong answer. That is the class of error PCM-6's refusals exist to
prevent.

## Part A — the band fill on the general kernel

**R-6b-1 — one level on a layered stack.**
- The band rows take their terms from the (level, level) pairing that `MultiLevelPairings` resolves for that level:
  TermsA, TermsQ and their remainders.
- **Include MIM-8's shallow images.** On a thin passivation or cover layer, `MultiLevelPairings` subtracts the
  unresolved images from the near pairs (ShallowQ) and integrates them in closed form (`ShallowImageCore`), and it gives
  the far pairs the untreated view (TermsQFar, RemQFar).
  - `ShallowImageCore` is written for rectangles. Give it a polygon form for band supports, or derive one from
    `PolygonIntegrals.CoresXY` at the image's depth.
  - Reusing the one-slab terms on such a stack is the shortcut PCM-6 measured as unsafe. It is not an option here.
- The grid block is `FillMultiLevelLower`'s grid part, **bit for bit**, as PCM-4's grid block is `FillLower`'s.

**R-6b-2 — several levels.** Each level's band is built independently, as PCM-5 already does.
- Band-vs-band and band-vs-grid pairs ACROSS levels take that pairing's terms.
- A cross-level pair has no 1/ρ, but it still carries logarithms (the surface-wave poles, and the mixed kernel's tail).
  `src/Engine/Mom/CLAUDE.md` names that trap. Integrate those pairs with the remainder rules the grid uses, or show by
  measurement that a cheaper rule holds.

**R-6b-3 — vias beside a band.** Via footprints stay on grid cells (PCM-5 R-pcm5-5), and PCM-7 changes that later. But a
band half on a level a via joins still couples to the via's vertical current.
- The ẑx̂/ẑŷ block (the derivative of the kernel, odd in x − x′, integrated by graded direct quadrature) needs a polygon
  form for a band half's affine current.
- Reciprocity (`EntryAt` both ways) and conformity at the footprint's ring are the checks.

**R-6b-4 — every reader that PCM-6 made single-level.**
- The grounded edge port's pulse potential: `PlanarBandFill.PulsePotential` per pairing, as `MultiLevelPulse` does for
  the grid.
- The band Gram on several levels: a cross-level pair shares no cell, so it is zero, as on the grid.
- The DC mixed branches per level, with via bases staying resistors.
- The far field and current density, which already read the basis layer index; confirm on a two-level fixture.
- Remove `MultiLevelRefusal` from `PlanarKernel` and from `EmRunService.Preflight`.
  - PCM-5's G5 (MCurve on the MMIC technology) then asserts a run, not a refusal.
  - PCM-6's `R6_ABandOnAMultiLevelLayout_IsRefusedByName` becomes a test of the solve.

**Part A gates.** One test per claim:

1. **Manhattan is untouched.** A two-level via problem meshed with `Band` is the `Staircase` mesh, and Z is bit-identical
   to today's multi-level fill.
2. **The grid block is today's.** On a layered band mesh, the grid block of Z is `FillMultiLevelLower`'s bit for bit.
3. **The rotation oracle on the MMIC stack** (PCM-3 / PCM-5b G6's shape): the 45° line's β and R′ on the band against
   the 0° line on the grid, on the shipped MMIC technology's Metal2, within the 0.1 % PCM-3 set.
4. **Shallow images are handled.** On a stack with a thin cover over the level, the same line with the cover's images
   treated and untreated. Show the treated band pair matches the grid's treatment for a 0° line (the MIM-8 numbers),
   and that skipping the treatment moves the answer.
5. **Cross-level reciprocity and conformity.** A 45° Metal2 line crossing a 0° Metal1 line, with a via:
   - `EntryAt` both ways, within the fill's bar;
   - every band basis conforms;
   - the line conducts end to end (`PlanarConductors`).
6. **MCurve runs.** MCurvePCell on the MMIC technology, Band against Staircase at the PCM-3 rotation frequencies: worst
   VSWR and |ΔS| reported. No pass mark beyond passivity.
7. **The every-example rerun** for what PCM-6's table refused (Balun, Interdigital), plus every MMIC example with an
   oblique edge. PCM-6 §4's table shape; three frequencies; one solve at a time.

## Part B — the band in the accelerated solve

**R-6b-5 — projection.** A band basis projects onto the auxiliary grid from its own moments, as a grid rooftop does:
- the current's moments and the charge pulse's moments, up to `ProjectionOrder`, over each half's polygon;
- closed form: an affine current on a polygon has polynomial moments that the triangle-fan series in
  `PlanarPolygonSpectrum` already evaluates at k = 0;
- the sizing span (`PlanarAimGeometry.SizingSpan`) reads band element diameters, with P8's floor and PMS-6's
  percentile rule unchanged.

**R-6b-6 — near field.** The near set is formed on support distances as today. Every near pair with a band half takes
its exact entry from the band fill's own per-support-pair integration (`PlanarBandFill.EntryAt` or a batched form), and
the correction subtracts that pair's projected interaction. Bit-identity of the grid's near entries with today's
accelerated operator is the check on the seam.

**R-6b-7 — the bordered operator** (several levels, vias) after Part A: the band rows enter the horizontal prefix, and
the via border is unchanged.

**R-6b-8 — remove `AcceleratedRefusal`** from `PlanarSolveContext`, `PlanarKernel` and the preflight. `PlanarNearFieldEstimate`
prices a band mesh from its supports.

**Part B gates.**

1. **Accelerated against dense on the band**, PCM-6's 45° line and corner-chamfered patch, one frequency each:
   `|ΔI|/max|I|` and GMRES iterations, against R-emp-17's bar (order 3, radius 6: 8.7e-7) and the grid's own figures on
   the same structures.
2. **The grid's near entries are today's**, bit for bit, on a band mesh.
3. **One large board.** Unequal or Broadband through `EmRunService` with the accelerated solve on, Band against
   Staircase: N, near entries per row, peak resident memory (watchdog) and wall time. One frequency, one run at a time.

## Out of scope

- The default (PCM-9).
- A via footprint on its own outline (PCM-7).
- The wider accelerated ceiling on a multi-level mesh (an owner decision, P12).
- Rooftop merging beside a band, which stays declined.

## Deliverables

- Code and tests.
- `src/Engine/Mom/RESOLVED.md` §PCM-6b.
- The PCM-6 refusal tests turned into solve tests.
- The every-example rows above.

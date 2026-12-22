# Brief — thick metal in the planar solver: current on the faces and side walls

Independent of `brief-em-p13-multilevel-point-time.md` (time at a given mesh). Part A is a spike that decides.
Part B is built only if Part A says so.

## Why

The planar solver models a conductor as one sheet with no thickness. Three things stand in for the thickness:
graded edge cells, a sheet impedance that carries both faces, and an outline grown by a small width
(`ConductorThicknessCorrection`). Each has a limit that a finer mesh does not remove.

| What | Today | Source |
|---|---|---|
| Loss of a plain 50 Ω line | converges to **0.63** (FR-4) and **0.73** (GaAs) of the cross-section kernel's thick-metal value | `RESOLVED.md` CL1 |
| Loss against thickness | the sheet is flat to 0.1 % (FR-4) and 5 % (GaAs) where the kernel moves 1.41× and 1.43× | conductor-loss series §3 |
| Cost of edge cells | a 2.5-turn square coil: 1,472 unknowns without, 5,793 with one per edge, 7,160 with three | this brief |
| What they buy | that coil's peak Q reads 33.4 without edge cells, 26.2 with one, 26.3 with three | this brief |

If the current could flow on the top, the bottom and the side walls, the walls would carry the crowded edge
current themselves. The edge cells might then not be needed, and their unknowns could pay for the second face.

## What was decided before, and what changed

The conductor-loss series left thick metal out (§3) for four reasons:

1. **It needs a vertical basis along every outline.** Still true, and the main cost. But walls now exist for vias
   on their drawn outline (PCM-7, BST-3).
2. **A 5,000-unknown ceiling, and close sheets.** The ceiling is gone: CAP-1 takes it from the machine's
   memory, about 42,000 on a 16 GB machine. The close-sheet fill has been extended since, for films and stacked
   metal; whether it holds at 1–3 µm with cells tens of µm long is Part A's to measure.
3. **Surface impedance had to come first.** Done (CL1–CL4).
4. **Nobody knew it was needed.** CL1 then measured the 27–37 % under-read above, and left the choice open.

## The model to test

- **Faces.** Each conductor has a sheet at its bottom and one at its top. Where the technology says which way
  metal grows, use it.
- **Side walls.** Cells around the outline, with current both along the wall and vertical. The vertical current
  joins the two faces, so charge is conserved at every edge.
- **Surface impedance.** The two faces are coupled through the metal: `Z11 = η·coth(γt)` on each face and
  `Z12 = η·csch(γt)` between them. This must give `1/(σt)` for the pair at DC. Using today's two-sided value on
  each face would count the metal twice.
- **No outline growth.** The thickness is now real, so `ConductorThicknessCorrection` must be off for that
  level. Say so in the run's notes.

## Part A — the spike (scratch harness, nothing shipped)

1. **A uniform line** on the FR-4 and GaAs fixtures CL1 used, against the cross-section kernel. Report α_c,
   Z₀ and ε_eff for four models:
   - today's sheet with no edge cells, and with one and three;
   - two faces joined only at the ends;
   - two faces and side walls, with no edge cells;
   - the same with one edge cell on every face.
2. **Thickness.** Repeat the best model over §3's thickness table. The loss should follow the kernel's trend,
   not stay flat.
3. **Low frequency.** R must reach the DC value when the metal is thinner than a skin depth, and pass smoothly
   through t/δ from 1 to 3. The sheet's error can have either sign on narrow or stacked metal: measure it.
4. **Two lines at a gap no wider than the metal is thick.** Even- and odd-mode Z₀ against the kernel. Facing
   walls should replace what the grown outline stands in for.
5. **Cost at equal accuracy.** Unknowns, fill and factor for each model at the coarsest mesh within 5 % of the
   kernel's loss. Count the walls: they are long, thin and close to each other, so watch the conditioning and
   the share of near pairs.
6. **One coil,** the square one above, only after 1–5 pass. R, L and Q against the edge-cell mesh.

**Go** if the walls, with at most one edge cell, bring line loss within 5 % of the kernel on both fixtures at no
more than the unknowns of today's three-edge-cell mesh. **Partial go** if the accuracy is there and the cost is
not: then try walls only where a gap or a width is under about five thicknesses, with a sheet elsewhere.
**No go** otherwise: write down the numbers and close the question.

## Part B — the build, if Part A says go

- **Mesher:** two faces and their walls per thick level, from the same regions the local grid makes today, so
  joins, bands and vias keep one source of geometry.
- **Vias** land on the face they touch: the top of the metal below, the bottom of the metal above. Stacked metal
  joined along a track (BST-6) becomes one box and must not count the shared face twice.
- **Ports and standards.** A port drives both faces and the walls. The de-embedding standards use the same
  model as the part, or the calibration removes the wrong line.
- **Films** (resistive, thin plates) stay sheets.
- **Accelerated path:** refuse with a sentence until the walls are in it. Never fall back to the sheet silently.
- **Setting:** per level, off by default, and hashed into the provenance. An existing setup must give the same
  bytes.

## Gates

- With the setting off, every existing result is bit-identical.
- A regression in `testdata/` for line loss against the cross-section kernel, on both fixtures.
- Power balance: port loss equals the sum over faces and walls.
- Comparisons report |ΔS| and the VSWR between the two answers.

## Traps

- Build in Release before timing anything.
- Do not compare the two models with the outline growth on in one and off in the other without saying so.
- Agreement on Z₀ alone proves little: the grown outline is solved to match it already. Loss, coupling and
  ε_eff are the test.
- Refining edge cells cannot close the loss gap. CL1 showed the sheet converges, to the wrong value.

## On completion

Findings go in `src/Engine/Mom/RESOLVED.md`. If it ships, `mom-engine.md` and `em-setup.md` say when to use it,
and the edge-mesh advice in AN-06 changes for thick metal.

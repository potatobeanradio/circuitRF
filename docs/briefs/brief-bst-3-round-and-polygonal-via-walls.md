# BST-3 — round and polygonal vias as walls (Part A spike, Part B build)

Series overview: `brief-bst-0-overview.md`. Independent of BST-1/2. Read:
- `PlanarViaWalls.cs` (its header states the wall rule and the numbers behind it);
- `src/Engine/Mom/RESOLVED.md` §PCM-7 Part A and Part B, especially §3 (a post inside a backside octagon) and §5;
- PCM-7 Part A's backside-via fixture and its 3D reference (`tools/PcmBandSpike/pcm7/reference_c3d.py`; its numbers are
  in that RESOLVED section).

## Why

A via is a wall (current on its outline, no gridlines, the band free around it) only when it meets every one of these:
- strictly convex;
- 3–16 vertices;
- extent ≤ 4 × its length;
- clear of the metal's edge on every level it joins.

A backside via drawn as a circle flattened to 32 or 64 segments fails the vertex count. So it stays solid, its footprint
and the cell around it are vetoed, and the band is cut back around every grounded pad on an MMIC. A non-convex footprint
fails too, although PCM-7 Part B replaced the centroid fan that convexity was for with a constrained triangulation that
keeps every outline edge whole.

## Part A — spike

1. **How many panels a round via needs.** Take PCM-7 Part A's 60 µm backside via on 100 µm GaAs. Draw it as an 8-, 12-,
   16-, 24-, 32- and 64-gon (raise `MaxWallVertices` in a scratch build only). Report:
   - L and R against frequency (1, 10, 20, 30 GHz) for each, against the solid model and that 3D reference;
   - the S11 VSWR between each pair and |ΔS|;
   - N and fill time.

   Also measure the circle re-flattened to K vertices by two rules, equal area and equal perimeter, for the K values
   above.
2. **Non-convex footprints.** A rounded-rectangle backside via (a slot) and an L-shaped Metal1–Metal2 post, under the
   current triangulation with the convexity test removed in a scratch build. Report:
   - whether the region triangulates with every outline edge whole;
   - whether `PlanarBandMesh.Validate` and `PlanarConductors` both pass;
   - L and R against the solid model.
3. **The clearance rule on real pads.** On BST-1's F3 and the shipped MMIC examples, count the vias that fail each
   criterion once vertices are no longer the limit. Report how much enclosure a 60 µm round via in a round or octagonal
   pad needs to pass `ClearanceOverFace` (0.3).

**Gates for Part B.**
- (a) A re-flattened K-gon is as close to the 3D reference as the 64-gon wall, and at least as close as the solid model,
  at every frequency. K is the smallest such value.
- (b) If convexity can go, the non-convex cases conduct and agree with solid within the convex cases' own wall–solid
  difference.
- If (a) fails, stop and report.

## Part B — build

- **R-bst3-1 — Re-flattening.** A footprint with more than `MaxWallVertices` vertices, all within a stated tolerance of
  one circle, is re-flattened to Part A's K by Part A's rule. The panels are then built on the re-flattened ring. The mesh
  says so once, with the count. A many-sided footprint that is not a circle keeps today's rule.
- **R-bst3-2 — Convexity.** Relaxed to "simple, with no outline edge shorter than a stated fraction of the local pitch",
  only if Part A gate (b) passed. Otherwise unchanged, and the completion note says why.
- **R-bst3-3 — The rest of the rule is unchanged.** Extent ≤ 4 × length (a plate joint is not a wall; BST-2 covers via-
  stacked metal) and the clearance. If Part A finds the clearance rule rejects ordinary pads, report the numbers and
  leave the value to the owner.
- **R-bst3-4 — The veto note** (BST-2's R-bst2-8, if built) counts vias that stayed solid by the reason they failed.

**Gates.**
- A 32-gon backside via is a wall, and its L and R reproduce Part A's re-flattened numbers.
- A 16-vertex or smaller footprint is bit-identical to today.
- Staircase is bit-identical.
- The every-example check (`tools/PcmBandSpike --pcm9 examples`) is unchanged within its convergence, or each move is
  explained.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §BST-3: Part A's tables first, the go/no-go line first among them, then the chosen K and
rule.

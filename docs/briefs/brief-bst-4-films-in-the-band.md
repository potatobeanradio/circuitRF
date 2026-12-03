# BST-4 — resistive films in the band (build)

Series overview: `brief-bst-0-overview.md`. Independent of BST-1–3. Read:
- `src/Engine/Mom/RESOLVED.md` §EM-TFR (the film is part of the level's outline; a Gram slot holds two sheet classes;
  why `rs·(a+b)` is not `rs·a + rs·b`) and §TFR-V;
- `PlanarMesh.SheetClassOf`;
- `PlanarBandTriangulation`;
- the band's DC handling (`PlanarHalfGram`, CLAUDE.md §3.4's PCM-6 bullet);
- `testdata/em-tfr/zigzag/README.md`.

## Why

A film cell vetoes the band. A thin-film resistor across an angled gap, or a film on a curved or chamfered conductor, is
therefore staircased, and the band is cut back on the metal around it. A film is a conductor with a different sheet, so
nothing about the band's basis has to change. Only the mesher and the sheet lookup do.

## Requirements

- **R-bst4-1 — Film outlines are band constraints.** A film region's boundary segments are constraints of the band's
  triangulation. Where a straight oblique edge's stack of rotated rectangles crosses a film boundary, the stack is split
  at the boundary with a fanned column, as it is at a chain joint. Every band element is then wholly film or wholly
  metal. An element straddling the boundary is a mesher defect, and `PlanarBandMesh.Validate` refuses it.
- **R-bst4-2 — The class.** A band element inside a film carries the film's sheet class, through
  `PlanarMesh.SheetClassOf` as a grid cell does. A half on each side of a film boundary uses EM-TFR's two-class Gram
  slot. The bit-identity rule from EM-TFR (`rs·(a+b)` kept where the two halves agree) holds for band halves too.
- **R-bst4-3 — DC.** A band basis across a film boundary is a mixed branch with R = Rs·⟨f_m, f_n⟩ per side
  (`PlanarHalfGram`), with each side's own sheet.
- **R-bst4-4 — The veto goes.** Film cells no longer veto the band. A port or a via inside a film is still refused or
  handled exactly as today.

## Gates (one test per claim, named classes)

1. **Rotation oracle on a film.** A 40 × 20 µm, 50 Ω/sq film (two squares, 100 Ω) between two 20 µm Metal1 lines.
   - Drawn at 0°, it meshes with no band (Manhattan).
   - Drawn at 30° and 45°, it meshes with the band.
   - DC R12 at 30° and 45° is within 1 % of the 0° value.
   - S at 20 GHz has a VSWR ≤ 1.02 to the 0° value, with |ΔS| beside it.
2. **Film boundary across a stack.** A 45° line with a film band across it: no element straddles the boundary, and the
   test fails with R-bst4-1's split removed.
3. **The zig-zag.** `testdata/em-tfr/zigzag` stays inside EM-TFR's DC bracket under Band.
4. **Manhattan bit-identity.** EM-TFR's single- and two-level fixtures hash identically.
5. **The Wilkinson.** The `MMIC Wilkinson` example's TFR: Band and Staircase S at 20 GHz, with the VSWR and |ΔS| between
   them reported. If BST-2 is built, also BST-1's F3 with its film on the kept level beside a merged arm.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §BST-4.

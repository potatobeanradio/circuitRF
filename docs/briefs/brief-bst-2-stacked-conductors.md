# BST-2 — via-stacked conductors (build)

Series overview: `brief-bst-0-overview.md`. **Only if BST-1's gate (a) passed.** Read `RESOLVED.md` §BST-1 first:
- its outline rule;
- whether the via metal enters the sheet;
- its joint margin.

All three are inputs here, not choices to re-make. Also read:
- `PlanarExtractor.cs` (`AddSpan`, the MIM-1 region grouping, the EM-TFR film clipping);
- `PlanarStackedRegions.cs`;
- `PlanarConductorLoss.SheetTable`;
- `PlanarDcSolve.CellSheetResistance`;
- `SurfaceMesher.BuildBand` and its `BandNotes`.

## Why

Many MMIC processes route most lines and spiral traces as lower metal + via layer + upper metal. On such artwork the band
never runs and the line is meshed twice over. BST-1 measured one sheet on the lowest level as accurate enough, and
cheaper. This brief puts that model in the product.

## Requirements

- **R-bst2-1 — Detection, on polygons, in the extractor.** A STACKED CONDUCTOR is a connected region where a via
  entry's drawn regions join metal on both its levels, by BST-1's rule.
  - It works for a chain through intervening levels too (`AddSpan`'s chained span), keeping the lowest level of the
    chain.
  - It never takes in a ground via, or a region another via group also covers. A backside via inside a stacked pad is
    left exactly as today, as PMS-3 §1 found it must be.
  - Clipper2 does the booleans, as for films.
- **R-bst2-2 — What the engine is handed.** The kept (lowest) level carries the stacked conductor's outline. A new
  record on `PlanarConductorLayer`, `StackedConductors`, carries:
  - each region's polygons;
  - the levels it joins;
  - the via's conductance contribution if BST-1 says it enters.

  The upper levels' metal and the via footprints are clipped to remove the region's interior. Every reader of a level's
  outline (narrowness, feed, feed extension, conductor check) then asks about the right shape, which is why films are
  clipped there too.
- **R-bst2-3 — The sheet.** A cell or band element inside a stacked conductor carries a stack sheet class: the joined
  levels' surface impedances in parallel (`PlanarConductorLoss.SheetTable`, PMS-3's construction). Reuse PMS-3's `Stack`
  class index and table where it fits; do not create a second parallel-sheet formula. The DC network reads the same
  parallel sheet. A band element gets the class exactly as a grid cell does.
- **R-bst2-4 — Joints.** Over BST-1's joint margin, wherever any of the following holds, today's two-level model is kept
  (both levels, the via solid, so the band steps aside there):
  - the region's boundary meets metal that continues on one level only;
  - metal lies on a level above the stack;
  - another via group shares the area.

  Along a boundary where every level of the stack ends together (a line's flanks), there is no joint.
- **R-bst2-5 — Ports.** A port whose level is a merged upper level resolves on the kept level.
  - Its feed, its error box and its calibration standards are single-level with the stack sheet.
  - The extractor rewrites the port's level and the run says so in one line.
  - A port at a joint stays two-level as today.
- **R-bst2-6 — Every reader.** Each of the following handles a stacked conductor, or refuses by name:
  - current density (drawn on the kept level, labelled with the joined levels);
  - the mesh view;
  - the far field (no change expected: one sheet radiates as one sheet);
  - the power budget's conductor term;
  - DC;
  - LVS and DRC (not touched: this is the EM extraction only; say so in a test).
- **R-bst2-7 — Settings and provenance.** `PlanarMeshSettings.StackedConductors` (engine default off) and the `.cem` key
  `StackedConductors`, omitted at the product default brief 5 chooses (until then, at off). `EmSnpProvenance.MeshHash`
  appends `|stackedc=True` only when the merge acted on at least one region.
- **R-bst2-8 — Say which veto fired.** `BandNotes` today lumps four reasons into one sentence. Count the band positions
  cut back by each reason and name them:
  - port feed windows;
  - via footprints;
  - stacked regions;
  - films.

  Do this whether or not the merge is on, so a run that still falls back says what to change. Apply the rule in
  `CLAUDE.md` §3.5: a remedy is named only where it binds.
- **R-bst2-9 — Notes.** One note when the merge acts, giving:
  - the region count;
  - the area;
  - the levels joined;
  - the joints kept;
  - the unknowns saved against the merge off.

  With the merge off and a region that qualifies, the budget note ends with the unknowns turning it on would save, as
  PMS-3's off note does.

## Gates (one test per claim, named classes)

1. **Off is bit-identical.** Mesh hash, cells and bases on PMS-3's A1/A2, BST-1's F1 and the `MMIC Wilkinson` example,
   against the build before this brief.
2. **F1 through the production path** reproduces BST-1's merged numbers (γ, Z_c, DC R12) to the tolerance BST-1 stated.
3. **F2 meshes its arc with the band.** Band elements > 0 on the kept level, no vertical basis inside the region, and
   R-bst2-8's note names no via-footprint cut-back on the arc.
4. **F3** reproduces BST-1's S against its committed 3D reference within the merged band's measured VSWR, and its N
   matches the spike.
5. **Joints.** F4(a) keeps vertical bases only within the margin. F4(b) keeps the crossing two-level and merges either
   side.
6. **Ports.** A port drawn on Metal2 of F1 resolves on Metal1. The note says so, and S matches the same port drawn on
   Metal1.
7. **No ground via swallowed.** A stacked pad with a backside via inside keeps its ground attachment (the PMS-3 trap).
8. **PMS-3 after it.** On PMS fixture S with both on, the merge takes what it qualifies for and stacked regions run on the
   rest. Report N against each alone, and whether stacked regions still find anything; that answer goes to the owner.

## Deliverables

`src/Design/RESOLVED.md` §BST-2 (the extractor half) and `src/Engine/Mom/RESOLVED.md` §BST-2 (the sheet, the joints, the
notes, gate 8's table). The completion note lists which lines of `src/Engine/Mom/CLAUDE.md` §3.2 (the band's veto list)
and §4 are now stale.

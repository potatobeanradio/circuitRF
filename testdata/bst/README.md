# BST-1 fixtures — via-stacked lines

The fixtures of `docs/briefs/brief-bst-1-spike-stacked-line-model.md`, measured in `src/Engine/Mom/RESOLVED.md` §BST-1.
All are on the shipped generic GaAs technology (`tech/mmic-GaAs_2LM_100um.ctech`, copied in unchanged):

| Level | z (µm) | Thickness | Material |
|---|---|---|---|
| Backside Metal (ground) | 0 | — | gold |
| GaAs | 0–100 | 100 µm | εr 12.9, tan δ 6e-4 |
| Metal1 (layer 1/0) | 100–103 | 3 µm | gold, σ 4.1e7 S/m |
| Metal1-Metal2 Post (layer 3/0) | 103–106 | 3 µm (the gap) | gold, solid |
| Metal2 (layer 2/0) | 106–109 | 3 µm | gold, σ 4.1e7 S/m |

The technology states no enclosure for the post, so these fixtures take **2 µm**: the post is the stacked outline inset
by 2 µm on every side, ends included. Every port is an edge port on Metal1, pointing into the conductor. Each cell's
`em/<cell>.cem` is a planar setup at the product's mesh defaults, 1–30 GHz.

| Cell | Geometry |
|---|---|
| `F1` | A straight stacked line along x, 20 µm wide and 1 mm long (x 0–1000 µm, y ±10 µm). Metal1 and Metal2 share the outline; the post is x 2–998, y ±8. Ports 1 and 2 at the two ends. |
| `F1_05mm` | F1 at 0.5 mm, for γ by two lengths (with F1). |
| `F1_2mm` | F1 at 2 mm. Today's full model of it is refused at 30 GHz (`RESOLVED.md` §BST-1 §7), so γ uses `F1_05mm`. |
| `F1w` | F1 with Metal2 24 µm wide (y ±12): wider than Metal1 by the enclosure on each side. |
| `F1w_05mm` | F1w at 0.5 mm. |
| `F1w_2mm` | F1w at 2 mm. |
| `F2` | A 90° arc of F1's cross-section: a 200 µm lead along +x from (0, 0), an arc of centre-line radius 350 µm about (200, 350) turning to +y, flattened as 128 equal steps, and a 200 µm lead up to (550, 550). The post is the same outline at half-width 8 µm with its ends inset 2 µm. Port 1 at (0, 0), port 2 at (550, 550). |
| `F3` | The `MMIC Wilkinson` example (`examples/MMIC Wilkinson`) with every Metal1 line stacked: its PCells were regenerated and flattened, every Metal1 shape except the thin-film resistor R1's was united into one outline drawn on Metal1 and Metal2, and the post is that outline inset 2 µm. R1 (its film on the Resistor layer and its Metal1 contacts) is as shipped, on Metal1 across the ring's gap. Beside each port, 250 µm off the line's centre-line, is a 120 µm square Metal1 ground pad carrying a 60 µm backside via drawn as a 32-gon. Ports 1–3 where the example puts them. |
| `F4a` | F1 with a 100 µm × 100 µm Metal2-only pad continuing off the x = 1000 µm end; port 2 is on the pad's far edge (x = 1100 µm), on Metal2. |
| `F4b` | F1 dropping to Metal1 alone from x = 450 to 550 µm (an underpass), under a floating 20 µm Metal2 line crossing at x = 490–510 µm (y ±150 µm). |
| `F1p20`, `F1p40`, `F1p80`, `F1p300` | BST-6 Part A: F1 with Metal2 and the post pulled back from both ports by 20, 40, 80 and 300 µm (1, 2 and 4 line widths, and the calibration's 300 µm end run), so the feed is Metal1 alone for that length. Metal2 runs x p to 1000 − p; the post is that outline inset 2 µm. Measured in `RESOLVED.md` §BST-6. |
| `F5` | BST-7: F1_2mm with a ground pad beside each port, placed as F3 places them — a 120 µm Metal1 square centred at (60, 310) and (1940, 310) µm (its near edge 250 µm off the line's centre-line), carrying a 60 µm backside via drawn as a 32-gon at its centre. The two vias are 1,880 µm apart. Measured in `RESOLVED.md` §BST-7. |
| `F5p` | F5 with Metal2 and the post removed: a plain 20 µm Metal1 line with the same pads and vias. |
| `R0`, `R15`, `R30`, `R45` | BST-9: F1's cross-section with 350 µm feeds along x and 1 mm of line at 0°, 15°, 30° and 45° between them. Port 1 at (0, 0), port 2 at the far feed's end. Measured in `RESOLVED.md` §BST-9 and §BST-10. |
| `R*_05` | The same with 0.5 mm of oblique line, for the rotation oracle's difference. |
| `R*_15` | BST-10: the same with 1.5 mm of oblique line, for a second 0.5 mm difference. |
| `P45`, `P45_05` | BST-12: `R45` and `R45_05` with a 120 µm × 125 µm plate on both levels below the far feed (x from the feed's end less 235 to less 115 µm, y from its centre-line less 130 to less 5 µm), joined to the line by its metal and stacked by a post that is the union of both inset 2 µm. A Manhattan plate that shares a post with an oblique line: PMS-3 merges the plate while the band takes the line. |
| `R30w`, `R30w_05` | BST-12: `R30` and `R30_05` with Metal2 24 µm wide over Metal1's 20 µm; the post is still Metal1's outline inset 2 µm. |
| `T10` | BST-15: a half turn of a 24-sided polygon about the origin (circumradius 55 µm inside, 69 µm outside, vertices at odd multiples of 7.5°) on Metal1 and Metal2, with a 10 µm straight stacked feed below each end (to y = −10 µm). The post is the same outline between circumradii 56 and 68 µm, its ends 1 µm in. It is `RoundStackedTurnFixture.Build(feedUm: 10)`'s artwork on this technology's own levels. Both ports are Uncalibrated edge ports on the feeds' ends, port 1 on Metal2 and port 2 on Metal1. `em/T10.cem` is planar at the product's mesh defaults with two cells across, 1–20 GHz. Measured in `RESOLVED.md` §BST-15. |

## 3D reference

`F2/3d/F2.c3d` places F2's own layout (View Layout) with one full-height lumped port per edge port: a sheet on the
line's end face from the ground plane's top to Metal1's bottom (z = 3 µm to 103 µm in the 3D view, whose ground metal is
z 0–3 µm), the counterpart of the planar solver's grounded edge port. The planar results it is compared with are
therefore RAW, with no de-embedding on either side. It has one Palace driven setup `Ref` at 10, 20 and 30 GHz, preset
Standard, an air box 400 µm beyond the layout on every side, absorbing, with the ground plane below.

`results/F2 Ref.palace.s2p` is the committed reference. It was produced by `circuitrf em F2/3d/F2.c3d` from this folder,
alone on the machine, with Palace 0.18.1 (0dc74cd): 2 adaptive passes, 118,207 tetrahedra, 677,564 unknowns, 1 h 6 min,
peak 7.8 GB, as its header records. The `.cemr` beside it is the run's record; the `.npy` and the run folder are
rebuildable and ignored.

The reference differs from the planar model in two ways: it was solved with GaAs up around Metal1's 3 µm sidewalls,
and its port is a vertical sheet rather than the planar edge port. So the reference ranks planar models against each
other; it is not a tolerance for any one of them. T10's reference below was solved with the same GaAs. The 3D views now
stand Metal1 on the GaAs with air beside it, so solving either again gives a different file (`src/Design/RESOLVED.md`,
2026-12-21).

`T10/3d/T10.c3d` places T10's layout with one full-height lumped port per edge port (a sheet from the ground plane's top
to Metal1's bottom, 100 µm tall, on each feed's end face) and one EMerge driven setup `Ref` at 1 to 20 GHz in 1 GHz
steps, preset Accurate, an air box 300 µm beyond the layout. `results/T10 Ref.emerge.s2p` is the committed reference,
produced by `circuitrf em T10/3d/T10.c3d` with EMerge 3.0.10: 17,201 tetrahedra, 117,222 unknowns, 46 s, peak 3.7 GB.
Its rows from 11 GHz up are not passive by up to 0.4 % (σ_max 1.0038 at 20 GHz). The two port sheets put about 98 pH
in series with the turn's 0.11 nH, which the planar edge port does not have (`RESOLVED.md` §BST-15), so as with F2 the
reference ranks planar models against each other.

F3 has no 3D reference. The spike's gate (a) failed first, and the brief stops there (`RESOLVED.md` §BST-1 §5).

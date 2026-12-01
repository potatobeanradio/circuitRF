# PCM-6 — everything that reads the mesh, on a band

Series overview: `brief-pcm-0-overview.md`. Built after PCM-4 and PCM-5. This brief follows the
pattern of `brief-pms-6-local-grid-consumers.md`: read it and `RESOLVED.md` §PMS-6 first, because the
list of readers is the same list.

## Why

A band that only the fill understands produces a run that solves and then fails or lies downstream.
Today the far field refuses a cut cell and a port refuses one. Every other reader assumes a rectangle.
Each reader either handles a band element or refuses by name. None is allowed to read a band element
as its bounding rectangle. `RESOLVED.md` §PCAL5 records two readers that did exactly that with cut
cells.

## Requirements, one per reader

**R-pcm6-1 — Current density** (`PlanarCurrentDensity`). Evaluates the affine current on each band
element. The map's sampling covers band elements (a triangle is sampled at its own points, not its
box). The integrated current across any cut through a line matches the port current to the tolerance
the grid holds today.

**R-pcm6-2 — Mesh view and current overlay (UI).** The layout's mesh overlay draws band elements as
their polygons, and the current overlay fills them. Check visually with `tools/UiSnapshot` on
`MCurvePCell`, the chamfered pad and the Klopfenstein example. Look at the PNGs and list them.
Discussion 95's picture is the reference for what the chamfered pad should look like.

**R-pcm6-3 — Far field** (`PlanarFarField`, `FarFieldStage`). The plane-wave transform of an affine
current on a polygon, in closed form as a sum over edges (derive it; the polar-to-edge reduction
`PolygonIntegrals` uses is the model). It is checked against direct quadrature of the transform. Band
elements are then transformable. The CUT-cell refusal stays for `Conformal`. Two gates. (a) A
prescribed uniform current on a band mesh of a rectangular patch rotated by 30° transforms to the
analytic transform of the rotated patch, to the tolerance ANT-5 used for its own checks. No solve is
involved; this isolates the transform. (b) A solved case with a Manhattan feed (a patch with chamfered
corners, which is a common circularly polarised shape): its pattern converges across 10/20/40
cells/λ on `Band`. A whole structure rotated with its port is not a usable gate, because a port on an
oblique edge is refused (R-pcm6-7).

**R-pcm6-4 — DC point** (`PlanarDcSolve`). Conduction on band elements: the same pulse/basis algebra.
Gate: the DC resistance of a 45° line equals the 0° line's within 0.5 %.

**R-pcm6-5 — AIM** (`PlanarAim`, `PlanarAimBordered`). Band elements project onto the AIM grid from
their own moments, as grid cells do. The near correction is exact for band pairs. If that is not
reached within this brief, an accelerated run with band elements is a named refusal that tells the
user to use the dense solve or `Staircase`. It is never silently solved on the wrong operator.

**R-pcm6-6 — Multi-level.** Each level's band is built independently. Cross-level pairs work (PCM-4,
R-pcm4-4). Vias stay on grid cells (PCM-5, R-pcm5-5) until PCM-7.

**R-pcm6-7 — Ports and calibration standards.** A port's feed is on the grid (D5). A standard is
built on the grid and carries no band, as it carries no cut cell today. Check the ports that read
the metal beside a feed (PCAL3's passive neighbour, PCAL4's coupled group). If a band element lies
inside their window, they decline the way `PlanarPorts.LocalGridProfileDecline` does, and the run
falls back to `Staircase` the way PMS-7's shared-grid fallback works, with a note leading the findings.
A port on an oblique edge is refused with a sentence naming the edge and the remedy (a Manhattan feed;
`PlanarFeedExtension` grows one).

**R-pcm6-8 — Rooftop merging.** Not applied to band bases. Merging runs on grid bases only, as it
already does beside cut cells.

**R-pcm6-9 — Adaptive frequency sweep, resonance search, thermal and other readers.** Grep for every
reader of `PlanarCell.XMin`/`XMax`/`YMin`/`YMax` and of `RooftopHalf` outside the files above, and
list each in the completion note as handled, refused or not applicable. None may be skipped silently.

## Gates

- One test per reader claim above, named classes only.
- **The every-example run.** Every planar example with an oblique edge is run through `circuitrf em`
  (Release, `--force`) with `Staircase` and with `Band`, one solve at a time. Report a table in the
  PMS-7 §7a shape: time, N, the worst complex VSWR on reflections and the worst |ΔS|, and where each
  occurs. No pass mark. Brief 9 decides the default from it.

## Deliverables

Code, tests, UiSnapshot PNGs, `src/Engine/Mom/RESOLVED.md` §PCM-6, and `src/Ui/Layout/Em/RESOLVED.md`
for the overlay.

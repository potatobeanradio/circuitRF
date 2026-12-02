# PCM-7 — vias on their outline (Part A spike, Part B build)

Series overview: `brief-pcm-0-overview.md`. Depends on PCM-5 (the band), PCM-6, and PCM-6b Part A (the band on
several levels; PCM-6 shipped one level only). Read `src/Engine/Mom/CLAUDE.md` §3.2–3.3 on vias, `ViaZIntegral.cs`, `ViaFootprintPlan.cs`,
`HISTORY.md` §L9c and "Ground vias — the attachment basis" and "The via z-integral", and
`RESOLVED.md` §PMS-3 and §PMS-4 (what via footprints cost the grid).

## Why

A via is a rooftop in z today: uniform vertical current over its whole footprint, with the footprint
emitted as hard gridlines on every level it joins. Two costs follow, and both are discussion 95's
point 5.

- **Unknowns.** Each footprint edge is a gridline. The local grid now keeps such a line only near its
  feature (PMS-4), but the footprint's own cells and their 2:1 surroundings remain on both levels. On
  PMS fixture S, 80 small vias and 20 octagonal backside vias drive a large share of N (§PMS-2).
- **Physics.** At RF the vertical current flows on the via's surface, not uniformly through it. For a
  large via (a 60 µm backside via on 100 µm GaAs) a uniform-current model is the wrong distribution,
  and the inductance it gives depends on that.

## The idea

With a band, a via footprint can be its own small band region on each level, fan-triangulated from
its centre so that every outline edge belongs to exactly one triangle. A **wall basis** per outline
edge carries a uniform vertical current on the vertical panel above that edge (the panel's width is
the edge, its height the via's length). Its divergence pulses are on the footprint triangle touching
that edge on the bottom level and on the top level. An octagonal via becomes 8 wall bases and needs
no hard gridline at all. Around it, the interior grid grades out at 2:1 from the footprint's own size.

A ground via (to the backside plane) is the attachment form: one meshed foot, as today's attachment
basis is.

## Part A — spike

1. **Kernel.** G_A^zz between two wall panels and between a panel and an in-plane element. The
   panel's horizontal extent is a segment rather than an area, so the horizontal integral is 1-D.
   Derive the self panel's singular part (a rectangle in its own vertical plane) in closed form, and
   check it against brute-force quadrature. Reuse `ViaZIntegral`'s split of the z-integral. Measure
   how the ρ/λ validity limit that G_A^zz already carries (`CLAUDE.md` §4) applies to a panel. Its
   footprint separation is a segment's, not a cell's.
2. **Physics oracle.** Three fixtures: a single GaAs backside via (60 µm octagon) to ground, a
   Metal1–Metal2 post (6 µm square), and a via fence of five backside vias along a line. Compare
   today's solid via (at a fine footprint mesh, as the converged reference of today's model), the wall
   model, and one short 3D solve per fixture (one at a time, a few frequencies, watchdogged) as the
   independent reference. Report the via's inductance and resistance against frequency, with the
   complex VSWR of the input reflection between each pair of models and |ΔS| beside it.
3. **Unknowns.** N on PMS fixture S (the 1.4 mm chip, mesh only, no solve) with solid and wall vias,
   local grid on.

**Gates for Part B.** (a) On the backside via, the wall model is at least as close to the 3D reference
as the solid via, at every frequency. (b) On the post, the two models agree within the 3D
reference's own distance from either, so the wall model costs no accuracy where the uniform model was
already right. (c) N on fixture S falls by a reported amount. If (a) fails, stop; the walls are not
built. If only (c) is small, the owner decides.

## Part B — build (only if Part A passes)

- **R-pcm7-1** — A via footprint is a band region on each level, fan-triangulated (PCM-5's mesher,
  with the footprint as a constraint ring). Hard footprint gridlines are no longer emitted for wall
  vias.
- **R-pcm7-2** — Wall bases are vertical bases, ordered after every horizontal basis (R-via-5). One
  basis per outline edge, in ring order from a fixed start vertex.
- **R-pcm7-3** — Which model a via gets. A per-via choice made by the mesher from the footprint's size
  against the local pitch, with the rule taken from Part A's measurement and written down with its
  numbers. It is not a user setting. A footprint smaller than a stated fraction of the pitch keeps
  today's solid model, where it is already accurate and cheapest.
- **R-pcm7-4** — Every reader in PCM-6 handles a wall basis or refuses by name. The current overlay
  draws the wall current at the outline.
- **R-pcm7-5** — Stacked regions (PMS-3): a region's interior emits no vertical basis today. Its rim
  vias may be walls.

**Gates.** Part A's fixtures reproduce through the production path (one test per claim). Every via
example (`Via Contact Resistor`, `Passivated Pad / Through-Silicon Via`, the MMIC spirals with posts)
runs with walls; the table goes in RESOLVED.

## Deliverables

`src/Engine/Mom/RESOLVED.md` §PCM-7 (Part A tables first, the go/no-go line first among them).

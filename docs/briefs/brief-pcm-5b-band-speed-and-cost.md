# PCM-5b — the band's speed, cost and quality on drawn boards

Series overview: `brief-pcm-0-overview.md`. Built after PCM-5, before PCM-9 decides any default. Read
`src/Engine/Mom/RESOLVED.md` §PCM-5 (the every-example table and findings 3–8), §PCM-2 (the band as first
measured) and §PCM-3 (the rotation oracle and the bend), `PlanarBandMesher.cs` and `PlanarBandTriangulation.cs`.

## Why

PCM-5 put the band in the mesher, and the gates pass. On the shipped examples, though, it is not yet something
anyone should choose:

- **Speed.** On six setups (Compact Rat-Race, Coupler, Delay, Schiffman, Sections, Klopfenstein Taper) the band did
  not finish in 150 s. The same preflight without the band takes 0.6–2.4 s. Wilkinson's band took 31 s and Unequal's
  80 s. MRadial FR-4 did not finish in 5 minutes.
- **Cost.** On six setups the band takes 1.4–2× the staircase's unknowns, all of it triangles: Wilkinson 5,290 →
  10,600, Unequal 13,552 → 23,151, Broadband 14,626 → 23,109, Rat-Race 8,340 → 11,964, Hairpin 356 → 634,
  Interdigital 512 → 925. The only setups that get cheaper are the two whose arcs became curved rows (Bagley, Gysel).
- **Quality.** Triangles down to 0.2–0.3° on Wilkinson and Broadband, and 2–7° in the triangle columns at each end of
  a curved row.
- **Unmeasured.** MRadial and MKlopf are all triangles (no concentric partner) and were left out of PCM-5's tables.

PCM-9's every-example table is the evidence for a default, so these are fixed first.

## Part A — speed (the triangulator)

The time is `BandTriangulation.Refine`. PCM-2 wrote it for small fixtures. Every pass re-sorts every constraint,
rescans every triangle for quality, and checks every candidate circumcentre against every constraint for
encroachment. The domain test (`InMetal`, a winding number over every ring) and the size field (`ObliqueDistance`,
over every oblique edge) are each called once per triangle per pass. On a long curved line the whole line is one
region, so PCM-5's one-triangulation-per-region does not bound any of this.

**R-pcm5b-1 — Refinement is incremental.** A queue holds the bad triangles and the encroached subsegments. An
insertion re-examines only the triangles it creates. The order stays deterministic: integer keys, ties broken by
index, and no set or dictionary iteration on any path that decides geometry (D7, R-msh-2).

**R-pcm5b-2 — Every geometric query is local.** One spatial index over constraints, ring edges and oblique edges
(uniform bins are enough) serves the encroachment test, `InMetal`, `ObliqueDistance`, `RayWidth` and the stack
collision test. Each query reads the bins it touches. A point-location walk starts from a triangle near the point.

**R-pcm5b-3 — Work is counted, not timed.** The triangulator counts triangles examined, and constraints examined per
encroachment test. Tests assert those counters grow at most linearly in the number of insertions, on a fixture that
grows (the narrow arc at increasing length, or a line at increasing length). No timing assertion. Wall time goes in
the completion note, measured with the harness: `tools/PcmBandSpike --pcm5 examples`, one setup at a time under a
watchdog.

**R-pcm5b-4 — Same mesh where the order allows it.** A queue changes the order in which points are inserted, so the
band may change. Report the PCM-2 rows and the every-example table before and after. N, smallest angle and area
error may move only within the triangulation's own variation. Re-record PCM-5's G2 counts, and say which moved and
by how much.

## Part B — cost (what the band spends its unknowns on)

Three causes, in the order they are expected to matter. Measure each before building its remedy.

**R-pcm5b-5 — The size field is local.** Today every triangle in a region is sized from `c0Min`, the finest edge
cell anywhere in that region, growing at a fixed 0.6 per unit distance. On a board, a 0.3 µm fan cell on one edge
sizes triangles a millimetre away. Instead, use each nearby edge's own c₀ and the strip's own derived growth ratio,
the one the Manhattan fan uses (ANT-2). The field is the minimum over edges of the field each edge would set alone,
floored at the grid's pitch where it meets the grid. Measure what this alone does to the six expensive setups.

**R-pcm5b-6 — Arcs are matched over their common range.** PCM-5 finding 7: an arc pair is matched only when both
runs span the same two radial lines. A ring whose outer edge is broken by stubs (Rat-Race, the Wilkinson arms) gets
no curved rows. Match two concentric runs over the angular range they share, and cut the longer run at a computed
radial point on its own drawn chord. Each piece of the outer edge between stubs then pairs with its share of the
inner edge. Gate on the Rat-Race and Wilkinson examples: curved rows found, and N measured against the staircase.

**R-pcm5b-7 — Near-collinear chords share one stack.** A taper or a non-circular curve flattened finely is many
short oblique edges. Each is shorter than its fan is deep, so none earns a stack, and everything becomes triangles.
Chain consecutive edges whose direction changes by less than a stated angle, and give the chain one row structure. A
chain of parallel-offset rows that is not a circular arc is a trapezoid row with non-concurrent cuts, and PCM-4
measured that two such columns do not conform. **This is a spike first (Part B1)**: say whether a triangle-pair
column every k cuts (PCM-2's open question, answered "not needed" for circular arcs by PCM-3) makes a chained row
conform, and at what cost. Build only on a go.

**R-pcm5b-8 — The target.** On every shipped example with an oblique edge, N with the band is at most 1.25× the
staircase's, and below it wherever curved rows apply. Where the target is missed, the completion note says which
cause above is responsible and what the remainder costs.

## Part C — quality

**R-pcm5b-9 — No sliver in a triangulated region.** The 0.2–0.3° triangles come from refinement declining a triangle
whose shortest edge is under its quarter-c₀ floor, and from circumcentres it cannot place. Find which, on Wilkinson
and Broadband. The floor is relative to the local c₀ (R-pcm5b-5), not the region's minimum. The smallest angle in any
triangulated region is at least 20° except where a protected face or an input angle forces it, and the report names
each exception.

**R-pcm5b-10 — The curved row's end columns.** Today each thin fan row's end cell is split along its diagonal, which
gives 2–7°. Instead, let the triangulated region meet the first trapezoid column's cut directly. The cut is already a
protected face, and a triangle facing a trapezoid already takes the trapezoid's end values (PCM-4 finding 1). Where
the row is too thin for that, fan the end cell into enough triangles to reach the quality floor. Conformity is
checked by `PlanarBandMesh.Validate` as today.

## Part D — the shapes left out

**R-pcm5b-11 — MRadial and MKlopf.** Once Parts A–C are in, measure both on both starters, through the mesher and
through the preflight. MRadial's sector has radial sides, and those are cuts through the arc's centre. Its current
runs radially, though, which no curved row carries (the side edges of a quad half must be parallel). Say what the
band costs there, and whether a sector deserves its own construction or a later brief.

## Gates

- **G1** — Manhattan bit-identity holds (PCM-5's G1 unchanged), and every example without an oblique edge is identical.
- **G2** — PCM-5's tests pass, with re-recorded counts where Part A moved them, each move stated.
- **G3** — Determinism, in-process and fresh-process (PCM-5's G3).
- **G4** — The work counters are linear (R-pcm5b-3).
- **G5** — Every shipped example's band preflight finishes. The table is re-run with N, elements, smallest angle,
  cut-backs and wall time. R-pcm5b-8's target is met, or each miss is explained.
- **G6** — Accuracy is not given away. PCM-3's rotation rows (β and R′ of the 72 µm line at 15/30/45°, through the
  production fill) still hold to 0.1 %, and so does the curved-row bend against its triangle reference.

## Rules

Those of the series (`brief-pcm-0-overview.md`). In particular: one test per claim; no timing assertion; no new
Benchmark test; measure with the scratch harness, one setup at a time, under a memory and time watchdog; no
30-minute whole-board runs.

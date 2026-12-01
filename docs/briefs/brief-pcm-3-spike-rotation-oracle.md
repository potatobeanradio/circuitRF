# PCM-3 (spike) — the rotation oracle: does the band make an oblique line equal a straight one?

Series overview: `brief-pcm-0-overview.md`. Depends on PCM-1 (fill rules, near-singular treatment) and
PCM-2 (the band). Read `src/Engine/Mom/CLAUDE.md` §5 (staircase error), `PlanarCalibration`/
`LineCalibration` (how γ is already extracted from two line lengths), and the root `CLAUDE.md`
paragraph on benchmarking reflections with complex VSWR.

## Why

The decisive question is not whether the band looks right. It is whether it changes the answer
toward the truth. A clean oracle exists: **a uniform line's γ, Z₀ and α do not depend on the angle it
is drawn at.** The 0° line is Manhattan, which the kernel already gets right; kernel A's quasi-static
Z₀ gives a second, independent reference. The staircase is known to fail this (17–24 % local width
error on oblique runs), so the oracle separates the three representations clearly.

This spike runs the band end to end on a prototype path, behind an engine-only flag, to answer that
question. It also measures what discussion 95 asks about directly: resistance (α) on an oblique edge,
and the unknown count. Its result decides whether briefs 4–6 are built.

## The prototype

Join PCM-1's pair routine and PCM-2's band into the dense full-wave fill for **single-level,
via-free** problems only. Prototype quality is enough: it may be slow, it may skip the translation
classes for band pairs, and it may refuse anything outside the fixtures. It lives behind an engine-only
setting that no `.cem` can reach, and is deleted or absorbed by brief 4.

**After PCM-2, the prototype also carries CURVED ROWS** (`RESOLVED.md` §PCM-2), and the measurement gains a bend: the
default `MCurvePCell` and the narrow arc, solved with curved rows, with the band's triangles where they are affordable,
and with the staircase. The open question curved rows leave is whether carrying no transverse current inside a curved
row costs accuracy on a bend. Answer it by adding one triangle-pair cell every k cuts (k = 1, 2, 4, ∞) and reading
the change.

## The measurement

**Line-length differencing removes the bends.** Each fixture is a Manhattan feed, a bend into an
oblique section at angle θ, the oblique section of length L, a bend back, and a Manhattan feed.
Solve it at two lengths L₁ and L₂ with everything else identical. The ABCD of L₂ times the inverse
ABCD of L₁ is the ABCD of a section of length L₂ − L₁ of the oblique line alone. Its eigenvalues give
γ. Its `B/C` gives Z₀. The bends and feeds cancel exactly, which is what the existing two-line
calibration already relies on.

| Axis | Values |
|---|---|
| θ | 0° (reference), 15°, 30°, 45° |
| stack | FR-4 starter (wide line), GaAs starter (72 µm line) |
| representation | `Staircase`, `Conformal`, band |
| density | cells/λ 10, 20, 40 |
| frequency | three points across each starter's band |

Report, per row: γ (β and α separately), Z₀, the complex VSWR between Z₀(θ) and Z₀(0°)
(`RfHelpers.VswrFromZ`), |Δβ|/β, |Δα|/α, N, and fill and solve time.

Then two shapes with no oracle beyond convergence, to show the band on real artwork: the default
`MCurvePCell` and the chamfered pad, at 10/20/40 cells/λ. S-parameters are compared against the
40-cells/λ band solution as complex VSWR on reflections and |ΔS| on every entry, pairwise between all
three representations, not only each against a reference.

## Gates

- **G1 — angle independence.** On the band, at 20 cells/λ, VSWR between Z₀(θ) and Z₀(0°) ≤ 1.01 and
  |Δβ|/β ≤ 0.5 % at every θ, stack and frequency. Staircase and cut-cell rows are reported beside it
  as the baseline.
- **G2 — resistance on an oblique edge.** |Δα|/α ≤ 2 % at 20 cells/λ on the band, so the edge rows
  carry the crowding the Manhattan fan carries. This is discussion 95's point 2.
- **G3 — no worse at 0°.** A 0° fixture meshes bit-identically with the band on and off (there is no
  oblique edge).
- **G4 — cost is reported, not gated.** N and time against `Staircase` at equal accuracy, read off the
  density ladder (the density each representation needs to meet G1). That is the number the owner
  weighs.

**Go** = G1, G2 and G3 pass. **No-go** = report which gate failed and by how much. The owner decides
whether the series continues.

## Rules for this spike

- One EM solve at a time. Small fixtures, three frequencies, minutes per run. Memory watchdog on the
  real process.
- No new benchmark tests. If a result is pinned, it is one engine test per claim with a counter or a
  tolerance, never a time.

## Deliverables

- The tables, in `src/Engine/Mom/RESOLVED.md` §PCM-3, with the go/no-go line first.
- The pair-cost ratio from PCM-1 against the measured fill time, to check that the band's fill share
  is what PCM-1 predicted.
- A list of what the prototype skipped that brief 4 must do properly.

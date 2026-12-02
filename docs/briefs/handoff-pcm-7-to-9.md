# Handoff — finish PCM-7, then PCM-8 and PCM-9 (written 2026-12-02)

You are orchestrating the rest of the planar conforming-mesh series: `docs/briefs/brief-pcm-0-overview.md` and
`brief-pcm-7-via-walls.md`, `brief-pcm-8-adaptive-refinement.md`, `brief-pcm-9-defaults-and-docs.md`. Read the root
`CLAUDE.md`, `src/Engine/CLAUDE.md`, `src/Engine/Mom/CLAUDE.md` and the auto-memory index before anything else. The
owner's standing rules that matter most here:

- **Run only targeted test classes, never the full suite or all of a test project.** Read the TRX, never re-run to find a failure.
- **Keep tests short** (owner, this series): one test per claim, at most one frequency per solve.
- **One solve at a time on this machine, under a memory watchdog; no build beside a running solve.** No 30-minute runs:
  ask first. EM (Palace/EMerge) runs get the machine alone.
- **Never commit unless the owner says so**; when told, commit straight to `main`. Before any commit, grep for vendor/PDK
  names and personal paths. Findings go in `RESOLVED.md`, never in `CLAUDE.md` (unless the owner asks).
- **PCM-8 starts only after PCM-7 is committed** (owner decision: no parallel agent on the same checkout).
- Never post to GitHub without the owner approving the exact text (PCM-9 drafts a discussion-95 reply: draft only).

## PCM-7 — where it stands

**Part A (spike): done**, written in `src/Engine/Mom/RESOLVED.md` §PCM-7 (go/no-go line first). Gates (a) and (b) pass on
the via's own resistance; inductance cannot decide them (every planar loop reads 5–8 % under Palace, the control fixture
shows it with no via). Gate (c): fixture S −8.9 % with backside walls, ≈ −27.6 % with the 6 µm posts as walls too.

**Owner decisions after Part A:** build Part B, **posts as walls too**; **via current need not be drawn** (R-pcm7-4's overlay
item is waived — record that in RESOLVED; the wall current is in `PlanarCurrentDensityMap.Iz` on the foot triangles and
nothing in the GUI draws `Iz` for any via).

**Part B code (all uncommitted, builds clean):**

| File | What |
|---|---|
| `src/Engine/Mom/PlanarViaWalls.cs` (new) | R-pcm7-3 rule (`PlanarViaWallPlan.Eligible`: convex, 3–16 vertices, largest extent ≤ 4 × via length), the plan (wall polygons taken out of the problem the grid is built from), the per-level region builder (`BuildLevel`: grid/blocks the footprint touches, grown for clearance, triangulated with the outline PROTECTED and the interior seeded at the local cell pitch; foot triangle = the inside triangle on each edge), `FootprintOf` (a wall's whole footprint by chaining walls), overlap/solid-via/metal-edge declines with reasons |
| `src/Engine/Mom/SurfaceMesher.cs` | walls only with `BoundaryCells = Band` and `PlanarMeshSettings.ViaWalls` (engine seam, no `.cem` key, default true); `gridProblem` (solid vias only) feeds gridlines, footprints, stacked regions, the via scan and the local grid; a provisional veto keeps the oblique band off wall footprints; walls are built AFTER the local grid on its blocks; elements after a level's band elements; wall Edge bases after band bases; wall bases (Z with `EdgeStart/EdgeEnd`) after every grid via; a failed region re-meshes with that via solid (`t_wallForceSolid`); a note with counts and decline reasons |
| `src/Engine/Mom/PlanarWallFill.cs` (new) | `AddWallBlock`: wall × horizontal (ViaBand's form over the segment, Duffy fan for touching halves, exact derivative there, table beyond), wall × vertical (z-averaged bounded terms over two footprints + Part A's panel core for the static asymptotes), foot-pulse scalar terms, the wall barrel |
| `PlanarBandFill.cs`, `PlanarBandFillLevels.cs` | walls out of `GridPart` and out of the grid-via × band block; `AddWallBlock` called in `FillMultiLevelLower`; `ViaBand` partial with `_dGExact`; `GramEntries` skips walls |
| `PlanarBandElements.cs` | `Validate` accepts walls on footprint triangles; `WallAcceleratedRefusal`, `HasWalls` |
| `PlanarSurfaceImpedance.cs` | `BarrelAt` answers for a wall (`WallBarrelAt`: (ℓ/e)·η_c·coth(γA/P), the footprint's A and P) |
| `PlanarDcSolve.cs` | a wall's DC resistor ℓ·P/(σ·A·e) |
| `PlanarSolve.cs`, `src/Design/Layout/Em/EmRunService.cs` | the accelerated solve refuses walls by name (solve context and preflight, same sentence) |
| `PlanarMesh.cs` | `PlanarBasis.IsWall` |
| `tests/Engine.Tests/Mom/Pcm7ViaWallTests.cs` (new) | mixed term = thin-footprint limit (**passes, 0.44 %**, ~75 s Debug — trim if too slow); mesher (four walls, ring order, no footprint gridline, conducts); walls-off Band = Staircase; the rule (Theory); DC barrels in parallel = σA/ℓ; AIM refusal. **Only the first has been run.** |
| `tools/PcmBandSpike/Pcm7.cs`, `pcm7/` | harness: `--pcm7 kernel|oracle:<fx>|count|mesh|solve:<fx>|examples`; env `PCM7_W`, `PCM7_ACROSS`, `PCM7_FREQS`, `PCM7_LOSSLESS`, `PCM7_NOTAND`, `PCM7_DIAG`, `PCM7_POWER`, `PCM7_EXAMPLES`, `PCM7_ONLY`. The fixtures' port strips are made non-convex by a 1 nm dent (`Dent`) so they stay solid. `pcm7/reference_c3d.py` writes the Palace models |

**Bugs found and fixed in Part B (record in RESOLVED):** (1) the wall's mixed term lacked `ViaBandHalf`'s factor j — a lossless
backside loop read 0.259 Ω; with it, 0.021 mΩ. Found by splitting x^H Re(Z) x by block (`PCM7_POWER`) and comparing the wall
against a thin grid footprint (the test). The radial table at small ρ was suspected first and was NOT the cause. (2) one fan
triangle per edge left the via's top too coarse: loop L 46.1 pH; the interior at the local cell reads 44.2 (Part A wall
43.8–44.1, solid 44.4). (3) a post stacked inside a backside octagon left no annulus → overlapping walls go solid. (4) walls
built on the elementary tensor grid kept everything round them fine: moved after the local grid (fixture S 124,545 → 107,527).
(5) wall regions must not take positions a solid via stands on (it would be dropped as unattached silently).

**Measured so far through production (backside fixture, 20 across, Release):** N 1,195 solid / 1,047 walls; via R (gold −
perfect via) 5.91 / 19.15 / 41.75 mΩ at 1 / 10 / 40 GHz against Part A's wall 6.21 / 19.89 / 43.07 and Palace 6.79 / 22.97 /
52.35; L 45.60 / 44.70 / 45.63 pH. A Band solve of this fixture takes ~30–40 s per frequency.

## PCM-7 — what is left, in order

1. `dotnet build tools/PcmBandSpike -c Release` and `dotnet build tests/Engine.Tests`.
2. `dotnet test tests/Engine.Tests --no-build --filter "FullyQualifiedName~Pcm7ViaWallTests"` — five tests have never run;
   fix what fails.
3. Regression on the classes Part B can reach, targeted (e.g. `~Pcm4`, `~Pcm5`, `~Pcm6`, `~Via`, `~GroundVia`,
   `~SurfaceMesher`, `~PlanarDcSolve`, `~LocalGrid`, `~Stacked`), plus `tests/Firewall.Tests` and the EmRunService preflight
   classes in `tests/Ui.Tests` (`~EmRunService`, `~Preflight`). Staircase meshes must be bit-identical (walls run only on
   Band). Pre-existing on HEAD, not ours: `UncalibratedPortTests.WhereTheCheck…` and MIM14.
4. `PCM7_ACROSS=10 PCM7_FREQS=1,10,40 … --pcm7 solve:post` and `solve:fence` (Release, watchdog script pattern in memory) —
   compare with Part A's tables in RESOLVED §PCM-7.
5. `--pcm7 mesh` — fixture S N with walls (the finer footprint interior changed it since 107,527).
6. `PCM7_EXAMPLES=<a COPY of examples/> … --pcm7 examples` — the every-via-example table (harness written, never built:
   check it compiles; it needs `RfCore.RfHelpers`). The brief names Via Contact Resistor, Passivated Pad / Through-Silicon
   Via and the MMIC spirals with posts; the harness runs every planar setup whose Band preflight mesh carries a wall.
7. RESOLVED §PCM-7 **Part B** section: what was built, the R-pcm7-3 rule with its numbers, the five bugs above, the tables
   from steps 4–6, the owner's two decisions, open items (below).
8. Report to the owner; commit only when told (vendor-name and personal-path grep first).

**Open items to state, not fix:** the 5–8 % planar-vs-Palace loop inductance (untraced, no via needed to see it); production
wall L 1–2 % above Part A's projection on the backside fixture; R-pcm7-5 (stacked-region rim vias as walls) not built — the
region via is a plate joint and stays solid by the rule; the far field already refuses every vertical basis (walls included);
the accelerated solve refuses walls; walls need Boundary cells = Band, so PCM-9's default decides whether anyone gets them.

## Then PCM-8 and PCM-9

Follow each brief as written (Part A spike first where it has one, its own go/no-go). PCM-8 is adaptive refinement from
the solved current; PCM-9 decides the defaults (Band, walls) and the fate of cut cells, updates docs, and drafts the
discussion-95 reply for the owner to approve. Same rules as above throughout.

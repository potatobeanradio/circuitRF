# `src/Engine/Mom` — the EM kernels (quasi-static **A** and planar full-wave **B**)

Standing instructions for both MoM kernels. Read with the root `CLAUDE.md` and
`src/Engine/CLAUDE.md`. Design note **`docs/design/mom-engine.md`** (this was `layout-view.md` §10
until 2026-08-24; the section numbers are unchanged, so every "§10.x" pointer still resolves — only
the file moved). The Ui half is `src/Ui/Layout/Em/CLAUDE.md`; the user-facing page is
`docs/user/src/reference/mom-engine.md` and must not contradict either.

**This is the engine half only.** No UI, no `.clay` reading, no `.snp` on disk, no dialog.

> ### Where the history went
> This file was an append-only phase log that reached **5,047 lines**. The full text is preserved
> verbatim at **`src/Engine/Mom/HISTORY.md`** — every section heading, number and derivation, with
> line numbers unchanged. **98 pointers in `docs/sonnet-briefs/` and `docs/design/` say things like
> "read `src/Engine/Mom/CLAUDE.md` §L8a end to end" — those mean the section of `HISTORY.md`.**
> Grep it (`grep -n "§L9c" src/Engine/Mom/HISTORY.md`) rather than reading it whole.
>
> | Phase | HISTORY.md lines |
> |---|---|
> | Conventions, architecture, meshing, RLGC, oracles | 1–366 |
> | L7b, L7b-b — modal decomposition | 367–644 |
> | L8a layered Green's fn · L8b mesher · L8c fill · L8d ports · L8e registry | 645–1834 |
> | L9a general medium · L9b DCIM · L9c z-current & vias · L9d multilevel ports · L9e adaptive sweep | 1835–3508 |
> | Via z-integral · ground-via attachment basis | 3509–3918 |
> | G_A^zz accuracy ceiling · curved-edge negative result | 3919–4306 |
> | Conformal cut cells · convex decomposition · edge attractor · mesh frequency | 4307–5047 |
> | M1/M2 parallelism · calibration-standard fill-two · M5 AIM decision gate + build (archived 2026-08-13, the maintenance rule below having lapsed once already) | 5048–5515 |
> | Performance briefs P1–P7 (honest memory, cores, fan-out, AIM geometry/moments/classes, factor matrices) | 5516–6957 |
> | P8 AIM near radius · P9 adaptive default · P10 fan-out starvation · P11 accelerated static C · P12 bordered AIM | 6958–7781 |
> | MIM-3 thin dielectric layers · **MIM-4 interior-height static Green's function** | 7782–end |
>
> **Maintenance rule, or this regrows — and it already did once.** A completed phase appends its
> narrative to `HISTORY.md`, not here. This file only *changes* — a new invariant, a moved default, a
> new refusal, a trap that now has a name. If a phase adds nothing that is true of the code tomorrow,
> it adds nothing here.
> not here. This file only *changes* — a new invariant, a moved default, a new refusal, a trap that
> now has a name. If a phase adds nothing that is true of the code tomorrow, it adds nothing here.

---

## 0. Orientation — two kernels, one output contract

| | **Kernel A** — `QuasiStaticKernel` | **Kernel B** — `PlanarKernel` |
|---|---|---|
| Physics | 2D quasi-static per-unit-length RLGC → S | 2.5D full-wave MPIE surface MoM |
| Input | `EmProblem` (cross-section) | `PlanarProblem` (layout + stackup) — a **sibling type, not a subtype** |
| Diagnostics group | `"tline"` | `"planar"`, plus `"farfield"` (pattern, metrics **and** polarization) when a pattern was asked for |
| Cost | ~1000× cheaper (`EmKernelRegistry.CheaperByRoughly`) | dense fill dominates |

`EmKernelRegistry` is keyed on the **analysis kind** and unifies the **output** (`EmKernelOutcome`
= kind, kernel name, `DataSet`, `EmSuitability`, notes; every outcome's `Reason` names the kernel),
never the input. `Choose(requested, crossSectionVerdict, planarVerdict)` takes extractor **verdicts,
never geometry** — both extractors live behind the UI firewall in `src/Ui/Layout/Em/`.
`RequiredCapability(kind)` / `Describe(kind)` map kind ↔ `EmCapabilities` both ways.

**Do not put planar diagnostics in `"tline"`** — a Data Display trace would silently mix
quasi-static and de-embedded full-wave per-unit-length claims.

---

## 1. Invariants that hold everywhere here

- **R-mom-2. SI doubles throughout**: metres, S/m, radians, Hz. DBU stops at the Ui-side extractor.
- **R-mom-1. The kernels consume neutral types defined here.** `LayoutFragment` / `Stackup` /
  `Technology` are `src/Ui` types; taking them inverts `Ui → Engine → Core → RfCore` and breaks
  `tests/Firewall.Tests`.
- **R-mom-14 / R-gen-2. Form `Z`, then `RFNetwork.ZToS`.** Never write a second ABCD→S.
- **Reciprocity and passivity are gates; losslessness is NOT** — and is checked nowhere in this
  directory, on purpose. An open planar structure radiates and launches surface waves, so
  |S₁₁|² + |S₂₁|² < 1 legitimately. (Kernel A's losslessness oracle does not carry to kernel B.)
- **`EmConstants.Eps0` is derived** as `1/(µ₀c²)`, so `µ₀ε₀ = 1/c²` to the last bit.

---

## 2. Kernel A — quasi-static (`EmProblem` → RLGC → S)

### 2.1 Sign and frame conventions — the part that silently goes wrong

Segment frame (`Kernel2D`), for **a**→**b**, length `L`, `û = (b−a)/L`, **left** normal
`n̂ = (−û_y, û_x)`; `x = (p−a)·û`, `y = (p−a)·n̂`, `r₁ = hypot(x,y)`, `r₂ = hypot(x−L,y)`:

```
F(u)   = u·ln(u² + y²) − 2u + 2y·atan(u/y)
Φ      = ½·[F(L−x) − F(−x)] = ∫₀ᴸ ln r ds
P      = −Φ / (2πε₀)
P_self = L·(1 − ln(L/2)) / (2πε₀)          (collocation at own midpoint)
∂Φ/∂y  = atan((L−x)/y) + atan(x/y)          ∂Φ/∂x = ln(r₁/r₂)
E      = (σ/2πε₀)·(∂Φ/∂x·û + ∂Φ/∂y·n̂)      — returned in WORLD coordinates
```

`Field` is invariant under reversing a↔b; callers never reason about winding.

- **R-mom-5. `F_ii = 0`.** The self-field term is excluded — the segment's own subtended angle π is
  the σ/(2ε₀) self-field the dielectric row already carries analytically. Violating it double-counts
  and the solve converges *smoothly* to a wrong number.
- **Dielectric row (`ChargeSolver`)**: with `n̂` from region 1 into region 2 ("up" for the mesher's
  horizontal interfaces), `σ_b = 2ε₀·K·E_n^avg`, `K = (ε₁ − ε₂)/(ε₁ + ε₂)`, ε₁ **behind** the
  normal. Total induced bound charge for a half-space is `−Kλ`.
- **ε_r charge weighting.** Solved σ is the *equivalent free-space* density, so
  `Q_k = Σ_{i∈k} ε_r,i · σ_i · Δ_i`, **not** `Σ σ_i Δ_i`. `EmSegment.EpsOutside` is the region the
  surface's **outward** normal points into; a conductor straddling an interface carries both values.
  Get it wrong and a filled coax reports the air value.
- **R-mom-6. Loss is a complex permittivity**, and it costs one solve: `ε* = ε_r(1 − j·tanδ)` ⇒
  complex `K` ⇒ `[C] = C′ − jC″`, and `Y = jωC` ⇒ **`G = −ω·Im(C)`, `C = Re(C)`**. Any number of
  independently lossy dielectrics. Do **not** add a separate partial-capacitance accumulation.
- **R-mom-7. The ground plane is an exact image, never meshed.** Every source segment contributes
  its mirror about `y = Y_g` with negated charge, for both `P` and `E`. An interface coincident with
  the ground plane is dropped (noted in the report).
- **Maxwell sign convention on `[C]`: off-diagonals are NEGATIVE.** A "mutual capacitance" (positive
  off-diagonal) matrix swaps even and odd modes and *both answers look physical*. Pinned by `Z_o < Z_e`.
- **Port map (D3): port `2k−1` is conductor *k*'s NEAR end, `2k` its FAR end.** Stated in
  `EmProblemBuilders.CoupledMicrostrip`, `CrossSectionExtractor`, `RlgcToSparams`. Never re-derive
  it; transposing it swaps through and coupled ports, invisible in a magnitude plot.
- **R-mom-11. `[C]`, `[C₀]` and `∂L/∂n` are frequency-independent — computed once per sweep.**
  Enforced by `RlgcModel.MatrixFillCount = 2 + N + (ground ? 1 : 0)` (exactly **4** for a single
  line, 5 for a pair), asserted for both 3-point and 1001-point sweeps.
- **Two arithmetic associations are load-bearing to the ulp** in `RMatrix`/`Derivative`:
  `rs / µ₀ * DLdn` must not be re-associated or hoisted, and the finite difference must be
  `(a − b) / Δ`, not `(a − b) * (1/Δ)`. Tier-3 oracles carry tolerances and cannot catch a 1-ulp move.
- **R-gen-1. `ModalDecomposition.Symmetrise` is a PRECONDITION of the GEVD**, not a tidy-up —
  NumFlat reads only the upper triangle and does not check, and point collocation does not produce a
  symmetric `[C]`.

### 2.2 Architecture

| File | Owns |
|---|---|
| `EmProblem.cs` | `EmPoint`, `EmMaterial`, `EmDielectricRegion`, `EmConductor`, `EmGroundPlane`, `EmPort`, `EmProblem`, `EmConstants` |
| `IEmKernel.cs` | `IEmKernel`, `EmCapabilities`, `EmSuitability` |
| `EmMesh.cs` | `EmSegment`, `EmMesh`, `ConductorMeshTemplate` |
| `EmMeshSettings.cs` | the six mesh controls |
| `EmMeshReport.cs` | segments, counts, min/max cell, truncation extent, Wheeler crossover, notes |
| `Polygon2D.cs` | winding, containment, `HorizontalFootprint`, `OffsetInward`, self-intersection |
| `BoundaryMesher.cs` | perimeters, interfaces, edge grading, truncation, R-mom-9 exclusion, `EdgeReference`, `GeometricSlopeFor` |
| `Kernel2D.cs` | the closed forms + the R-mom-7 image |
| `ChargeSolver.cs` | assembly, NumFlat LU, one factorisation for M excitations |
| `RlgcExtractor.cs` | `[C]`, `[C₀]`, `[L]`, `[G]`, Wheeler `[R]`, `LossSurface.DLdn`, `RdcPerM` |
| `ModalDecomposition.cs` | `DecomposeGeneral`, `EvaluateAt`, `Symmetrise`, `CheckGeometricSymmetry`, `GeneralModes.TryIdentifyEvenOdd`, `ModalR` |
| `RlgcToSparams.cs` | γ, Z_c, Z-matrix, `ModalBlock`, `BuildGeneral`, `RFNetwork.ZToS`, DataSet assembly |
| `QuasiStaticKernel.cs` | `IEmKernel` impl; `CanSolve`; `MaxSignalConductors` |

- **`ChargeSolver` takes an `EmMesh`, not an `EmProblem`** — the physics is stated over segments,
  which is what lets cylindrical-interface oracles exist at all.
- **There is deliberately no kernel registry inside kernel A** (one kernel, constructed directly).
- `RlgcToSparams.BuildCoupledPair` is **deleted**; the L7b `[1 1; 1 −1]` closed form survives only as
  `tests/Engine.Tests/Mom/Support/L7bSymmetricPairOracle.cs`, as an oracle.

### 2.3 Meshing, RLGC, and modal — live numbers

- `[L] = µ₀ε₀[C₀]⁻¹` (TEM identity, no second formulation). `ε_eff = C/C₀`.
- **R-mom-8. Edge grading is a cell-size field over attractor points**, geometric, from both ends of
  every conductor face, applied also to dielectric-interface segments near a conductor edge:
  `h(x) = min over attractors a of [ c₀ + (r−1)·|x − a| ]`, clamped. Equivalent to `c₀rᵏ` with
  `d_k = c₀(rᵏ−1)/(r−1)`.
- **`BoundaryMesher.EdgeReference` = 3% of the conductor's SMALLEST bounding-box dimension**, not
  its width — the charge singularity's scale is the metal corner, i.e. thickness for a rolled foil.
  (This is the trap that cost L6/L7 real time; kernel B's default is different — see §3.3.)
- **Interface cells have two scales**: out to `2h` the cap is `h/MinCellsAcrossWidth`; beyond `2h`
  the cap grows geometrically so the tail costs exactly `TruncationTailCells` cells.
- **R-mom-9. Interface segments are excluded wherever the interface lies inside *or on* a
  conductor.** Two unknowns on one physical surface make the matrix singular.
- **R-mom-10. Truncation distance is an explicit setting**, reported as
  `EmMeshReport.TruncationHalfExtent`; doubling it moves Z₀ < 0.5%.
- **Wheeler**: `R(ω) = Σ_k (R_s,k(ω)/µ₀)·(∂L/∂n)_k`, `R_s = √(ωµ₀/2σ) = 1/(σδ)`.
  **R-mom-12: `∂L/∂n` is purely geometric** — one finite-difference recession, frequency enters only
  through `R_s`. Two surfaces recede: signal conductors inward (`Polygon2D.OffsetInward`) and the
  ground plane downward; **both `∂L/∂n` are positive** (a negative one is a bug). `Δ = min(t, W)/50`,
  capped at half the smallest mesh cell; halving it moves R < 1%. The perturbed geometry is re-meshed
  from the *same* `ConductorMeshTemplate`.
- **R-mom-13. `R = √(R_dc² + R_wheeler²)`** — a smooth interpolation, labelled as such, not physics.
  The DC floor is applied **diagonal-only**. Wheeler-invalid frequency `f(δ = t/2) = 4/(π·t²·µ₀·σ)`
  (~14 MHz for 35 µm copper) goes in the report.
- **Line → S**: `Z = R + jωL`, `Y = jωC = G + jωC`, `γ = √(ZY)` with `Re(γ) ≥ 0`, `Zc = √(Z/Y)`,
  `Z11 = Z22 = Zc·coth(γℓ)`, `Z12 = Z21 = Zc/sinh(γℓ)`.
- **General modal (Route A)**: `Gevd(Re[C], [L]⁻¹)`, λ = 1/v_p², both sides real symmetric definite;
  loss carried perturbatively (form the full lossy modal matrices, keep only the diagonals).
- **R-gen-3a. `Ti` normalisation is the trap**: `Ti_m = Tib_m / ‖Tib_m‖²` where `Tib = (Tvᵀ)⁻¹`.
  Without it the published `Zc_m` comes out as the mode's **phase velocity** (≈1.8e8), not ohms,
  while terminal S stays correct. `Ti⁻¹ = diag(1/e)·Tvᵀ`, computed directly, never by a second
  numerical inversion.
- **R-gen-7. Mode order: λ ascending** (relative tolerance), tie-broken by the eigenvector's
  largest-magnitude conductor index, then raw LAPACK index. For a microstrip pair this puts the
  **ODD** mode at index 0. Mode identity is stable across a sweep by construction (`Tv` comes from
  the ω-free lossless problem). Nothing downstream depends on order —
  `GeneralModes.TryIdentifyEvenOdd` reads the sign pattern.
- **R-gen-8. `"tline"` group cubes are rank-2 `[freq, mode]`**: `Zc`, `Gamma`, `Eeff`,
  `AttenDbPerM`, `Rpul`, `Lpul`, `Gpul`, `Cpul`, plus `ModeCouplingResidual` over `[freq]`.
  `…Even`/`…Odd` survive as **aliases for N = 2 only**, sliced from the same arrays, identified from
  `Tv`'s sign pattern; ambiguous pattern ⇒ no alias, N ≥ 3 ⇒ none. No new result type.
- Blocks are assembled as `Σ_m (x_m/e_m)·Tv[i,m]·Tv[j,m]` so `Z[i,j]` and `Z[j,i]` are
  **bit-identical**; `S` is symmetric only to `ZToS`'s own tolerance (<1e-12).
- **`QuasiStaticKernel.MaxSignalConductors = 16.`** FR-4, RLGC only: N=2 → 206 unknowns / 0.04 s;
  N=8 → 680 / 1.0 s; N=16 → 1,312 / 9.1 s. Cost is the dense BEM solve, not the modal step.
- **`DiagonalAsymmetry` warning threshold: 2%** ("refine the mesh").
- **Kirschning–Jansen dispersion** is an opt-in `QuasiStaticKernel` constructor flag, **off by
  default**, single-microstrip only (`TryMicrostripDispersion` returns null otherwise).

### 2.4 Kernel A traps

- **Asking R-cpl-8 of the solved `[C]` instead of the geometry.** `CheckGeometricSymmetry` uses
  conductor *outlines*. Tell: a mirror-symmetric pair is refused as "asymmetric" (a 1 µm × 1.4 mm
  strip reads 6.8% diagonal asymmetry at default settings, 0.99% at `Refined(4)`) when it only needs
  a finer mesh.
- **Treating `C₁₂ − C₂₁` as a bug.** Point collocation on a piecewise-constant basis is not
  symmetric; the residual is a discretisation-error indicator (0.554% default / 0.146% `Refined(2)`
  on a realistic edge-coupled pair). It comes from the **MESHER** (grading + interface segments), not
  from collocation — identical uniformly-meshed circles give zero to round-off. `Symmetrise`
  symmetrises while `RlgcModel.AsymmetryResidual` reports the raw value in `Notes`.
- **Handing complex `[Z][Y]` to `MatrixDecompositions.Evd`.** NumFlat's complex EVD is Hermitian-only,
  reads only the upper triangle, and returns **real** eigenvalues. Tell: smooth, plausible γ² with no
  imaginary part on a lossy line.
- **Trusting `ModeCouplingResidual` as an accuracy bound.** It is *anti-correlated* with terminal
  error in frequency (residual ~0.36 / error ~5e-5 at 100 kHz; residual ~2e-4 / error ~5e-4 at
  20 GHz). A diagnostic of what was discarded, not a predictor.
- **Omitting the ground-plane `∂L/∂n` term.** Tell: microstrip conductor loss noticeably under-reported.
- **"Fixing" the solver toward Hammerstad-Jensen on a thick strip.** H-J models thickness by
  *widening* W (ε_eff rises); a BEM solve sees the side faces in air (ε_eff falls). Divergence scales
  with t/W (−1.4% at 0.02, −4.7% at 0.22 on FR-4, ~1.8× that on GaAs) and collapses as t → 0.
- **Comparing conductor loss to `MicrostripLoss.ConductorLossNpPerM` as a level gate below
  W/h ≈ 20** — it is a wide-strip asymptote (Wheeler/crude measures 0.40 at W/h = 0.3 rising to 0.96
  at 50).
- **Reinstating L7b's forced `[1 1; 1 −1]` on accuracy grounds.** On a discretised mesh the general
  path is ~3 orders closer to exact (8e-6 vs 8.9e-3 at default settings).
- **Comparing kernel A against kernel B with an absurdly thin strip.** A's edge reference is a
  fraction of metal **thickness**, so t = 1 nm degenerates its mesh (+4.5%). Use t = 1 µm.

---

## 3. Kernel B — planar full-wave (`PlanarProblem` → S)

### 3.1 The layered Green's function and DCIM

- **Formulation: MPIE, Michalski-Zheng formulation C**, derived in `SpectralGreens`'s header:
  `G̃_A = V_i^h/(jωµ₀)`, `G̃_q = jωε₀(V_i^e − V_i^h)/k_ρ²`. Vector kernel purely TE; scalar kernel
  free of k_x/k_y.
- `Γ^q = Γ^e − (k₀²/k_ρ²)(Γ^e − Γ^h)`, with
  `Γ^e − Γ^h = 2jT k_ρ²(εᵣ−1)/[(jk_z1T + εᵣk_z0)(jk_z0T + k_z1)]` so k_ρ² cancels **exactly**.
  `Γ^q(0) ≠ Γ^e(0)`. k₀ is the only branch point (one-layer); coefficients are written in
  `tan(k_z1h)/k_z1`, never `tan` alone.
- **Four kernel components** — `GreensKernel` is a **flat enum**, direction structure lives in the
  fill: `VectorPotential` G_A^xx (TE, from `V_i^h`) · `ScalarPotential` G_q (`V_i^e − V_i^h`) ·
  `VerticalVectorPotential` G_A^zz (series-source current `I_v`, TM **and** TE) ·
  `MixedVectorPotential` (shunt-source current `I_i`).
- **PEC image signs**: G_A^xx and G_q take a **negative** image, **G_A^zz a POSITIVE one** (the
  *current* reflection at a short is +1), mixed ≡ 0.
- `G_A^uz(z,z′) = −G_A^zu(z′,z)`; the ẑx̂ block's oddness in x−x′ supplies the second sign, so `Z` is
  symmetric **structurally**.
- **Surface-wave poles** by bisection on `u tan u = εᵣ√(U²−u²)` (TM_n, on (nπ, nπ+π/2)) and
  `u cot u = −√(U²−u²)` (TE_n, on ((2n−1)π/2, nπ)), `U = k₀h√(εᵣ−1)`, then a secant to the complex
  root. Residues by circular contour average in `w = k_ρ²`. **A grounded slab always carries TM₀ (no
  cutoff)**, verified to h = 1 µm at 100 MHz. FR-4 1.6 mm: TE₁ at **25.404 GHz**, TM₁ at twice that.
- **General stack** (`LayeredMedium.cs`, `LayeredSpectralGreens`, `SurfaceWavePoles`): layer order
  **bottom-to-top, z increases upward**; z = 0 bottom termination, `TopZ` top; regions 0 = bottom,
  1..N finite, N+1 = top. **A point ON an interface belongs to the region ABOVE it.** `Termination`
  = PEC / PMC / half-space. Möbius ladder per layer, every interface coefficient cross-multiplied.
  `SpectralGreens.LineResponse` yields all four TL Green's functions from **one** cascade traversal
  (dual line: Z↔Y, Γ negated, transmission ratio reciprocated).
- **`BranchPointOrders` default 1** — the only order that is a *theorem*: the far-field sum rule
  `Σ A_i = −(1 + Γ(∞))`, exact for any layer count with an open top, imposed by eliminating one
  amplitude (residual 1e-16). Orders 0/2/3 reachable, better only for G_A.
- `Dcim.FitCore` is the shared body; the one-layer and general paths differ in exactly three inputs
  (reflection function, k₀/k_top², reference height). The shipped one-layer path is **bit-identical**
  and asserted as exact equality.
- **Height pairs in the top half-space are an exact SHIFT** (`DcimModel.Evaluate(ρ, z, z′)`): same
  amplitudes, depth `b_i + Σ`, poles scaled by `e^{−αΣ}`. Do not fit per height pair. Interior
  same-region is an exact shift of four families in `k_zm`; **cross-region is not a shift at all**.
- **Height dependence at fixed k_ρ and region pair spans exactly four products**
  `e^{∓jk_zm z′}e^{∓jk_zn z}`. It is a *span*, **not** a fittable variable — LOW–HIGH has no single one.
- `Bessel.cs` — J₀/J₁/Y₀/Y₁/H₀⁽²⁾/H₁⁽²⁾ for complex argument, **written from the defining series**,
  no package added. Series below |z| = 13, Hankel asymptotic above. J 2.9e-13 / Y 5.6e-11.

### 3.2 The mesher (`SurfaceMesher`, `PlanarMesh`, `PlanarMeshReport`)

- **Tensor-product grid**, spacing derived **per axis** from the narrowest run along that axis.
  A gridline comes from an **axis-parallel boundary edge, never from a vertex** — a Manhattan
  polygon tiles exactly and a 194-vertex smooth outline contributes only its two end caps.
- Cell order is `(LayerIndex, IY, IX)` compared as integers; `cellAt` is a plain `int[]`.
  **R-via-5: all horizontal bases precede all vertical ones**; vertical order is (via as given, IY, IX).
- **N counts BASIS FUNCTIONS, not cells** (shared internal edges, ≈2× cells) — R17 is about N.
  Reporting cells where N is wanted is a factor-of-2 error in the one number the mesher produces.
- Edge grading reuses R-mom-8's cell-size FIELD and `GeometricSlopeFor`, but **kernel B marches it
  with `SurfaceMesher.PartitionGraded`, not `BoundaryMesher.PartitionFractions`** (M0, 2026-09-09).
  Kernel A's marcher takes a half-step look-ahead clamped to the interval end; that end is usually an
  attractor, the field there is `c₀`, and the whole approach to it therefore collapsed into a uniform
  crawl at the finest cell size instead of grading down. `PartitionGraded` solves for the largest
  step consistent with the field at its own far end in closed form
  (`s ≤ (c₀ + g·d)/(1 + g)`, or `c₀` once `d ≤ c₀`) and takes no look-ahead at all. **Kernel A's is
  untouched — every kernel-A number sits on it.** **Reference length is the metal AT EACH EDGE**
  (`PlanarEdgeReference.LocalConductorWidth`, the shipping default since 2026-09-09 — note both
  differ from kernel A's smallest-dimension rule). It was the narrowest conductor ANYWHERE
  (`ConductorWidth`, still reachable and still what every pre-2026-09-09 number sits on), which put
  a 3%-of-the-narrowest cell at every rim in the layout and made one narrow feature pay for fans
  across the whole part. `g` is still derived from the global narrowest and every per-edge `c₀` is
  floored at the global one, so the mode may only COARSEN and a uniform line is bit-identical.
  `RESOLVED.md` §M4. Growth ratio is *derived*, `r = (h_max/c₀)^(1/EdgeCells)`, never fixed
  at 1.7. `EdgeFractionOfReference` = 0.03, `EdgeGrowthRatio` = 1.7 — **but the REALISED fraction is
  `max(3%, 1/(MinCellsAcross · MaxEdgeRefinement))`** (EFAN, 2026-09-15): 3% of the metal said nothing
  about the mesh that metal is meshed at, so coarsening the mesh LENGTHENED the fan. Inert at 4 across
  and above, so the default is bit-identical. `RESOLVED.md` §EFAN.
  **`g` IS NO LONGER GLOBAL either (ANT-2, 2026-09-10)** — each attractor derives its own `r` from
  its own `c₀` against the bulk cap **where its own fan starts**, because the global one was derived
  against `min(hx, hy)`, which with the transmission-line mesh on is the field's FINEST pitch
  anywhere: every fan on the board was rated for the narrowest neck on it, and the realised climb ran
  6 cells against the 3 requested (8 at the feed rim of the same board with its connector deleted). Both `c₀_i` and `g_i` are floored at the global pair, so the field
  is pointwise ≥ the old one and the count is still bounded above by it; **with no pitch field the
  local bulk IS `hMax`, so the per-axis rule is bit-identical** and `LocalEdgeReferenceTests`' pinned
  198 still reads 198. Worth 14,709 → 11,754 unknowns and a longest fan of 6 → 4 on the measured patch board.
  **`EdgeCells` is still not always reachable and the mesher now SAYS so** rather than coarsening the
  edge cell to make it come out right: `GrowthRatioFor` clamps `r` at 3, so a climb steeper than
  `3^EdgeCells` simply runs longer. `RESOLVED.md` §ANT-2 records both rejected levers — a λ-relative
  floor on `c₀` cannot be sized (the number that closes an imported patch is 5× coarser than the
  legitimate edge cell of a plain 200 µm line), and a fan-length cap was built, measured to change not
  one cell, and removed for coupling `c₀` to Cells per wavelength.
- The mesh is **exactly translation-invariant** — anchored to the artwork, not the world origin.
- **Edge attractor**: an axis-parallel boundary edge earns a graded fan if it is ≥ **0.2 × the
  polygon's own extent** across it **OR** both its corners are convex (it *terminates* the
  conductor). An **OR**, so nothing that graded before can stop. Floor **0.02 × extent**
  (`CapMinFractionOfExtent`, derived: R17's ~5,000 unknowns ≈ 2,500 cells ≈ a 50×50 grid ⇒ one cell
  is ~2% of the extent at the finest affordable mesh).
- **THE TWO SIZING CONTROLS ARE A `min` IN BOTH AXES, AND THAT MAKES BOTH λ CONTROLS INERT ON
  GEOMETRY-BOUND ARTWORK.** `h = min(λ_g/CellsPerWavelength, narrowest/MinCellsAcrossConductor)`, the
  same min for x and for y, so wherever the metal is narrower than a λ cell the geometry term wins in
  BOTH directions and neither Cells per wavelength nor Mesh frequency can move the mesh AT ALL, at
  any value. Owner report, three times. **`PlanarMeshSettings.CurrentModel` (default
  `PlanarCurrentModel.None`) is what separates them, and it is a statement about the STRUCTURE rather
  than about the algorithm.** `TransmissionLine` makes them ORTHOGONAL — λ ALONG the current with no
  narrowness floor, narrowness ACROSS it — and the direction is a per-point FIELD
  (`PlanarMeshPitchField`), so a bend is followed rather than averaged. Measured on the owner's
  connector cutout: N = 3,521 at cells/λ 20, 10 and 5 and at 10 GHz and 100 MHz alike at `None`;
  1,971 / 1,715 / 1,652 at `TransmissionLine`. `RESOLVED.md` §M2.
  **`Sheet` is ANT-3's second answer to the same question, for the case the first DECLINES by
  construction** — a wide radiator, where the current varies on the scale of a wavelength in BOTH
  axes and the direction question is meaningless. λ_g/N in both directions, floored locally by
  `localWidth/MinCellsAcrossConductor` only where the metal is genuinely narrower than that; same
  field, same longest-chord width estimator, same Lipschitz envelope, same one-way floor at the
  per-axis rule. **It never declines**, and **the aspect cap cannot bind on it** (both axes are asked
  for the same number at every point, so the requested aspect is exactly 1:1). **The two are ONE
  three-way enum rather than two booleans** — the intents are mutually exclusive, and two flags that
  can both be true is a state nothing downstream could act on. `RESOLVED.md` §ANT-3.
- **Cell-size cap**: `cellSize = λ_g(f_mesh)/N = c/(f_mesh·√ε·N)` — depends only on the **product**
  `MeshFrequencyHz × CellsPerWavelength`. Effective cells/λ at the sweep top is
  `CellsPerWavelength × MeshFrequencyHz / sweepTop`, a physical quantity, never hertz.
- **Conformal cut cells** (`PlanarCellRegion`, off by default — see §4): a cut cell is a **LIST of
  convex pieces**, not a half-plane; a whole rectangle is a **null** region, not a 4-vertex piece.
  `Contains` uses a half-plane test on a convex piece and a ray cast otherwise; `Area`/`Centroid` are
  signed-area formulas valid for any simple polygon. `RooftopSupport` measures the ramp from the
  metal's own boundary as weighted strips (`FlowSimple`, `IsFlowSimple`, `Tiles` builds X and falls
  back to Y). `PlanarMeshReport.MinCellEdgeM`/`MaxCellEdgeM` report the **GRID's** extents, never the
  cut region's.
- SOLID via footprints are emitted as **hard gridlines** and get **no** conductor-rim edge grading. On Band (PCM-7) an
  eligible via (`PlanarViaWallPlan.Eligible`: extent ≤ 4 × length, and either 3–16 vertices and SIMPLE — convex, or non-convex
  with no outline edge under ¼ of the cell beneath it — or more vertices all on one circle, re-flattened to the 12-gon of the
  circle's area, BST-3) is a **WALL** instead: its outline is
  meshed conforming, its barrel carries `PlanarBasis.IsWall` bases, and it adds no gridline. `PlanarMeshSettings.ViaWalls`
  (engine seam, default true, no `.cem` key) turns walls off. **A wall's current is its panel AND its foot fans**
  (`PlanarBasisFunctions.WallFeet`: the triangle half on each foot triangle whose edge is the wall's segment), because its
  end charge is the ±1/A pulse on that triangle; every consumer of a wall's current — the fill's vector terms
  (`WallEntries`), the far field, the surface-wave launch, the current moment — takes both (R-pcm10-5).
- **PCM-5 — the conforming BAND** (`PlanarBandMesher`, `PlanarBandTriangulation`; `PlanarBoundaryCells.Band`). Built per
  level after the grid and any stacked region and BEFORE the local grid, which keeps the band and the ring around it
  elementary (`PlanarLocalGrid.Inputs.KeepElementary`). With no oblique edge on any level nothing runs, so a Manhattan
  mesh is Staircase's by construction. Each oblique edge's rows are read off a STRIP meshed by `SurfaceMesher.Mesh`
  itself with the run's settings, so it gets the fan a Manhattan edge in its place would get; stacks of rotated
  rectangles along straight edges (wall to wall between anti-parallel ones); CURVED ROWS on concentric circular arc pairs
  found from the flattened outline, matched over the range both runs cover and re-flattened at one angular step, each
  ending in a narrow FANNED triangle column (the only place a curved row's rows couple); a finely flattened non-circular
  curve (a taper's flank) RE-FLATTENED within 1 % of the width and 1e-3 of its own radius of curvature and carried by a
  CHAIN STACK — one row set (the edge mesh's rows, scaled to each chord's width) along the whole flank, rectangles on each
  chord and fanned joint columns through the bends; a flattened curve is ONE edge to the attractor rule and its strips
  are as long as the chain; triangles for the rest, one constrained triangulation per connected removed region, refined from
  a queue over spatial bins with a size field that is each oblique edge's own c₀ and growth. **The band works in µm about the artwork's low corner** (PCM-2's absolute
  tolerances) and hands back exact metres for ring vertices, grid nodes and curved-row points. **A VETO keeps it off**
  each port's calibrated end run — the grown lead plus `EndRun − lead` of drawn metal, NOT the local grid's ±3h window,
  which reaches 300 µm into the artwork on 100 µm GaAs and swallowed all of MCurve — via footprints and the cell around
  them and stacked interiors; what it would have taken is cut back and counted (`PlanarMeshReport.BandCutBacks`). **A film
  is not vetoed (BST-4)**: its outline is a band constraint — a stack is split at it by a fanned column, a curved-row column
  crossing it is cut back — and `Validate` refuses an element that straddles it (`PlanarBandFilms.cs`).
  **Cost, since PCM-5b** (`RESOLVED.md` §PCM-5b): every shipped example's band meshes in under 2 s (Release); curved-row
  examples are 0.53–1.06× the staircase's N, Interdigital 1.27×, the Klopfenstein taper 2.18× WITH edge rows along its
  flanks (the staircase has none there), Hairpin 2.1× (mitres on a grid two cells across — triangles are isotropic). Every triangle under 20° is counted by cause in
  `PlanarBandLevelCounts`. **Two traps**: the edge-attractor rule's "both corners convex" must mean real corners (≥ 30°
  turn) or every second chord of a flattened convex curve earns the full fan; and anything that lengthens an edge must
  ask the VETO the per-edge pass asks, because a cut-back takes the whole edge back to the staircase. **A third, found by
  PCM-6: `PlanarBandMesh.Validate` cannot see a MISSING basis** — every basis it checks conforms — so a band mesh can pass
  it and still sever a conductor. `BlockColumnAt` wrapped angles into [0, 2π) from θ₀, a curved row's non-radial first end
  face put part of its end column just below θ₀, and one end of every arc on the shipped dividers had no basis to the
  region beside it; the solve's severed-conductor guard then quietly re-meshed those runs as the staircase. Ask a band
  mesh to CONDUCT (`PlanarConductors`), not only to validate. `OfferedBoundaryCells` lists Band, Staircase, Conformal
  (PCM-9).

### 3.3 The fill (`PlanarFill`, `RectangleIntegrals`, `SingularExtraction`, `PolygonIntegrals`)

- Rooftop basis (`PlanarBasisFunctions`), normalised to **unit total current across the shared
  edge**; divergence is ±1/Area pulses. **A via is a rooftop in z** — same divergence pulse, uniform
  current over the footprint.
- **PCM-4 — the band's EDGE basis** (`PlanarBasisDirection.Edge`, `PlanarBandElements.cs`,
  `PlanarBasisFunctions.HalfSupports`). A band element is a `PlanarCell` with a `Shape` (rotated rectangle, triangle,
  curved-row trapezoid; IX = IY = −1); its basis names its shared edge as two points, and a grid cell's half is the
  STRIP of it that edge spans. Every half is a polygon with an affine current of unit flux and a ±1/A pulse, by two
  constructions: a quad half κ·ŝ·d(r, F) (ŝ along the side edges — the axis rooftop, the rotated rectangle, the
  trapezoid and any strip, no case logic) and a triangle half M·(r − p). **A triangle facing a curved row is NOT the
  standard RWG half**: the row's normal current rises linearly along its cut, so the triangle takes the row's two end
  values — the second member of its one-parameter family — and only then does the triangle layer conform. A rectangle
  against a trapezoid cannot conform and `PlanarBandMesh.Validate` refuses it. Band elements and bases follow the grid's
  of their level (D4).
- **`PlanarBandFill` fills a band mesh by SPLITTING it**: the grid block is today's `PlanarFill.FillLower` on the grid
  sub-mesh, copied (bit-identity is structural), and the band rows are per support-pair 3×3 moment matrices — closed-form
  inner (`CoresXY`), PCM-1's geo2×n6 outer for self/touching pairs with a triangle collapsed at the vertex farthest from
  the partner, MidNodes/FarNodes beyond. Each unordered support pair is integrated once and scattered serially; **a
  diagonal's cross term P(h₀,h₁) + P(h₁,h₀) is two terms** (missing it read 4–52 % off every such diagonal and showed only
  as a worse fit residual). Overlapping supports (a strip and its own cell) are cut along the inner's edge lines first.
  The near remainder takes 8 nodes only for pairs that TOUCH; a separated near pair takes MidNodes. **Z is symmetric by
  storage, so reciprocity is measured with `PlanarBandFill.EntryAt` both ways round, never off Z.** The grid core builders
  (`PlanarFill.BuildCores` and the reference fills) still REFUSE a band mesh by name; `PlanarSolveContext` fills one through
  `PlanarBandFill`, on the tensor grid or on the local grid's support mesh, whose band elements sort after their level's
  grid cells. Its `Cores` is then the grid part's, `BandCores` the band's, and `Gram` the band fill's own
  (`PlanarGram.Build(PlanarBandCores)`), which the power budget reads so it books the loss the matrix carried. The band is
  58–92 % of fill time on PCM-3's lines and run classes do not change that — the triangles' touching pairs are the cost.
  `RESOLVED.md` §PCM-4, §PCM-6.
- **PCM-6b — the band on the GENERAL kernel** (`PlanarBandFillLevels.cs`): several levels, a layered stack, vias beside the
  band. **The grid part is NOT a prefix on several levels** (D4 puts a level's band between its grid and the next level's),
  so it is reached through `GridPart`'s maps (`GridCellOf`, `GridBasisOf`, `CellOfGrid`, `BasisOfGrid`) and the grid block is
  `FillMultiLevelLower`'s on the grid mesh, bit for bit; on one level the maps are the identity and nothing moved. Every
  support pair reads its own (level, level) pairing (`BandPairings`); a cross-level pair keeps its surface-wave logarithms
  in closed form like any other. MIM-8's shallow images are put back over polygons
  (`PolygonIntegrals.InverseAtComplexOffset`). **The via × band block has TWO terms** — the z-averaged ∂G/∂ρ against the
  half's affine current AND the via's foot pulses against the half's pulse through G_q (`ViaBand`); the first build missed
  the scalar one and no reciprocity, conformity or conduction check sees it. Its gate applies `ViaBand` to GRID rooftops and
  compares with the grid fill's own via entries. Translation classes require the same level (a run id is per level).
  `RESOLVED.md` §PCM-6b.
- `RectangleIntegrals` — six closed-form inner integrals over a rectangle for an in-plane point
  (`∫∫dS/R`, `∫∫ln r dS`, `∫∫r dS` and their three first moments), built from a **corner primitive**
  so interior/edge/corner are one case. `PolygonIntegrals.CoresXY` generalises the same six onto a
  convex piece; its edge reduction needs neither convexity nor the point being inside.
- **Quadrature keyed on τ = centroid separation ÷ larger cell diagonal.** Self: 10-pt Gauss/axis on
  **4×4 Chebyshev-clustered** panels (`t_k = ½(1−cos(πk/p))`); τ<1.6: 10-pt on 3×3 clustered;
  τ<4: 5-pt, 1 panel; τ≥4: 3-pt, 1 panel. **The inner integral is closed form in every row.**
  Remainder quadrature **8 / 4 / 2 points per axis** (near/mid/far), on **both** inner and outer.
- Remainder by subtraction with a ρ floor of **1e-8 × smallest cell**; below it the analytic limit.
- **Three singular pieces**, and the second is the one that gets missed: `1/ρ`; a real `ln ρ`
  **per surface-wave pole** with coefficient **−Residue/2π**; the image sum (smooth only if `b_i` is
  not small — "the images are smooth" is FALSE on the FR-4 starter). Extraction order default **1**
  (0 and 2 reachable; order 2 costs the `∫∫r` and `∫∫u·r` cores).
- **Multi-level fill** (`FillMultiLevel`), three blocks: scalar (generalised, geometric cores
  reused); ẑẑ (the scalar block's cell-pair integral with G_A^zz × ℓ_mℓ_n); ẑx̂/ẑŷ — **the only new
  machinery** — integrates ∂G/∂x, odd in x−x′, direct graded quadrature. `PlanarFillCores.DirPos`
  caches direction cores.
- **The via z-integral is a closed-form split, not a quadrature.** `ViaZIntegral.cs` — prism core,
  z-averaged terms, mixed derivative; `RectangleIntegrals.Corner0AtOffset` / `InverseAtOffset` are
  the lifted rectangle closed form. `ViaZNodes = 2` (bounded half's Gauss rule in z; **1 would be
  the midpoint rule this exists to undo**), `ViaZStaticNodes = 10` (singular half's t-rule, per panel).
- Every vertical basis's current flows **+z** (no per-basis direction factor in the ẑẑ block).
- **The fill is ~3 decades more accurate than the kernel**: 5.0e-6 against the εᵣ=1 reduction,
  5.4e-3 worst against direct Sommerfeld — which is the kernel's own ≤6e-3. **Chasing the quadrature
  further is wasted work.** On a cut mesh: non-self 1.5e-12…1.1e-11, scalar self 1.35e-6, vector self
  2.34e-6, non-convex cells 1.46e-6 — gates at 5e-6, because the reference rule's own pulse-self
  residual is 3.3e-7. Shipped reference rule: **(grading levels 3, outer 8, inner 24)**.

### 3.4 Ports, excitation, solve, de-embedding

- `PlanarPort` (type, resolution, refusals) · `PlanarExcitation` (`B`, multi-RHS,
  `Y = BᵀZ⁻¹B`, raw S, line current) · `PlanarCalibration` (`BuildLine`, `SuggestDeltas`,
  `SuggestLengths`, `SameCrossSection`) · `PlanarDeembed` (`C_pul` from the planar statics) ·
  `PlanarSolve` (per-frequency kernel cache, `PlanarPortCalibrator`, sweep driver, `VerticalRangeVerdict`).
- **The calibration ALGEBRA is solver-independent and lives in `src/Engine/Calibration/`** (PWL-1):
  `LineCalibration` (γ from ½·tr(M), separation choice and plan), `LineDeembed` (error box, P-port peel,
  block peel, modal→terminal, `Z_c`, renormalisation), `ModalLineCalibration` (the N-conductor group) and
  `LineCalibrator` (the branch state `PlanarPortCalibrator` drives). Nothing there may name a planar type —
  `LineCalibrationTests` scans for it — because the 3D wall port calls the same code.
- **Port cut**: reference plane = the shared edge of the two outermost cells, **one cell in** from
  the drawn metal; the half-cell beyond is error box. A calibrated edge port may state
  `PlaneShiftM`, inward only (`PlanarPlaneShift`). Ground reference
  is the slab's ground plane unless the port names a return conductor (RP-2a). `PlanarPort.LayerIndex` is `int?` — null infers **one** candidate
  or refuses by name.
- **`PlanarPortKind` — three port types.** `Internal` is a gap in a via under the label: to the plane, or
  (`Reference = ViaBetweenLevels`, LVP-1/2) between two levels, driving the chain segment next to the + level.
  `Edge` is the above.
  `InternalDeltaGap` cuts an INTERIOR gridline of a conductor (metal both sides), nearest the placed
  point, and reports `GapOffsetM` — how far the snap moved it, bounded by half a cell. Same basis,
  same incidence matrix, same `Y = BᵀZ⁻¹B`. **An internal port is NOT de-embedded and cannot be**:
  there is no feed outside an interior cut, so no error box, no standard and no `Z_c` — it takes
  `PlanarSolve.IdentityBox` and `Z_c = Z₀`, which is arithmetic that provably changes nothing (gated
  at < 1e-12 against `Deembed = false`). It grows no feed lead and raises no clearance warning, and
  its DIRECTION is required rather than inferred (a label mid-conductor is equidistant from all four
  edges). **A delta gap is a SERIES source: a centred gap gives S₁₃ = −S₂₃, measured to 16 digits.**
  `PlanarPortResolution.IsDeembeddable` is the one place the two kinds are distinguished downstream.
- **LF1 — `PlanarDcSolve` is the 0 Hz point, and it is NOT a frequency of this sweep.** `PlanarSolve.Run`
  takes 0 out of the frequency array before anything else reads it and splices the point back on the
  front, so nothing below that line has a zero to branch on and every AC point is bit-identical with
  and without it. The solve is a CONDUCTION network on the rooftop basis — one resistor per basis
  function, the same conduction graph `PlanarConductors` already reads — and its ports are terminal
  PAIRS rather than delta gaps, because a delta gap drives the structure against the plane through the
  FIELD and there is no field at DC (modelled as a series source it would publish S = I for a solid
  piece of copper). A port with no DC path gets **exactly** zero, decided on the component graph rather
  than read off a solve whose residual times a few thousand siemens looks like a large leakage. A sweep
  of nothing but 0 Hz is an answer, not a refusal. `RESOLVED.md` §LF1.
- **R-fed-1. The solver grows its own calibration feed** (`PlanarFeedExtension`, 2026-08-12), before
  meshing, by extruding each port's own polygon outward from its drawn end face by whatever uniform
  line the calibration is short of. **The user never adds a feed line to their artwork** — §10.6 now
  states that as a requirement. A feed that is already uniform grows nothing and the problem reaches
  the mesher **by reference**, which is what keeps every number in `HISTORY.md` reproducible;
  `Assert.Same` is the gate, because a vertex-count assertion would drift. **Running out of metal
  counts as uniform** — a short line is a SHORT structure, not a flared one, and `EndRunCellsFor`
  already clamps for it. Uniformity tolerance is **0.1% of the port width**, tight because the
  quantity it protects is amplified by 1/a₂₁². Everything it is not sure of is DECLINED (end face not
  a single straight segment, ambiguous level, lead would hit other metal) — a decline is the
  pre-existing behaviour plus the pre-existing warning.
- **R-fed-2. The lead is peeled EXACTLY, before renormalisation**: `S_ij *= exp(γ_iℓ_i + γ_jℓ_j)`,
  with γ the value the two-line calibration measured **for that same cross-section**, and ℓ measured
  from the resolutions as `|ReferencePlaneM − DrawnEdgeM|` (the lead **minus the outermost cell**, which
  the error box already owns). "Matched" means matched in `Z_c`, so peeling after `Renormalise` puts
  back a reflection that was never there. A port that grew nothing is **bit-identical** — no `exp(0)`.
- **R-prt-15. σ_max(S) ≤ 1 is checked on the answer that ships**, per frequency, against a **uniform
  real** reference (per-port Z₀ may differ and may be complex; σ_max is reference-dependent, so asking
  it of the published matrix flags passive networks). A note carrying the worst value and its
  frequency, tolerance 1e-3 — not a refusal, which would discard a whole sweep for one point.
- **Two standards per port cross-section**; the count for a band is derived by `SuggestDeltas` (one
  separation covers a usable 8:1, designed to **4:1** for margin). `TargetElectricalDegrees = 60`.
  `SuggestLengths` returns a **separation**, never a second absolute length. `SameCrossSection`
  tolerance **1e-12**. Default feed length **3 substrate heights**.
- One `Dcim.Fit` per (slab, frequency) serves the DUT and every standard; one geometric core per
  mesh. A two-level structure with a via costs **9 fits per frequency**; a calibration standard adds
  **zero**. D7's fit-count bound is arithmetic: `6 + n_z(n_z+1)/2 + n_z·levels` (13 on the two-level
  fixture), **independent of N**.
- `PlanarAdaptiveSweep` — `PlanarSolveSettings.Adaptive` default **null**; `SolveRawAt`/`DeembedAt`
  are shared local functions so OFF is bit-identical. Default interpolant **`CubicSpline`**
  (measured winner); `Rational` (Floater-Hormann, d = 3) reachable. The refinement criterion must be
  an **ERROR** (solved midpoint vs interpolant prediction), never a residual.
- **The never-add property, as narrowed by ANT-9 (2026-09-10):** *adaptive refinement never adds a
  frequency the user did not ask for; the **resonance search**, when it is switched on, may — and
  flags every point it adds.* Refinement still bisects grid INDICES, so it cannot express an off-grid
  frequency at all, and with `PlanarAdaptiveSettings.Search` null (the default) the sweep is
  bit-identical to L9e's. The narrowing exists because the old property is exactly what makes a
  high-Q answer unreachable: a 51-point grid can be 86 % solved, miss its tolerance twenty times over,
  and never once look where the resonance is.
- `PlanarResonanceSearch` (**ANT-9**) — pure, no solve; takes a `PlanarResonanceProbe` DELEGATE, which
  is why its six accuracy gates run in under 4 ms on an analytic RLC instead of on a structure whose
  true answer nobody has. Seeds on **Im(Z_in) crossing zero** read off the interpolant (no solve);
  **every reported number comes off SOLVED points**, never the interpolant. **Q = f₀·|dX/df| / 2R in
  BOTH the series and parallel cases** — they are one formula, and the sign of dX/df is the LABEL, not
  part of the magnitude. For a one-port it is the resonator's OWN Q, not the loaded Q.
  - **Bisect with the PLAIN MIDPOINT, never regula falsi.** X(f) through a resonance is nearly linear,
    so a regula-falsi probe lands on the root at once and then *the bracket never shrinks* — measured
    at 24 solves (the whole cap) against 15, and, far worse, a 60 MHz final bracket whose secant gave
    **Q = 281 against a true 214** beside an f₀ exact to ten digits. `RESOLVED.md` §ANT-9.
  - Stage B (resolving the curve) has **no grid to stop it**, so it carries its own floor at **half the
    resonance's own bandwidth** over a **±1.5 bandwidth window**, with out-of-window sub-intervals
    dropped. Without both, the split-both-halves recursion is 2^k and eats the cap every time.
  - **It needs a sign to bracket**: a resonance whose whole reactance excursion falls between two
    neighbouring SOLVED points is not found, and the note says so rather than implying there is none.
- **The adaptive report LEADS with `CONVERGED` / `DID NOT CONVERGE`** (ANT-9 §4), then the counts —
  never the other way round — and `PlanarSolveResult.AdaptiveConverged` carries the same verdict as a
  `bool?` so a caller need not parse prose. Above 80 % solved it says the adaptive path saved little;
  at 100 % that it saved nothing. A non-converged run names the remedy in the same sentence.
- **PCM-6 — a band run's ports and calibration.** A port's feed is on the grid (the band's veto), so ports, error boxes
  and standards are the grid's; a standard carries no band. An edge port DRAWN on an oblique edge is refused before
  meshing (`PlanarFeedExtension.ObliqueEndFace`). PCAL3's profile and PCAL4's group read the metal beside a feed
  gridline by gridline, and a band element is invisible to that walk; `PlanarKernel.Solve` therefore answers ANY
  feed-clearance refusal of a band run on the staircase, leading with `BandSteppedAsideNote` (a genuine breach is
  refused there too). The grounded edge port's outer pulse on a band mesh is `PlanarBandFill.PulsePotential`. The DC
  point makes band bases and their neighbours MIXED branches with R = Rs·⟨f_m, f_n⟩ (`PlanarHalfGram`), because a
  two-point flux between triangle centroids is not consistent; a Manhattan mesh never reaches it. A cell carrying a
  STRIP half is split into atoms, one DC node each (`PlanarDcAtoms`, BST-10): one node per cell made every long band
  row a lossless bus. `RESOLVED.md` §BST-10.
- `PlanarCurrentDensity` — `I_x(cell) = ½·Σ I_b` over covering x-rooftops; `J = I / transverse
  extent` (**`Area / Width`**, not `Height`); `Iz` is a CURRENT in amperes with its own normalisation
  and caption, and `Magnitude` is Jx/Jy only. One excitation, one frequency: no superposition, no sweep.

- **PCM-6 — current density on a band** maps each band half exactly (f at the half's centroid × its area over the
  cell's), draws every band element as a polygon PIECE (`PlanarCurrentPiece.Ring`, never its bounding box), and
  `PlanarCurrentDensity.CutCurrent` integrates J·n̂ along any straight cut exactly on a tensor grid or a band — the check
  the column identity above cannot make where there are no columns.
### 3.6 The far field (`PlanarFarField`, ANT-4)

- **`F_θ = −(jk₀η₀/4π)·f_TM(θ)·(J̃_x cosφ + J̃_y sinφ)`, `F_φ = −(jk₀η₀/4π)·f_TE(θ)·(−J̃_x sinφ +
  J̃_y cosφ)`**, with `J̃` the 2-D transform of the surface current at `k = k₀sinθ(cosφ, sinφ)` in
  `SommerfeldIntegral`'s own convention (`J̃(k) = ∫J e^{+jk·r}d²r`). `F = lim r·e^{+jk₀r}·E`, VOLTS —
  r-normalised with the propagation phase removed, and **not** "E at 1 m".
- **R-ant-1. Nothing on this path may call `Dcim`, `SommerfeldIntegral` or any spatial-domain
  kernel.** The far field needs the SPECTRAL function at one k_ρ per direction, in closed form; routing
  it through DCIM would import a validated-range refusal it does not need. Held by a source scan.
- **R-ant-2. `PlanarProblem.RequiresGeneralKernel` picks the spectral kernel, not the far field.**
  That is the single place the FILL makes the same choice; a far field that re-derived it could
  disagree with the currents it is transforming, silently, and only on a stratified stack.
- **The θ axis spans 0…90° and the run says why** — the ground plane and every dielectric layer are
  laterally infinite, and the model has **no lower half-space at all**: a PEC floor makes the field
  below *identically zero by construction*, and CL4's conducting floor is a boundary CONDITION that
  computes no transmitted field, so what is missing below is a REGION rather than a small number.
  Either way an axis padded with those zeros reads as a measured front-to-back ratio.
  `PlanarFarFieldGrid.MaxThetaDeg` is the one constant a finite-ground phase moves; the θ values are
  DATA. Group `"farfield"`, cubes `Etheta`/`Ephi`/`U`, axes `[freq, theta, phi, port]` —
  **the port axis is there from the first commit** even on a one-port, because retro-fitting an axis
  onto a shipped cube is not free.
  **ANT-11 was that phase and it left the constant at 90, on purpose** — see §3.9.
- **BOTH ELEMENT FACTORS ARE EXACTLY ZERO AT θ = 90°, AND THAT IS NOW AN EXPLICIT LIMIT** in
  `FarFieldElementFactors.At` (ANT-11, R-fg-4). At grazing the top half-space's TM characteristic
  IMPEDANCE vanishes and its TE characteristic ADMITTANCE vanishes, so a horizontal current at any
  height launches nothing along the surface — `cos θ·(1 + Γ^e) = 0·2` and `(1 + Γ^h) = 1 + (−1)` in the
  one-slab spelling, the same statement about the terminating region in the general one. It is written
  out because **one of the four kernel × level-position combinations was a NaN**: a BURIED level over a
  stratified stack reads `f_TM` off the cross-region voltage, whose generalised transmission factor
  divides by that vanishing TM impedance, and θ = 90° is the last row of the DEFAULT grid — so `U`,
  `RadiatedPowerW` and every metric read NaN with only "integrates to NaNW" to say so. **The guard is
  on the SINE**: θ = 90° arrives as `Math.PI / 2`, whose `Math.Cos` is 6.1e-17 rather than 0, so a
  cosine test never fires (it was tried, and changed nothing). `RESOLVED.md` §ANT-11.
- **One driven port at 1 V, one frequency, enforced by the signature** — the same rule and the same
  reason as `PlanarCurrentDensity`. The pattern reads `PlanarPortSolution.Currents` directly, never
  the per-cell |J| map, which is a DISPLAY reduction that loses the basis structure.
- **`RooftopSpectrum`**: an x-rooftop is a triangle in x times a rectangle in y. `Ramp(k,w) = ∫₀^w
  s e^{jks}ds` is a **series** for |kw| ≤ 1 — the elementary antiderivative is two terms of size
  `w/|k|` and `1/k²` differencing to `w²/2`, so it has lost half its digits by |kw| = 1e-3 and a
  rooftop is always electrically small. At k = 0 the transform is the rooftop's dipole moment
  `(w_A+w_B)/2` A·m, which is what pins the LEVEL.
- **PCM-6 — a band basis transforms as a VECTOR** (`RooftopSpectrum.OfEdge`, `PlanarPolygonSpectrum.Affine`): an affine
  current on a polygon, e^{jk·o}[c′F₀ + M·F₁] about the centroid. F₀ and F₁ are an EDGE SUM (the divergence theorem) for
  |k|R > 1 and a SERIES over the signed triangle fan for |k|R ≤ 1, which is every mesh element at any sane density — the
  edge sum's terms are of size L/|k| and cancel to the area, so it is useless exactly where production lives. `Of` refuses
  an edge basis by name rather than reading it as a y-rooftop; a grid rooftop keeps the product form, so a Manhattan
  pattern is bit-identical. Beamwidth's current moment and the surface-wave power read `RooftopSpectrum.Vector`.
- **PCM-10 R-pcm10-5 — a VERTICAL current radiates as a SERIES source on the TM line**:
  `f_z = −2 sinθ·V_v^e(z_obs|z′)e^{jk_z0z_obs}/ε*_r(z′)` (`FarFieldElementFactors.Vertical`), integrated in z′ per region
  (`PlanarVerticalSpans`, 12 Gauss nodes per region a via crosses), times the footprint's lateral transform
  (`RooftopSpectrum.OfVertical`: a foot cell, or a wall's edge segment; a wall's foot fans transform as horizontal
  current on their level, `RooftopSpectrum.WallFeet`). Zero at grazing over any dielectric; −2ℓ only in
  bare air. The surface-wave launch gains the series source's hv, vh and vv residue terms (`PlanarPowerBudget`). Gated
  against a short vertical dipole in a grounded slab (pattern to 1e-10 of peak) and by R-ant-3 on a probe-fed patch
  (`Pcm10VerticalFarFieldTests`). A mesh with no vertical basis takes exactly the old arithmetic.
- **Cost, measured (Release, 10 cores, 1°×1° hemisphere = 32,760 directions): N = 3,017 → 1.69 s
  (9.51 s on one core), exactly linear in N and in direction count.** The direct sum is exact and
  nothing is optimised.

### 3.7 The antenna metrics (`PlanarMetrics`, ANT-5)

- **R-ant-4. BOTH GAINS SHIP AND NEITHER IS CALLED JUST "GAIN".** `GainDbi` = D·η_rad = 4π·U_peak /
  P_accepted, **efficiency only, mismatch EXCLUDED**; `RealizedGainDbi` = that times the mismatch
  factor, i.e. 4π·U_peak / P_available, **mismatch INCLUDED**. On a board mismatched by 3 dB the two
  differ by a factor of two, and this is the commonest place antenna tools quietly disagree.
- **R-ant-5. THE EFFICIENCY DENOMINATOR IS P_ACCEPTED = ½Re(Y_jj) OF THE RAW SELF-ADMITTANCE** —
  never an incident power (mismatch is already in Y and counting it twice is the classic double
  count), and never the DE-EMBEDDED S, which describes a different structure with the feed leads
  removed. `PowerAccepted` is published for that reason: an efficiency whose denominator is not
  published cannot be reproduced.
- **R-ant-6. THERE IS EXACTLY ONE MISMATCH FACTOR AND BOTH GAINS READ IT** — `1 − |Γ|²`, with Γ the
  driven port's own **published, de-embedded, renormalised S_jj**. So "the two gains differ by
  exactly the mismatch factor" is structural, not two estimates agreeing.
  **It is the ONE metric here that is not weighed against the raw admittance, and ANT-12 measured
  why.** Every other number in §3.7 is a ratio of two things the same 1 V delta gap produced and is
  therefore scale-invariant in the excitation; the mismatch factor compares an ABSOLUTE admittance
  against Z₀. At a de-embedded edge port the raw Y_jj is the delta gap's own series parasitic —
  precisely what the error box removes — so the raw Γ sits near 1 whatever the antenna does. The
  earlier spelling `4·Re(Z₀)·Re(Y)/|1 + Z₀Y|²` over the RAW Y_jj **is refuted and must not come
  back**: on the shipped 5.8 GHz patch it published a realized gain of −15.05 dBi where the answer is
  4.50 dBi, against a published S₁₁ of −14.31 dB. `PlanarSolve` therefore de-embeds a point BEFORE
  taking that point's pattern, and `PlanarMetricContext.PortReflection` is what it hands over; a
  context built with none leaves `RealizedGainDbi` present-and-refused, with the exact substitute
  (`GainDbi + 10·log₁₀(1 − |S₁₁|²)`) in the refusal.
- **`PowerConductor` IS A REAL INTEGRAL SINCE CL2** — `½∫Re(Z_s)|J|²dS` plus `½Re(Z_barrel)|I|²`,
  evaluated as a quadratic form against the SAME Gram the fill loaded Z_s with, so there is exactly
  one route to it. It is a hard zero only when the metal is a perfect conductor, **and the two ways
  that happens are different facts**: the stackup says so, or the fill carried no term at all
  (`PlanarFillSettings.PerfectConductor` — since CL3 the oracle rather than the default).
  `PlanarPowerBudget.ConductorModelled` separates them,
  because the number cannot; the notes and the caption say which a run is in. `RESOLVED.md` §CL2.
- **`PowerDielectricAndGround` IS A RESIDUAL (accepted − radiated − surface wave − CONDUCTOR), AND
  THAT IS PHYSICS, NOT A SHORTCUT.** Over a laterally infinite lossy substrate a volume integral of
  ωε₀ε″|E|² already contains the whole surface-wave term — the guided mode decays as e^{−2αρ}/ρ and
  never escapes — so the two are not disjoint channels and adding them double-counts. What is
  published is the dielectric loss NOT carried away by a guided mode; on a finite board that is the
  distinction that matters, because the guided part instead reaches the edge.
  **CL7 renamed it, because it carries TWO mechanisms and named one.** `ConductorW` is an integral
  over the FILL's own basis functions; the laterally infinite ground plane has none — it is a
  termination of the Green's function — so what it absorbs can only arrive here. Measured with
  tanδ = 0 and a perfect strip, where the plane is the only absorber in the model, it is the WHOLE of
  this line; on a realistic MMIC run it is 13.7% of it and on FR-4 0.42%. **Splitting it out needs a
  second quadratic form in the spectral domain** (a 2D spectral integral per basis PAIR for
  ½∫Re(Z_s)|H_tan|² over the plane) and is a brief, not a relabelling — `RESOLVED.md` §CL7 §2 is that
  decision. A run whose ground layer has no σ has a perfect plane and this line is dielectric loss
  alone; the extraction's return-plane note is what says which state a run is in.
- **R-ant-3. THE BALANCE CANNOT GATE ITSELF; THE LOSSLESS CASE GATES IT.** With tanδ = 0 the residual
  must be zero, so ½Re(Y_jj) (MoM factorisation), ∫U dΩ (far field) and the pole residues (spectral
  kernel) are three independent routes on one number. **With tanδ = 0 and REAL metal it also gates
  the conductor term's MAGNITUDE** (CL2): that term is then the only absorber and carries 87-99.7 %
  of accepted on the MMIC starter, so an error in it lands in the residual at that scale.
  **Measured: 5.6e-5 on the 1.6 mm FR-4 starter cross-section and 1.6e-4 on a 5× thicker low-εᵣ
  slab**, with the surface wave carrying 20 % and 32 % of the budget respectively.
- **`PowerSurfaceWave` is the residue of the spectral line voltages at the surface-wave poles** —
  `P = Σ_modes β·Σ_j Im[Q_p(β, φ_j)] / (4N_φ)`, the φ rule being the periodic rectangle (**converged
  at 90 samples to eleven digits**; the default 360 costs nothing). It is a **permanent loss** here,
  it is **not radiation**, and it must not be added to it.
- **`BeamwidthDeg` is PER CUT and the cut is NEVER guessed** (R-ant-7) — named by the caller, or
  derived from the current transform **at the peak direction** and reported as derived, with the φ
  actually used on the cube's own `cut` axis. **The cut dominates the answer**: 157° E-plane against
  84° H-plane on one measured patch.
- **`FrontToBackDb` is PRESENT AND REFUSED**, its `Evaluate` already written and already correct, so
  the finite-ground phase flips ONE predicate (`Grid.ThetaDeg[^1] > MaxThetaDeg`) and re-plumbs
  nothing. **ANT-11 NARROWED it and the staging held**: the tail of the sentence now comes from
  `PlanarFiniteGround.CanCorrect`, a function of the PROBLEM, so an outline present and an outline
  absent get different sentences and the present one quotes the outline's own size in λ₀ — one
  predicate, one call site, and not one line changed in the registry's shape, the cube list, the
  exporter, the CLI or the Data Display. §3.9. `DirectivityPeakPhiDeg` refuses at a broadside peak,
  where every azimuth names the same direction.
- **Cost, measured (Release, 10 cores, 1°×1° hemisphere):** the whole registry is **20-40 ms** against
  a 287-2,429 ms pattern and a 58-1,961 ms solve, from N = 237 to N = 3,831 — about **1 %** of the
  pattern. Which is why there is no switch to turn the metrics off.
- Cubes: group `"farfield"`, `[freq, port]` each, except `BeamwidthDeg` at `[freq, cut, port]`. **A
  metric is published as ONE cube over the whole sweep or not at all** — a `DataCube` has no
  missing-value concept — and a refused one arrives as a note in the registry's own wording.

### 3.8 Polarization (`PlanarPolarization`, ANT-6)

- **R-ant-8. A CROSS-POL NUMBER CARRIES ITS DEFINITION.** Ludwig's first, second and third definitions
  give different numbers for the same antenna; the **THIRD** is computed, because it is the
  antenna-measurement standard. It is in the cube NAMES — `CoPolLudwig3Db` / `CrossPolLudwig3Db`, never
  `CrossPolDb` — **and** in `PlanarPolarization.Cubes`' own note, which a picker, a listing and an
  exporter read rather than restate. **A second definition would be a second CUBE, never a mode**: a
  switch that re-points an existing cube makes every exported file ambiguous after the fact.
  `E_co = E_θcos(φ−φ₀) − E_φsin(φ−φ₀)`, `E_cross = E_θsin(φ−φ₀) + E_φcos(φ−φ₀)` on ANT-4's own triad,
  where at θ = 0 the two unit vectors are the azimuths φ₀ and φ₀+90° for EVERY φ — which is the
  property Ludwig-3 exists to have and is what makes the reduction, not the algebra, the evidence.
- **R-ant-9. φ₀ IS NAMED OR DERIVED-AND-REPORTED, NEVER GUESSED — AND THE DERIVED ONE IS THE BEAMWIDTH
  CUT'S OWN AXIS.** `PlanarMetricSettings.PolarizationReferencePhiDeg` wins when set; otherwise
  `PlanarBeamwidth.AxisAtPatternPeak`, **the one call ANT-5's cut also makes**, because "the dominant
  current axis" is one physical quantity and computing it twice is two definitions of it. Ambiguous
  (minor/major past `AxisAmbiguityRatio`; a circularly polarized current reads **1.0 exactly**) or no
  current moment at all ⇒ **REFUSED**, and the refusal points at the axial ratio, which is why that
  cube is in the same phase. **A derived φ₀ must AGREE across the sweep** or the pair is refused for
  the whole set — same rule and same reason as the beamwidth cut axis.
- **φ₀ is an AXIS, not a direction: φ₀ + 180° flips both components' SIGN and neither magnitude**, so
  ANT-6 deliberately does not fold it toward the peak the way ANT-5's cut must. Load-bearing rather
  than tidy — the same symmetric patch reports 0.00° at two mesh densities and 180.00° at a third.
- **R-ant-10. THE SENSE IS IEEE AND IS DERIVED FROM THIS DIRECTORY'S OWN TRIAD, NOT QUOTED.**
  (E × dE/dt)·r̂ = ω·Im{E_θ·conj(E_φ)}, so **RHCP ⟺ Im{E_θ·conj(E_φ)} > 0**; the check that it is the
  right hand is that (θ̂, φ̂, r̂) is right-handed as (x̂, ŷ, ẑ) is, i.e. "x̂ − jŷ along +ẑ is RHCP" in
  this e^{jωt} convention. `PolarizationSense` is the normalised **Stokes V**,
  `2·Im{E_θconj(E_φ)}/(|E_θ|²+|E_φ|²)`: sign = sense, magnitude = how circular, so a nearly linear
  direction reads ≈ 0 rather than being assigned a sense. Gated against the TIME-SAMPLED rotation of
  the real field vector, both signs.
- **`AxialRatioDb` is written `(T + √(T²−4Im²))/(2|Im|)` and that spelling is required, not tidy.**
  The ratio-of-circular-magnitudes form subtracts two nearly equal numbers exactly where a nominally
  linear antenna's answer lives. **Pure linear takes a NAMED SENTINEL of 100 dB** — not ∞, not a NaN,
  not a plausible clamp (which would make "linear" indistinguishable from "quite linear").
  |s₃| = 2·AR/(AR²+1) exactly, so the two cubes are the ellipse's shape and its direction of travel.
- **The dB floor is −400 dB and −300 dB was measurably WRONG.** A grazing co-pol over a PEC plane is a
  genuine round-off zero near −320 to −340 dB, and a −300 dB floor CLIPPED it. **A sentinel that sits
  above real data is a clamp, not a floor**; −400 dB is reachable by nothing but an exact zero, which
  §5.1's principal-plane cross-pol genuinely is.
- **R-ant-11. THE REPORTED CROSS-POL FLOOR IS THE MESH'S, AND IT IS SAID WHEREVER CROSS-POL IS.**
  Measured on a symmetric 29.18 × 36.47 mm patch at 2.4 GHz: with the edge mesh ON (the default) the
  principal-plane figure is **≈ −74 dB and FLAT in the mesh** (−75.0/−73.9/−73.5 dB at cells/λ
  10/20/40) — and **the grid of a perfectly symmetric rectangular patch is not mirror-symmetric about
  its own centre line at any density**, because each rim's graded fan is marched independently. With
  the edge mesh off the grid IS symmetric and the number becomes a *different* quantity — round-off
  over the O(N) sum, −105/−88/−78 dB, i.e. WORSE as N grows. **Two mechanisms, opposite signs in mesh
  density**, which is why the note says to refine and watch whether the number MOVES, not whether it
  falls. Directivity moves 0.015 dB across all of it, so nothing else on the screen warns anyone.
- Cubes: group `"farfield"`, `[freq, theta, phi, port]` each. **`AxialRatioDb` and
  `PolarizationSense` are always published** (rotation invariants, no reference angle needed); the
  Ludwig-3 pair is published only when one φ₀ applies to the whole set. Co/cross are **ABSOLUTE dB
  (re 1 V of the r-normalised pattern)**, never normalised to peak co-pol — a self-normalising cube
  hides its own level and means something different at every frequency; the caption states the
  "X dB below peak co-pol" figure so the headline number is not left as an exercise.

### 3.9 The finite ground plane (`PlanarGroundOutline`, `PlanarFiniteGround`, ANT-11)

- **The ground pour's OUTLINE is read and carried; the ground PLANE is still laterally infinite.**
  `PlanarProblem.GroundOutline` is a **DESCRIBED BOUNDARY** (R-fg-1) — nothing meshes it, stamps it or
  solves with it, and `RequiresGeneralKernel` deliberately does not read it, so adding one cannot move a
  matrix entry. Gated as bit-identity of the pattern and of every metric but front-to-back. It exists so
  a run can say **how big the plane is in wavelengths**, which is the number that decides whether the
  infinite assumption was a fair description of the board.
- **R-fg-2. It is the RETURN PLANE's own pour, not "artwork on any ground layer."** On a stackup with
  two designated planes exactly one is this run's return; measuring the other reports a size for a plane
  the fields never see, and it is the easy mistake because both are "the ground layer" in the
  technology. `PlanarExtractor` selects by band identity AFTER R-em-4 resolves the plane, and counts the
  two populations separately in its note.
- **R-fg-3. Three measures, each named, and none of them is called "the size"** — the bounding box
  (what a datasheet means), the equal-area diameter (shape-independent), and the **MARGIN**, how far the
  plane reaches beyond the analysed metal. The margin is the electrically meaningful one and on the
  measured board it is **0.060 λ₀ against a 0.406 λ₀ box — a factor of seven, in the optimistic
  direction.** It is a BOUNDING-BOX measure and says so; a negative value (metal overhanging the pour)
  is reported as negative, never clamped.
- **The note is on every run that has an outline, not only a far-field one**, because the analysis
  terminates on an infinite plane whatever was asked for. It quotes both ends of the sweep (a 1–20 GHz
  sweep spans 20× in every one of these numbers) and states the three one-directional ways the
  published numbers are optimistic. **There is deliberately no "big enough" verdict** — nothing measured
  yields a size threshold, and printing one would be a rule of thumb wearing a measurement's clothes.
- **The UTD EDGE-DIFFRACTION ESTIMATE WAS MEASURED AND REFUSED, and `PlanarFiniteGround.CanCorrect` is
  the one predicate a future phase flips.** R-fg-4: the estimate's input is the pattern AT GRAZING,
  which is identically zero (§3.6), so it would be zero at every ground size and would pass its own
  converge-to-the-infinite-limit self-test **vacuously**. **A VERTICAL current does not rescue it** (PCM-10
  R-pcm10-5): the pattern now carries it, and over any dielectric its grazing factor is zero too, because
  the same vanishing TM impedance terminates its line. Only a via in bare air over the plane would
  illuminate the rim, and the refusal says so.
- **R-fg-5. UTD IS EXACT FOR A HALF-PLANE — DO NOT WRITE A k·ρ VALIDITY REFUSAL FOR THE COEFFICIENT.**
  The Kouyoumjian-Pathak coefficient with its transition function reproduces Sommerfeld's exact solution
  to **1.6e-14 at every k·ρ from 0.2 to 120**, both polarizations
  (`PlanarFiniteGround.MeasuredUtdHalfPlaneAgreement`, gated by `UtdHalfPlaneMeasurementTests`). It is
  not an asymptotic approximation that degrades on a small ground plane; the brief that assumed
  otherwise was wrong. What DOES bound a finite plane is the illumination (a spatial-domain surface
  field, not a far-field one), the coefficient for a GROUNDED DIELECTRIC SLAB rim rather than a bare
  conductor, and multiple rim-to-rim diffraction — **none of them measured**, and `RESOLVED.md` §ANT-11
  §6 says what a taker owes.

### 3.5 Kernel B traps

**Polarization**
- **"Identically zero" is a statement about the ALGEBRA; only φ = φ₀ gets it in floating point.** π/2
  and π are not representable (`cos(π/2)` is 6.1e-17), so at φ = 90° and 180° the principal-plane
  cross-pol is a cancellation of two round-off-sized terms and lands near −358 dB rather than at the
  exact-zero sentinel. Assert a structural zero there, not an exact one.
- **The rotation identity |E_co|²+|E_cross|² = |E_θ|²+|E_φ|² cannot catch a sign error** — it is the
  one property a sign error preserves. It is worth gating (it says no level can move with φ₀) but the
  gate that pins the signs is the x̂-element's principal-plane zero **together with** its non-zero
  diagonal: the first half alone passes on a decomposition that returns zero everywhere or swaps co
  for cross.
- **`PlanarBoundaryCells.Conformal` vs `Staircase` is VACUOUS on Manhattan artwork** (R-cut-2 —
  bit-identical, 0 cut cells), and on artwork where it is not vacuous the far field REFUSES the cut
  cells. Any conformal-vs-staircase antenna measurement needs the cut-cell transform first; there is
  no fixture that gets round it.

**Antenna metrics**
- **The dominant current axis must be read at the PEAK direction, not at k = 0.** The k = 0 transform
  is the structure's total current moment, which CANCELS to round-off on anything electrically long
  (a 3 λ_g line), so the derived cut would come off noise. Measured: it produced the right plane only
  because the y moment was exactly zero by symmetry, and reported it back to front (180° instead of
  0°) — an axis is a LINE, so fold it toward the peak's azimuth.
- **A φ-grid tolerance must be half the FINEST step, not the coarsest.** A half-circle grid's 225°
  wrap-around gap is the symptom, not a step; counting it made such a grid look finely sampled and
  accepted a back azimuth 45° from where the cut needed one.
- **A barely bound mode keeps its energy in the AIR, so a lossy substrate does not make its pole
  lossy.** 1.6 mm FR-4 reads |Im k_ρ|/Re k_ρ = 1.2e-4 at tanδ = 0.02 and only 3.9e-3 at tanδ = 1;
  reaching the 0.05 residue ceiling takes a mode genuinely inside the dielectric (k_ρ/k₀ = 2.65 on
  8 mm εᵣ = 10).
- **The lossless power-balance residual is the MATRIX FILL's accuracy, not the metrics'.** It is
  ~1e-5 on the FR-4 starter, ~4e-4 to 6e-3 on 203 µm prepreg and ~1e-2 on 100 µm GaAs; it tracks how
  hard the DCIM fit is and does **not** move when the far-field quadrature is refined 10×.
- **The residue is taken in k_ρ, never in w = k_ρ².** V is a function of w, so in k_ρ it is even with
  poles at ±k_p and R_k = R_w/(2k_p) — a factor a substitution loses silently and a contour gets free.

**Far field**
- **Neither element factor may be written with a `1/cosθ` or a `Z^h = ωµ/k_z` in it.** The obvious
  spelling of each is infinite at θ = 90°, which the axis CONTAINS. Write `f_TM = 2V_i^e e^{jk_z0z}/η₀`
  and `f_TE = 2I_i^h e^{jk_z0z}`.
- **`LineResponse` forms `Z^h` on exactly one of its two paths** — it multiplies the SAME-region
  voltage and divides the CROSS-region current — so `f_TE` reads the CURRENT for a level on the
  stack's top surface and the VOLTAGE for a buried one. Not stylistic; the other choice is a NaN at
  grazing.
- **Observe strictly ABOVE the top interface.** The line current is discontinuous at a shunt source
  and `I_i(z′|z′)` is its two-sided average, not the up-going wave.
- **A relative tolerance at θ = 90° compares two spellings of nothing** (0 against 1e-34). Normalise
  a far-field comparison against the pattern's own PEAK.
- **Ask the far field's verdict at the LOWEST requested frequency**, not at the sweep's top: the
  spectral kernel's only frequency-dependent refusal is its electrical-thickness FLOOR.

**Green's function / DCIM**
- Implement `Γ^q` from the naive difference and every digit is gone by k_ρ = 1e-8·k₀ (0.82 abs
  error) — exactly where DCIM sampling starts.
- **Do not use `SpectralGreens.ProperRoot` on a contour.** It negates its own result whenever
  `Im(w) < 0`, so it flips sign on half of any circle about the origin. Tell: reflection coefficients
  perfect to 2e-16 while Γ^q's small-k_ρ limit is ~5% wrong.
- **Never write an interface coefficient as `(Z_b − Z_a)/(Z_b + Z_a)`** — 0/0 or ∞/∞ at k_z = 0. Use
  the cross-multiplied form; a zero denominator means identical media (reflection exactly 0), not an
  error. Tell: NaN at k_ρ = k₀ in the εᵣ = 1 reduction.
- **Assemble G̃_q from Γ^q, not from `V^e − V^h`, whenever both points are in the open top
  half-space** (the voltage route amplifies rounding by `|Z|/|V^e−V^h|`); the voltage route is for
  INTERIOR heights only.
- **`w = k_ρ²` is even in k_z0 and cannot serve `Dcim.BranchPointTaylor`**, which differentiates
  through k_z0 = 0. The two k_z0 signs are **different analytic functions** near |w| → 0 — extract
  `ReflectionTaylor` per branch.
- **`LayeredSpectralGreens.ScalarKernel`'s top-half-space fast path assumes an AIR top**; a non-air
  top must fall through to the voltage route (was 4.4× wrong).
- Start the pole search with Newton and it converges onto the neighbouring mode — the fit then holds
  two copies of one pole. Tell: mode count disagrees with the cutoff conditions.
- **Do not reuse the one-layer residue-contour radius** in the general case; a contour enclosing a
  neighbouring pole returns a smooth, plausible, wrong far field. General radius is
  `0.05 · min` over every region's `|k_i² − w_p|` **and** every other pole.
- **`DcimModel.FitResidual` does not predict spatial error** (GaAs's best spectral residual has an
  8e-2 far-field error). Only the oracle answers that.
- Deform the Sommerfeld contour off the real axis and J₀ grows like `e^{|Im z|}` — 0.2k₀ at ρ = 10λ
  turns an O(1) answer into a difference of 3e5-sized terms.
- `StaticGreens` with a **real** εᵣ sits a frequency-independent 1.1e-6 off, which reads exactly like
  a convergence floor. The image constant K must be complex.
- A numerical ∂_z step must be bounded by the distance to the nearest interface and by
  `1/max(k_ρ, k_max)`, **never by the thinnest layer**.

**Fill / mesh**
- `double.LogP1` is **not** a true log1p — use `RectangleIntegrals.Log1P`. Tell: ~1e-9 error in the
  log first moment on a high-aspect-ratio cell.
- A raw corner-summed antiderivative divides by zero when the observation point lands on a
  gridline — routine on Manhattan artwork.
- **Cross-level entries have no 1/ρ but still carry logarithms** (surface wave, plus the mixed
  kernel's 1/k_ρ² tail when Σ_b = 0). "Different levels ⇒ smooth ⇒ plain quadrature" pushes a log
  through Gauss-Legendre.
- **The MIXED kernel is not symmetric in its heights, so its cache key must not sort them** (PCM-10 R-pcm10-5).
  `PlanarKernelSet.Key` sorted (Lo, Hi) for every kernel, and `ViaZIntegral.AveragedMixedDerivative` asks for
  G_A^zu(z_via, z_level) with the via BELOW its level — so every via on a dielectric (grid via block, `ViaBand`, the walls'
  `WallBandHalf`) read the kernel with the via as SOURCE. Nothing looked wrong: Z stays symmetric by construction, the
  εᵣ = 1 reduction makes the mixed kernel zero, and the fit tests called `FitAtHeights(high, low)` directly. It showed only
  as a probe-fed patch's lossless balance of 2.4e-2 (9.3e-5 fixed), a planar loop 8 % below the 3D reference, and a
  probe-fed input impedance 8–23 % off. Observer first: `Model(MixedVectorPotential, z_obs, z_src)`; the fit's Hi is its
  observer. Gate: `Pcm10VerticalFarFieldTests.TheMixedKernel_TakesTheViaAsObserver`.
- **The mixed fit is not to be read near the axis** (PCM-10 R-pcm10-5). Its images cannot follow the surface-wave poles'
  small-ρ tail, so the fit spawns µm-deep images and its radial derivative is 10–2,000× off at ρ ≤ 0.03 d (d = the
  node's height from the level) while the true one is smooth. `AveragedMixedDerivative` continues each node below
  `NearAxisAnchor`·d (0.6) in the shape a·ρ/(R(R + d)) + b·ρ matched to the fit there (≤ 6e-3 of the direct integral).
  Nothing showed it until a wall's touching pairs integrated to ρ = 0. Gate:
  `Pcm10VerticalFarFieldTests.TheMixedDerivative_NearTheAxis_IsTheDirectIntegral`.
- **The mixed fit's log pair is subtracted in k_z, never in k_ρ** (PCM-10). A via and a level in the SAME region (a level
  on an interface belongs to the region above it, so every interior via's lower level, and any level inside the via's
  region) take the log-form asymptote. Taken as C(e^{−k_ρp} − e^{−k_ρq})/(2jk_ρ²) it is a function of √w, 0/0 at the
  first sample of every DCIM path and ~1/k_ρ around it: every candidate's residual was NaN and the model kept no images
  (47–77 % off the direct integral). `Dcim.FitAtHeights` subtracts C(e^{−jk_z p} − e^{−jk_z q})/(2j(w − k_m²)), entire in
  k_z; the model adds back its spatial form, the static log the fill extracts plus a bounded dynamic part
  (`DcimModel.MixedDynamicPart`). Gates: `Pcm10VerticalFarFieldTests.TheMixedFit_WithTheLevelInTheViasRegion_IsTheDirectIntegral`
  and `AnInteriorPostsEntries_AreItsRadiatedAndSurfaceWavePower`.
- **`PlanarKernelSet.For()` must share the fit cache**; a copied cache refits every pairing *per
  mesh* and no answer anywhere looks wrong.
- **`FillMultiLevel` must look cores up through `DirPos`**; re-integrating `PairCores` per entry is
  invisible on one mesh and crippling once single-level standards exist.
- **A SOLID via footprint must contribute hard gridlines** (walls excepted, PCM-7) or the via vanishes with zero vertical unknowns
  and no error; and it must **not** get rim grading (2,448 unknowns vs 424 on the same fixture).
- **`ViaZNodes = 0`** yields an empty quadrature set ⇒ ẑẑ block zero ⇒ vias stop conducting, with
  complete, smooth, wrong s-parameters. Caught only by `PlanarFillSettings.Validate()`.
- **A ground attachment's lower index is −1** (`PlanarVia.GroundTerminal`): any
  `problem.LevelZ(via.LowerLayerIndex)` throws — take `InterfaceZ[0]`. Engine-side tests use
  hand-built problems that never reach `PlanarKernel.CanSolve`.
- **L9c's D5 (`∫∇·f dS = 0`) does NOT hold for a ground attachment** — `NetCharge` is exactly −1,
  balanced by the image. Adding a compensating pulse double-counts the image.
- **Tabulate the REMAINDER, not the kernel.** `_full` still diverges as 1/ρ (and ln ρ from poles)
  after static asymptotes; subtract `Extracted` first and hand back `table + Extracted`. Tell: worst
  error at self and touching cell pairs.
- **"Where did the floor bind" is a question about the OUTCOME, not the request** (ANT-3,
  2026-09-10). The sheet field's report counted samples whose WIDTH TERM came out finer than the λ
  cap — which includes every sample the per-axis floor then raised straight back to the λ cap, i.e.
  most of a rim on wide metal. It read **73% of a 20 x 30 mm plate whose x pitch was λ_g/20 exactly**.
  Any note about a floor, a cap or a clamp must be computed from the value that survived, never from
  the value that was asked for.
- **A per-point width estimate must take the direction of the LONGEST local chord, never the
  shortest** — *and this does not become safe when the intent stops having a direction* (ANT-3). The
  sheet mode has no "across", so taking the shortest chord as the local width looks natural there;
  it is the same estimator with the same failure, and it is reused unchanged for that reason. The shortest chord through a point IS the local width in the middle of a strip and is
  garbage anywhere near a rim: a scan line nearly tangent to an edge cuts a chord one sampling step
  long. Taking it as the transverse direction collapsed the "width" to ~1 µm and meshed a plain
  10 mm line at **2.27 million cells** — a setting turned on to make the mesh smaller made it
  11,000× bigger. Take the longest chord as the ALONG direction and the chord across it as the
  width, and floor every resulting pitch at the one the per-axis rule would have used, so a sampled
  estimate can never drive the mesh finer than a direct measurement of the polygons.
- **A cell-count FLOOR computed from a varying field is wrong at every value you can choose, and it
  works by throwing the field away.** `PartitionGraded`'s `minCells` guarantees the cap by DISCARDING
  the marched partition for a uniform one. Against a field, the finest value in the interval
  re-subdivides the whole of it at the narrowest neck (65 cells where the field asked for 20 — the
  exact mesh the setting existed to avoid) and the field's own integral over-counts. The enforcement
  pass already guarantees the cap cell by cell against the field's value at that cell, so on the
  field path the floor is redundant, not merely awkward. This single line was worth 1.6× on the
  owner's own file.
- **A marching mesher's step must be consistent with the field at the STEP'S OWN far end, and a
  look-ahead clamped to an interval boundary is not that** (M0, 2026-09-09). The clamp reads the
  field at a point the step does not reach, and where that boundary is itself an attractor it reads
  the field's global minimum `c₀` — so the fan stops grading and crawls. **Invisible in every
  observable a mesher publishes**: the tiling is exact, the cells are valid, the solve is smooth. It
  surfaces only as a cell count that will not fall when the pitch is coarsened, and it was blamed on
  the edge fan twice before it was measured. **If a mesh knob ever "does nothing" or "does the
  opposite", print the STEPS along one axis before believing any story about fans trading against
  bulk.** `RESOLVED.md` §M0.
- **Total N and minimum cell both lie about rim response.** Every shipping PCell responds to
  `EdgeCells` in N and its min cell collapses ~8×, from axis-parallel END-CAP fans. The honest
  quantity is transverse spacing at the rim point farthest from any axis-parallel edge.
- `RooftopSupport.Tiles`' direction looks free (unit weight) but is the divergence pulse's own
  domain; strips across the wrong axis span a gap in the metal.
- `MergedSliverCount` counts **absorptions, not hosts** — 32 merges into 28 hosts; the counts should
  not match.
- **`c₀` IS ZERO WITH THE EDGE MESH OFF, AND `max(c₀, 0.03·w)` IS NOT** (ANT-2, 2026-09-10). The
  per-edge branch computes `0.03·w` even at `c₀ = 0`, which was harmless only while the "is anything
  graded at all" gate read one global growth rate (negative there). A **per-attractor** rate makes
  that gate read the attractors, so **an edge mesh the user had switched OFF came back on** — 40,952
  unknowns against 11,754 with it ON, i.e. not merely wrong but the wrong way round. Any change that
  moves a decision from a single scalar onto the attractor list must re-ask which of that list's
  fields are still meaningful when the control is off.
- **Naming a remedy in a refusal or a note without asking whether it BINDS** (owner report,
  2026-08-14). **Broken a third time, and by the transmission-line mesh itself** (ANT-2, 2026-09-10):
  the refusal told a user in capitals that "LOWERING CELLS PER WAVELENGTH OR MESH FREQUENCY WILL NOT
  REDUCE THIS COUNT" while the pitch FIELD it had just built spanned 78 µm to 3.485 mm, and lowering
  cells/λ was what took the same board from 23,416 unknowns to 1,909. The sentence is true of the
  per-axis rule and false of the field, so it must branch on **which pitch rule produced the mesh**
  and never on the settings. Same fix in all three places that carry it — `BuildRefusal`, the
  `capBinds` note, and the pre-grid `MaxGridCells` refusal. `hx`/`hy` are `Math.Min(hWave, narrow/MinCellsAcrossConductor)`, and on any part with a
  wide-to-narrow width ratio the second term wins by orders of magnitude — so "lower Cells per
  wavelength" and "lower Mesh frequency" change **nothing**, and a user who follows them halves a knob,
  sees the identical unknown count, and stops. Measured on a 6.9 → 100 Ω Klopfenstein taper: **7,749
  unknowns at 5, 10 and 20 cells/λ alike**, and at f_mesh of 500 MHz and 5 GHz alike. `BuildRefusal`
  now asks `waveBinds` and offers only remedies that act on the binding quantity, saying outright when
  the frequency knobs do not. **The same defect was live in a NOTE**: the below-sweep-top mesh-frequency
  note computes its effective cells/λ from the CAP, so where the cap does not bind it stated
  "the cells are λ_g/1" about cells that were λ_g/1120, and recommended the two inert knobs. Both are
  gated by `tests/Ui.Tests/Em/EmCeilingRefusalTests.cs`.
- **Building a diagnostic and then throwing it away.** R17's refusal left `PlanarKernel.Solve` as a
  bare `InvalidOperationException`, so `PlanarMeshReport.Notes` — the narrowest conductor and how many
  cells it got, whether the edge mesh acted on anything, R-msh-8a's note — were assembled and dropped,
  and the caller reported the whole thing as an *engine error*. It is a **refusal** and it now carries
  its report (`PlanarMeshRefusedException`).

**Ports / solve**
- **Treating "the feed is not uniform at the plane" as an accuracy note.** It is not: D6's diagonal is
  `(S_meas,ii − a₁₁)/a₂₁²`, a cancellation of two numbers within 1e-4 of unity divided by ~1e-4, so a
  **0.1% error in the error box is a 10× error in the answer**. Measured on the owner's 2000 mil
  50 → 12 Ω MKlopf on 0.508 mm RO4350B: `|S₁₁| = 1.0000`, `|S₂₁| = 0.0008`, σ_max = 1.06 — a
  non-passive open circuit. R-fed-1 exists because of this, and R-prt-15 exists because it shipped.
- **A small taper on a coarse mesh does NOT reproduce it, so do not size a gate that way.** The
  amplification is set by a₂₁, and a₂₁ is set by the OUTERMOST CELL: with `EdgeMesh` off that cell is
  a bulk cell and 1/a₂₁² is a few hundred; with edge grading on (the default) it is 3% of the width
  and 1/a₂₁² reaches 1e4. Several 12–20 mm tapers at 1–5 GHz measured σ_max ≈ 0.99 either way.
- **A CUT CELL IS NOT ITS RECTANGLE, and two things downstream were reading the rectangle** (PCAL5,
  2026-09-12). `PlanarCell.XMin…YMax` is the GRID rectangle and its own doc says it BOUNDS a cut
  cell's metal rather than equalling it. (a) `MeasureFeedClearance` measured every cell by it, so at a
  shallow oblique rim the overhang put a neighbour at **exactly 0 µm** and refused the run — same
  file, `Conformal` says "0 substrate heights", `Staircase` says "clear". It reads `Region` now, and
  since `Region` is null on every Manhattan cell a staircased mesh is bit-identical. (b) Nothing asked
  whether the meshed structure still CONDUCTS where the artwork does: a rooftop exists only where both
  cells' share of their common edge is swept by metal, so a coarse oblique rim can decline every
  rooftop across a conductor and **every observable stays healthy — well-formed matrix, converged
  solve, smooth answer, PASSIVE at every frequency**, and what is published is an OPEN CIRCUIT.
  `PlanarConductors.FindSeveredConductors` asks whether two ports on ONE drawn polygon can reach each
  other through the basis graph, and `PlanarSolve` REFUSES before filling. **Asked of the ports and
  the artwork, never of the basis graph alone** — a conformal taper's undriven slivers are separate
  one-cell "conductors" on every run and a whole-graph test would fire on all of them. **A STAIRCASED
  mitre severs too on a coarse enough mesh**, so this is a coarse-rim defect that conformal cells
  reach sooner, not a conformal-cells defect. The refusal names the EDGE MESH (measured to restore
  conduction under either boundary model) and says outright that **Cells per wavelength is NOT a
  remedy** — the mesh is bit-identical at cells/λ 5, 10, 20 and 40 and severed at all four.
- **`CheckFeedClearance` had no upper bound on `along`** (fixed 2026-08-12) — it computed the distance
  along the feed and then only used it to skip cells BEHIND the port, so `nearest` was the smallest
  lateral gap anywhere on the board. It fired on every part ever wider than its port, could not be
  cleared by any amount of feed, and was therefore the one warning nobody read. It is what R-fed-1
  **cannot** fix: a lead lengthens a feed, it cannot move a neighbour sideways.
- Excite and read back with the **same `B`**; a side-dependent sign gives a hard π in S₂₁, invisible
  in a magnitude plot.
- **Do not negate γ on `Re γ < 0`** — it flips β too, and α's extracted sign is noise. **β selects
  the branch**; Re is a tiebreak only when there is no prediction. `a₂₂`'s sign comes from the
  redundant M₁₁ equation; `a₂₁`'s cancels only for **identical** ports.
- A calibration standard must be built from the DUT's own port resolution (`BuildLine`), never
  re-meshed; reusing a plain-line calibration on a stepped DUT moved the answer 1.8e-1.
- **PCAL4 — TWO PORTS ON CONDUCTORS COUPLED AT ONE REFERENCE PLANE ARE ONE CALIBRATION GROUP**
  (`PlanarPorts.TryFormCalibrationGroup`, `PlanarCalibration.BuildGroupLine`,
  `ModalLineCalibration`, `PlanarModalMedium`, `LineDeembed.ApplyBlocks`/`ModalToTerminal`).
  N coupled conductors support N modes there, so the GROUP is the unit of calibration: one
  N-conductor 2N-port standard built from the DUT's own gridlines, one MODAL error box of N×N blocks,
  one γ and one Z_c per mode. **The scalar path is untouched and a run with no group is byte-identical**
  — `LineDeembed.Apply` still ships, `ApplyBlocks` is a separate method, and the grouping is
  attempted only on a DRIVEN breach, which since PCAL2 is a refusal.
  - **It rests on `Y = F X⁻¹ F`**, the two error boxes of a standard being exact mirror images (D4).
    That is what makes it a closed form instead of multiline TRL's optimisation: no reflect standard.
  - **D5' is the palindromic reduction** — det M = 1 makes the characteristic polynomial palindromic,
    so s = μ + 1/μ takes degree 2N to degree N, and at N = 1 it IS `cosh(γΔℓ) = ½tr(M)`. **The reduced
    polynomial's constant term is c_N, NOT c_N·q₀** — the factor of two is invisible in every other
    property the polynomial has.
  - **THE PRE-PEEL IS NOT AN OPTIMISATION.** Forming T divides by S_RL and a series delta gap has
    a₂₁ ∝ ω, so M = T₂T₁⁻¹ cancels |S_RL|^{−2N}: 1e8 at N = 1 (survivable, D5's own low-frequency
    amplification) and **1e16 at N = 2**. A crude per-conductor SCALAR box peeled off both standards
    first is a SIMILARITY, so γ is untouched and the true box is X̂·X̃; without it every residual reads
    ~1 at the bottom of the band and the answer is non-passive at 4 of 7 points. `RESOLVED.md` §PCAL4 §2.
  - **The modal gauge is `Ti = (Tvᵀ)⁻¹`, which is NOT R-gen-3a's REPORTING convention** (exactly 2×
    for a symmetric pair). Only the strict biorthogonal one makes the modal-to-terminal wave map
    complex-orthogonal, which is what makes `B² = (A12⁰)⁻¹(A21⁰)ᵀ` come out diagonal; only R-gen-3a's
    reads in the ohms kernel A and a coupled-line designer mean. `PlanarModalMedium.ReportedZcScale`
    carries e_m and the notes print `Z_c,m·e_m`. Publishing the gauge's own value is R-gen-3a's trap
    from the other side.
  - **One sign per mode is left, and no bilinear condition can remove it** — reciprocity, A22's
    symmetry and the de-embedded line are all quadratic in the gauge. It is decided by correlating
    A21ˢ's rows with Tv's columns and the margin is reported (0.95-0.995 measured).
  - **DEGENERATE MODES ARE A REFUSAL, ASKED AT SETUP** from the ELECTROSTATICS
    (`QuasiStaticModeSeparationDegrees`), falling through to PCAL2's own refusal.
    `ModeSeparationFloorDegrees` = 0.5°. Three EQUAL-width conductors at 246 µm measure 0.369° and
    refuse; at 254/432/660 µm the same geometry measures 0.61° and runs.
  - **Also declined by name**: a neighbour whose port is at another station (one standard is cut at
    ONE plane), a group mixing driven and undriven conductors (two electrostatic rules), a
    non-uniform conductor, a coplanar or cut port, and `MaxCalibrationGroupSize` = 3. **A decline
    now travels WITH the refusal** — a refusal discards the run's notes, which silently lost PCAL3's
    declines too.
  - **PCAL5 (2026-09-12) — A GROWN FEED LEAD IS NO LONGER A DECLINE; IT IS PEELED MODALLY.** The old
    rule ("a lead is one propagation constant and a group's region has one per mode") was right about
    the algebra and wrong about the geometry: a group's members share a plane, so `PlanarFeedExtension`
    grows them all a lead, and those leads are collinear, EQUAL and side by side at the group's own
    separation — together a uniform N-conductor section of the very cross-section the standard
    reproduces. `Peel` already ran in the modal basis (on `ApplyBlocks`' output, before
    `ModalToTerminal`); the one missing line was `gam[slot[k]] = gc.Box.Gamma[k]`. **What replaces the
    decline is `PlanarFeedExtension.CommonPeelLength`: every member must peel the SAME length**, since
    a mode runs on all the group's conductors at once. **No PCAL1-4 fixture could reach any of this —
    every one is a straight line with its ports at the drawn ends, so not one ever grows a lead**;
    `testdata/portcal/pad-coupled-pair` is the shape that does, and a port landing on a PAD is what a
    real board is made of. `RESOLVED.md` §PCAL5.
  - **Cost: no more MESH than PCAL3's widened profile** — same metal, same 9.14× the DUT's unknowns
    on the series' fixture, ~8 % more wall clock for twice the ports. What it adds is N excitations
    on a mesh already being solved and a SECOND electrostatic medium ([L] = μ₀ε₀[C₀]⁻¹).
  - **Members of one group share ONE standard** (`SameCrossSection`'s own early return); without it
    an asymmetric pair builds the identical 2N-port mesh once per port. The two ENDS still do not.
- **`PlanarPortCalibrator` is stateful and must be stepped in increasing frequency order** (the
  driver sorts). Under adaptive insertion, cache raw matrices per frequency and **replay** — predicting
  βΔℓ from the pre-solve ε_eff runs 15–20% low and coin-flips the 2π branch.
- On FR-4 above ~5 GHz the lever is the **remainder quadrature**, not the extraction order (orders 0
  and 2 agree to 1e-4 while both are 5% out).
- **The two ports of a plain microstrip do not share a calibration** on the shipping mesh (end
  grading is not exactly mirror-symmetric), doubling the standards.
- **Do not test the current-density map as `Σ J·w == I_port`** — an outermost cell correctly carries
  HALF its neighbour's current; the identity is against the mean of the two adjacent EDGE currents.
- Port level inference is one candidate or a refusal; picking the lowest silently drives a different
  conductor with the same footprint.
- `PlanarCurrentDensity.Compute` must switch **explicitly** on direction — an `if (X) … else …`
  counts a vertical basis as Y. An attachment names one cell twice and must not be counted twice.

---

## 4. User-facing controls and defaults

| Setting | Default | Notes |
|---|---|---|
| `PlanarMeshSettings.CellsPerWavelength` | 20 | with mesh frequency, only the **product** matters |
| `PlanarMeshSettings.MinCellsAcrossConductor` | 4 | sets transverse pitch; **does not respond to λ**. Since EFAN it caps the edge cell too (below), so it acts on an edge-meshed mesh rather than 13× less. |
| **`PlanarMeshSettings.CurrentModel`** | **`None` = the per-axis rule** | The seventh control and, since ANT-3, the ninth too, because the same question has a second answer. It asks **what this metal IS**, not what the mesher should do about it, and the panel's labels say so. At `None` the pitch is the SAME `min` in both axes and both λ controls are INERT wherever the metal is narrower than a λ cell — owner report, 2026-09-09, three times. **`TransmissionLine`**: the two become ORTHOGONAL — λ_g/CellsPerWavelength ALONG the current with no narrowness floor, `narrowest/MinCellsAcrossConductor` ACROSS it — with the direction a per-point field measured from the metal's own longest local chord, so **a bend is followed rather than averaged**; the ports only CHECK it (two ports of an L-bend both say 45°, which is the direction of neither arm), and it **DECLINES** where the metal states no usable direction. **`Sheet`** (ANT-3, 2026-09-10): the case that decline is right about and the direction question is meaningless for — a patch's current varies on the scale of a wavelength in BOTH axes. λ_g/CellsPerWavelength in both, floored locally by the metal's own width only where the metal is genuinely narrower; **it never declines**, and the aspect cap cannot bind (1:1 by construction). **Both may only COARSEN the PITCH** — every value is floored at the per-axis rule's own — but the cell COUNT can still rise a few per cent on rim-dominated artwork, because a coarser bulk gives the graded edge fan further to climb (measured on an 8-segment taper: 702 per-axis / 810 Sheet / 824 TransmissionLine, and **679 for all three with the edge mesh off**); the mesher says so. **One enum, not two booleans** — the intents are mutually exclusive. In the `.cem` the legacy `TransmissionLineMesh: true` is **read and never written**, and a file carrying BOTH keys and disagreeing is a **REFUSAL naming both** rather than a precedence rule. `RESOLVED.md` §M2, §ANT-3. |
| `PlanarMeshSettings.EdgeCells` | — | reference length = **the metal at each edge** (`PlanarEdgeReference.LocalConductorWidth`, default since 2026-09-09; was the narrowest conductor anywhere). May only coarsen — every per-edge `c₀` is floored at the global one — so the cell count is bounded above by the old rule's, structurally. **EFAN caps it as well: never finer than `MinCellsAcross × MaxEdgeRefinement` (10) under the pitch that control asks for** — measured against kernel A, flat above ~8.5 and WORSE above ~34 (the port cell sets `a₂₁`). `RESOLVED.md` §M4, §EFAN. |
| **`PlanarMeshSettings.PlanarBoundaryCells`** | **ENGINE default `Staircase`; PRODUCT default `Band` (PCM-9, `EmSetupModel.DefaultPlanarMesh`)** | the fourth control. The engine stays on Staircase so every accuracy figure in `HISTORY.md` stays reproducible; a `.cem` omits the key at Band and writes `Staircase`/`Conformal` explicitly. **`Band`** (PCM-4) is built by `SurfaceMesher` since PCM-5 (§3.2) and is listed first in the panel. Since PCM-6b a run on it SOLVES on any stack, any number of levels, with vias, dense or accelerated (§3.3, §8); `circuitrf em --mesh BoundaryCells=Band` sets it for one run without editing the `.cem`. Its mesh step is fast on drawn boards since PCM-5b (§3.2). |
| **`PlanarMeshSettings.DetailFloorDivisor`** | **200 — i.e. λ_g/200, and it is ON by default** | ANT-2's eighth control. **Metal narrower than λ_g ÷ this does not set the cell pitch, and an edge shorter than it raises no graded fan** — the hard gridlines stay, so the feature is still meshed exactly and R-msh-1 is untouched; what changes is only what the geometry is allowed to ASK for. It exists because an imported board's narrowest metal is routinely a connector via land or an aperture-rounded corner: on the measured patch board that was 310 µm (λ_g/265, ~9 mm from anything electrically interesting) and deleting only those features was worth **14×** the unknown count. **λ-relative, never absolute** — an absolute µm figure is a different decision at 1.7 GHz and 40 GHz — taken at the same λ_g the cell-size cap uses; with no sweep frequency there is no floor at all. **It may only COARSEN**, so the cell count is bounded above by the floor-off count structurally. **It SURVIVES `Auto`** (Auto chooses a resolution; which geometry is electrically real is not one) and it is hashed by `EmSnpProvenance.MeshHash` **unconditionally**, breaking the omit-at-default rule on purpose — this is the first control whose default is not the pre-existing behaviour, so a `.snp` stamped before it describes a mesh built with no floor. **200 is measured**: de-embedded |S₁₁| at the patch's resonance moves 1.7e-3 across the whole off → λ_g/100 ladder, inside the kernel's own de-embedding residual, while λ_g/500 produces a mesh identical to the floor being off on the board it was written for. `RESOLVED.md` §ANT-2. |
| **`PlanarMeshSettings.MeshFrequencyHz`** | **`null` = the sweep's top** | bit-identical to prior behaviour. No refusal — the measurement supports a note, not a floor. |
| **`PlanarSolveSettings.MaxDegreeOfParallelism`** | **`null` = automatic** | M1. ONE number for both levels of parallelism; enters **no** provenance hash (R-emp-7) because it can change no answer (R-emp-8). `1` means strictly in order. |
| `PlanarSolveSettings.Adaptive` | `null` (off) | OFF is bit-identical |
| **`PlanarAdaptiveSettings.Search`** | **`null` = OFF** | ANT-9. `EmSetup.ResonanceSearch`, persisted in the `.cem` (nullable, omitted at its default), reachable from the EM panel under the adaptive checkbox. **The only setting in circuitRF that lets a sweep publish a frequency the user did not ask for** — capped (`MaxAddedPoints` 24), every added point flagged on its own `PlanarFrequencyPoint.AddedBySearch` and listed in `PlanarSolveResult.AddedFrequencies`, f₀/Q/BW in `PlanarSolveResult.Resonances` and in the `.npy` diagnostics group on a `resonance` axis. **Nested inside `Adaptive` rather than beside it** because it seeds from the interpolant refinement builds; `ResonanceSearch && !AdaptiveSampling` is a WARNING naming the remedy, never a silent no-op. |
| `PlanarSolveSettings.CurrentDensityPortNumber` / `…FrequencyHz` | null | captured during the existing sweep, no second factorisation |
| `PlanarFillSettings.DirectVerticalKernel` | `false` | ẑẑ from `SommerfeldIntegral.EvaluateInterior`; skips the ρ/λ refusal and says so |
| **`PlanarCalibrationSettings.IncludeDrivenGroups`** | **`true`** | PCAL4. Whether ports whose feeds are mutually within `DrivenNeighbourClearanceHeights` are calibrated TOGETHER as one group with one modal error box, rather than refusing the run. **No `.cem` field**, exactly like `IncludePassiveNeighbours` — off is how the pre-PCAL4 answer is reproduced for comparison, and is what PCAL2's own engine-side refusal gates now pass. It changes nothing on a feed that is already clear. |
| **`PlanarCalibrationSettings.MaxCalibrationGroupSize`** | **3** | A COST gate, not an algebraic one: the algebra is written for any N, but N conductors make the standard a 2N-port carrying all of them at every separation and every frequency, and the modes have to stay separable on top of that. Covers the coupled pair and the three-conductor case; a wider group is refused by name. |
| **`PlanarCalibrationSettings.ModeSeparationFloorDegrees`** | **0.5** | How far apart two of a group's modes must be in electrical length over the separation a frequency reads, before the cascade eigenproblem can tell them apart. Below it the null space of (M − μI) is a plane and the modal basis is decided by round-off, so the run REFUSES rather than publishing something smooth and wrong. Asked at SETUP from the electrostatics, and again on the MEASURED separation per point. |
| **`PlanarFillSettings.Aim`** | **`null` = OFF, but REACHABLE from the panel since 2026-08-14** | `EmSetup.AcceleratedSolve`, persisted in the `.cem`. **It MOVES the ceiling** (`brief-em-aim-ceiling.md`, 2026-08-14) — see `SurfaceMesher.AcceleratedUnknownCeiling` below — on a single-level mesh. **Since P12 a multi-level/via mesh is no longer refused** (`PlanarBorderedAimOperator`) — but the WIDER CEILING is still not applied to one, and **that question is now asked in exactly one place — `SurfaceMesher.UsesAcceleratedCeiling(aimOn, multiLevel)`**, because the pre-solve mesh verdict and `PlanarSolveContext` had been answering it DIFFERENTLY (the report judged a via mesh at 12,000 and the run then refused it at 5,000, quoting the dense ceiling). P12 measured the ladder that would move it (healthy to N = 15,192, past the 12,000) and left the behaviour alone: **owner's decision**, and it is now `=> aimOn;` in one function. See `RESOLVED.md` §P12 for why it was not taken (the border's TIME is set by N_z, not by N). The refusal names turning it on as the first remedy whenever doing so would let the mesh run. |
| **`PlanarFillSettings.EdgePortReturn`** | **`SeriesGap` in the engine; `Ground` in the product** (`EmSetup.EdgePortReturn`, `.cem` `EdgePortReturn`, omitted at `Ground`) | LFE. Which terminal an edge port's source returns through. `Ground` is the true edge port and removes the series gap's 1/f de-embedding wall; it is an exact Woodbury update at excitation, so no fill, core or factorisation changes. A FILL setting so the DUT and every standard share it (D4). `RESOLVED.md` §LFE. |
| **`PlanarFillSettings.PerfectConductor`** | **`false` = the metal is a REAL conductor (CL3)** | The PEC oracle, and the only way back to a perfect conductor. `PlanarSolve.Run` builds `ConductorLoss` from the problem's own σ and t unless this is set — **the one place the default lives**, because σ and t are on the `PlanarProblem` and no mesh or fill setting has one. A SECOND flag rather than "leave `ConductorLoss` null", because null now means "not yet resolved" rather than PEC; those were the same state until CL3 and are not afterwards. Kept permanently for the reason `UseSymmetricFactorization = false` is — every CL1/CL2/CL3 accuracy figure is a comparison against it. No `.cem` key, no UI control (series overview §5); a metal DECLARED perfect on the stackup reaches the same matrix bit for bit (`PlanarConductorLoss.IsPerfectOn`). |
| **`PlanarFillSettings.UseSymmetricFactorization`** | **`true` = P7's in-place complex-symmetric LDLᵀ** | Z is complex-symmetric bit for bit, so the dense solve is an `SymmetricFactorization`, not an LU: half the arithmetic, parallel over the trailing update under the SAME one cap the fill spends, and written INTO the matrix — `PlanarSystem.Lower` (and `Matrix`) throws after `Factor()`. **Since CAP-2 the matrix is its LOWER TRIANGLE in block-column panels (`BlockLowerMatrix`, 64 columns, ~8·N² bytes), filled directly with no mirror; `PlanarSystem.Matrix` is now an expensive `ToDense()` expansion for small-N readers.** Bit-identical factors, ~30 % faster factor. `false` restores NumFlat's general LU, kept reachable as the oracle exactly as `UseRadialTable = false` is. **Unpivoted, which is standard for MoM matrices and is not a theorem** — the gate is a residual, and `SymmetricFactorization.GrowthFactor` / `SmallestPivotRatio` are computed on every factorisation at no cost. |
| **`PlanarFillSettings.TrackFactorizationResidual`** | **`false`** | Keeps a copy of Z so every solve reports `‖Zx − b‖/‖b‖` on `PlanarSystem.LastResidual`. That copy is a whole second triangle (CAP-2) — the memory P7 removed — so it is a diagnostic, never a default. |
| `PlanarFillDiagnostics` / `ConformalDiagnostics` | `null` | instruments; fill is bit-identical with them attached |
| `SurfaceMesher.PlanarRimGrading` | `None` | a **measurement seam, not a user control** — do not promote it |
| `DefaultSliverAreaFraction` | 0.05 | conservative, on a plateau (0.005…0.05 identical at cells/λ = 130); **no conditioning cliff was located** |
| `PlanarLevels.MaxElectricalLength` | **0.30** | bounds the **BASIS** (one z-rooftop per gap ⇒ uniform current), not the quadrature |
| `SurfaceMesher.UnknownCeiling` | **10,000 — the FALLBACK only** (CAP-1, 2026-10-31) | R17's per-mesh N ceiling for the DENSE path when the run is handed NO memory limit: every engine-direct caller and every engine test, so they stay machine-independent. **A run through `EmRunService` (GUI, `circuitrf em`, MCP) is sized on the machine instead**: `PlanarMemoryCheck.WithMachineCeiling` hands down the Settings ▸ Solvers limit, else physical memory, in `PlanarMeshSettings.MemoryLimitBytes` (+ `MemoryLimitSource`, wording only), and the ceiling is `SurfaceMesher.CeilingFor` — the largest N whose `PlanarSystem.ResidentBytes` fits, judged on the mesh's own COUNTED cores (`PlanarCoreFootprint.Count`). **40,607 unknowns at 16e9 bytes** (42,079 on a 17.2 GB machine; 35,163 at 12e9). **That limit is ADVISORY**: past it the mesh WARNS (`PlanarMeshReport.PastMachineLimit`), the run asks (Simulate Anyway / `--force`), and every guard below the mesher lets a limited run through. **An EM setup carries no memory limit of its own** — the `.cem` `MemoryLimitGb` key is read and ignored, never written. A de-embedded run is judged WITH its calibration standards, which are solved beside the structure (`PlanarRunMemory`). Past 10,000 the budget states the estimated factor time per point (`SurfaceMesher.EstimatedFactorTime`, 24.5 s at N = 11,201, ∝ N³). `RESOLVED.md` §CAP-1, §CAP-3. |
| **`SurfaceMesher.AcceleratedUnknownCeiling`** | **12,000 — the floor; a machine limit raises it** | R17's ceiling for the ACCELERATED solve, single-level meshes only (`brief-em-aim-ceiling.md`, 2026-08-14). **With a memory limit handed down (CAP-1 follow-up, owner decision) it is `max(the dense memory count, 12,000)`** — the accelerator holds far less than the dense matrix that count is sized on — and past it is a warning and a question, as on the dense path. **Still single-level only after P12, on purpose: the multi-level REFUSAL went, this CEILING did not. Who gets it is `SurfaceMesher.UsesAcceleratedCeiling`, ONE function read by the mesh verdict, `PlanarSolveContext` and the EM panel alike — they disagreed before P12 — and widening it is the owner's call (`RESOLVED.md` §P12)** — see §8's own AIM paragraph and `HISTORY.md` §12's closing subsection for the measurement. **Since P11 the calibration standards' static capacitance solve is accelerated too** (`PlanarStaticAim`), so a de-embedded run's standards are judged against this same ceiling — that was the last always-dense step, and until 2026-08-29 it could refuse a wide-port run whose DUT would have succeeded. |
| `QuasiStaticKernel` K-J dispersion | off | opt-in ctor flag, single microstrip only |

- **`MaxLengthOverWidth` is RETIRED** (with `PlanarKernel.NarrowestViaFootprint`). Retiring it
  **widened nothing** — `ValidatedRhoOverLambdaAtHeights` still restricts every via run.
- `.cem` follows the omit-at-default rule (a pre-phase file gains no byte); one undo entry; commits
  on selection; calls `InvalidateMesh()`. **`Resolved` carries both new fields through `Auto`** —
  Auto has no opinion about boundary model or mesh frequency.
- **`PlanarProblem.MaxFrequencyHz` still means the SWEEP's top only**, and that separation is
  load-bearing: pointing `CanSolve`'s via bound, the ρ/λ note or the geometry hash at the mesh
  frequency would let a **performance** knob silently widen a **physics** refusal. `CanSolve` sees
  only a `PlanarProblem`. `EmSnpProvenance.MeshHash` includes `BoundaryCells`, but spells Band as Staircase wherever `SurfaceMesher.BandActsOn`
  is false (no oblique edge, no wall-eligible via), so a Manhattan `.snp` stays current across PCM-9's default move; and `CurrentModel` **keeps the
  transmission-line term's exact bytes (`|tline=True`)** rather than re-spelling it as the enum — the
  value's meaning did not change, only its name in C#, so no `.snp` stamped under the boolean reads
  as stale; `Sheet` gets its own `|sheet=True`.

---

## 5. Validated ranges and accuracy ceilings

| Constant | Value | Governs |
|---|---|---|
| `Dcim.ValidatedRhoOverLambda` | 1.0 | one-layer top-half-space; ≤6e-3 scaled, ≤1e-2 strict to ρ/λ ≈ 1 |
| `Dcim.ValidatedRhoOverLambdaLayered` | 1.0 | general stack; ≤**1.6e-2** (≈2.6× worse than one-layer, stated not rounded away) |
| `Dcim.ValidatedRhoOverLambdaAtHeights` | **0.1** | **G_A^zz only** — the binding limit on every via-bearing run. Asked of the **via-footprint extent**, not the mesh diagonal. **Do not widen it.** |
| `Dcim.ValidatedRhoOverLambdaInteriorHorizontal` | 1.0 | a **note, never a refusal** |
| **The conducting ground plane** | no constant | **k₀H ≤ 0.07** is where the ground term agrees with kernel A (1.057× on GaAs at 0.021, 1.062× on FR-4 at 0.067); 1.478× at 0.335 and the two-line INSTRUMENT itself fails by 0.671. **Deliberately not a refusal**: above it neither formulation is authoritative — kernel A's quasi-TEM rule has no radiation term and the two-line instrument has lost resolution — so the row is REPORTED and not resolved. CL7 reproduces both figures on the ONE-SLAB path, which is what a shipped microstrip takes. `RESOLVED.md` §CL4 §7, §CL7 §3 |
| `GroundedSlab.MinElectricalThickness` | k₀H ≥ 1e-6 | kernel limit |
| `MinUngroundedElectricalThickness` | 0.05 (k₀H) | bracketed by 0.021 failing / 0.105 passing; **mechanism NOT isolated**, and the refusal says so |
| `Dcim.CanFitAtFrequency` | **k₀H < 1e-4** | near-DC refusal, asked of the sweep's lowest NON-ZERO point. R-dcm-4's `PathExtent·k₀H < 1` half is **gone** — the path widens itself now (next row); what is left is the floor the widening cannot reach, where the failure is the FIT rather than the path. Names the DC point as the thing that does work there. **LF2 — it is a REFUSAL only under `PlanarSolveSettings.SubstituteConductionBelowFitFloor = false`; by default `PlanarSolve.Run` splits those points out beside 0 Hz and gives them `PlanarDcSolve`'s answer, with a one-line note. `Dcim.IsBelowFitFloor` is the single spelling of the question. `RESOLVED.md` §LF2.** |
| **`Dcim.CalibratedPathProduct`** | **20** | **LF1 — `PathExtent` is widened per frequency (`Dcim.ForStackAtFrequency`, called in `PlanarFrequencyKernel.Fit` and nowhere else) so `PathExtent·k₀H` holds at the product the SHIPPED default delivers at 2 GHz on 1.6 mm FR-4. Geometrically it is the near-field reach, ρ = H/20, held fixed down the band.** It only ever widens, so every run already at or above the product is bit-identical — which is FR-4 at ≥ 2 GHz and **not GaAs at any shipped frequency** (100 µm GaAs at 2 GHz was at product 1.26 and 3.9e-3 scaled; it is 4.7e-8 now). `Samples` does NOT rise with it — measured, and R-dcm-4's claim that it must is false. `DcimSettings.WidenForStack = false` reproduces a pre-LF1 number and exists for that alone. `RESOLVED.md` §LF1. |
| near-field floor | ρ/λ = `1/(2π·PathExtent)`, i.e. ρ = H/(PathExtent·k₀H) | derived, stack-independent. With LF1's widening the floor in METRES is pinned at **H/20 at every frequency** rather than tracking the wavelength. |

- `Dcim.WithinValidatedRange` is reported by `PlanarSolve` as a **note, never a refusal**.
- **De-embedding accuracy is limited by RADIATION and surface-wave coupling between ports, not the
  algebra**: exact (8.5e-16) at the two calibrated lengths, ~3.9e-4 at 2 GHz and ~6.0e-3 at 10 GHz
  elsewhere on 1.6 mm FR-4, scaling ≈ f². A longer feed does not fix it (feed-length sensitivity is
  ~1e-2, the same order as the residual). **Both figures are on the MEASURED two-line path and
  pre-date QSC; 2 GHz on 1.6 mm FR-4 is now below the crossover (QSC bullet below) and calibrates
  quasi-statically.**
- **Low-frequency floor — of the SERIES-GAP edge port only**: a delta gap against the floating outer
  cell has `a₂₁ ∝ ω` and the peel divides by `a₂₁²` — ~22× error amplification at 2 GHz, growing as f⁻².
  **LFE (2026-10-14) built the true edge port** (`PlanarGroundedEdgePort`, `PlanarFillSettings.EdgePortReturn
  = Ground`): the outer pulse of every port rooftop is dropped, so the source returns through the ground
  plane, `a₂₁` stays O(1) and the box is a lumped series-Z/shunt-Y section, solved as one on the
  quasi-static path (`SolveLumpedErrorBox` — the general solve's a₂₂ is ill-conditioned for a
  transparent box on short standards) and renormalised in the pseudo-wave convention
  (`RenormalisePseudoWave`). **Grounded only below the run's quasi-static crossover**
  (`GroundedEdgePortBelowHz`); above it the series gap, whose wall is not there, and the grounded port's
  short standards see port-to-port substrate coupling. **The engine default stays `SeriesGap`; the
  product default (`EmSetup.EdgePortReturn`) is `Ground`.** A calibration GROUP, and a run whose standard
  reproduces a passive NEIGHBOUR (PCAL3), fall back to the series gap. Choosing per frequency by the lower floor was measured and REJECTED (§LFE 4a). The MPIE
  itself was measured clean at k·h_min ≈ 1e-4 — the owner's low-frequency error was the port, not a
  breakdown. `RESOLVED.md` §LFE.
- **QSC — below a per-stack crossover a port is calibrated QUASI-STATICALLY**, γ and Z_c from the
  standard's own electrostatics rather than from two full-wave lines, on ONE separation of 6
  substrate heights (≥ 4 bulk cells) instead of the λ-scaled ladder. `QuasiStaticCrossoverHz` is the
  lower of `0.03·c/(h√(εᵣ−1))` and `0.02·c/h`: **3.048 GHz** on 1.6 mm FR-4, **26.07 GHz** on
  100 µm GaAs — so the shipped MMIC band is entirely on that side. Below it the quasi-static value
  is the MORE accurate one (the measured ε_eff moves toward it under refinement); above it the
  disagreement is real dispersion and the measured path is right. A calibration GROUP declines it by
  name. **NOT a user setting.** `planar.CalQuasiStatic` says which path produced each point.
  `RESOLVED.md` §QSC.
- **The quasi-static γ carries a CONDUCTOR term since CL3, and its supplier is the standard's own
  static CHARGE — never kernel A's Wheeler term** (R-qsc-2's rule, one quantity over):
  `R = Σ_levels Re(Z_s)·[ΔS_level·Δℓ/|ΔT|²]` off the same two solves C is differenced from, so it
  costs no extra solve and the two calibration paths agree in α across the crossover **by
  construction rather than by calibration**. Measured: the static supplier tracks the fill's own α_c
  to 0.96-1.15× on every mesh, where kernel A's over-reads it by 1.32-1.76×. `Z_c = γ/(jωC′)` gets
  its `√(1 + R/(jωL))` correction for free with it. `RESOLVED.md` §CL3 §1.
  **CL7 gave it the GROUND's term too, and that sum is over MESHED levels while the plane is not
  one.** `R_ground = Re(Z_plane)·[ΔS_g·Δℓ/|ΔT|²]` with `S_g = Σ_ij q_i q̄_j·h/(π(4h²+d²)^{3/2})` —
  off the same charge vector, so the crossover stays continuous for the same reason. **It is the
  plane's RETURN CURRENT, not its induced CHARGE**: in an inhomogeneous line those are two different
  distributions and the charge one over-reads by `A₀ = 2εᵣ/(1+εᵣ)` — 1.63 on FR-4, 1.86 on GaAs. The
  magnetostatic problem does not see the dielectric (one negative image, every εᵣ), which is
  `StaticGreens.VectorPotential`'s own sentence. Measured: 0.887-0.983× of the fill's own ground term
  over both starters, four frequencies and four meshes, drifting with k₀H exactly as §CL4 §7
  predicts. **`PlanarQuasiStaticGround` is a SEPARATE object from `PlanarQuasiStaticConductor`**,
  because `PerfectConductor` speaks for the strip alone; a perfect floor produces no `Ground` at all
  rather than one whose R is zero, or `GammaAt`'s two spellings would move a PEC run by an ulp.
  **MIM-4's interior route supplies NO ground term** — a standard on a buried level of a stratified
  stack is not one current one image-height above one plane — and `GroundTermSupplied` /
  `PlanarPortCalibrator.QuasiStaticGroundTermMissing` say so, with `PlanarSolve`'s own calibration
  note reporting the residue. `RESOLVED.md` §CL7 §1.
- **`Z_c = γ/(jωC_pul)` holds C at its static value** (`PlanarKernel.QuasiStaticNote` states it
  once): +0.4% at 1 GHz, +2.3% at 5 GHz, +6.3% at 20 GHz vs kernel A; −9.6% vs Kirschning-Jansen at
  20 GHz, where neither is authoritative. A dispersive C needs a field integral this kernel lacks.
  **The spelling is unchanged below the crossover — only γ's source is** (QSC bullet above).
- **Fit accuracy is not uniform in Σ = z + z′.** `|e^{−jk_z0Σ}| = e^{−k_ρΣ}` kills the evanescent
  spectrum: G_A on a grounded stack improves with height, G_q on a thick low-εᵣ substrate degrades
  ~20× at Σ/λ = 0.30.
- ~~**`PathExtent` is in units of k₀ while a stack's image structure lives at `k_ρ ~ 1/H`**, so
  `300·k₀H` decides whether the fit sees the stack; below ~300 MHz on a 1.4 mm stack the error grows
  as frequency falls. Recorded, not acted on.~~ **ACTED ON at LF1 (2026-09-13)** — the first clause is
  still exactly why, and the path now widens with falling frequency to hold the product at
  `Dcim.CalibratedPathProduct`. R-dcm-4's stated reason for not doing it (that `Samples` must rise with
  the extent) was measured and is **false**: 512 is the best sample count at every extent and every
  frequency tried, so the widening costs nothing. `RESOLVED.md` §LF1.
- The conductor-width edge reference sits **~0.35% low** on static capacitance; kept because the
  cell-size alternative measures N = 7,562 on an ordinary GaAs line, over R17's ceiling.
- **Conductor loss is ON by default since CL3** (CL1's `Z_s·⟨f_m,f_n⟩` term; no `.cem` key, no UI
  control). **`PlanarFillSettings.PerfectConductor` is the PEC ORACLE and stays permanently**, on
  the pattern of `UseSymmetricFactorization = false` — every CL1/CL2/CL3 accuracy figure is a
  comparison against it. **`PlanarSolve.Run` is the one place the default lives**, because σ and t
  are on the PROBLEM and nothing else has one; a caller that supplies its own `ConductorLoss` keeps
  it. It converges in `EdgeCells` to **0.63 (FR-4) / 0.73 (GaAs)** of kernel A's Wheeler term — a
  single zero-thickness sheet cannot carry sidewall or two-face crowding — and CL3 reproduced 0.637
  and 0.748 through the whole shipped de-embedding, an instrument sharing no algebra with CL1's.
  **The 6.5 / 3.0 / 2.1% at 2 / 10 / 20 GHz is the FR-4 number, and FR-4 is where α_c matters
  LEAST**: on the shipped MMIC technology it is 92-99%, and a de-embedded MMIC line's TOTAL α went
  from 0.06-0.18 of kernel A's to **0.79-0.86**.
  **CL2 reads it back out as `P_conductor`** — see §3.7.
- **THE GROUND PLANE IS A REAL CONDUCTOR IN EVERY RUN SINCE CL7**, in BOTH kernels, and it takes the
  σ and thickness of whichever stackup conductor the run returns through. It is worth **21% (FR-4) /
  ~11% (GaAs) / 25% (low-loss laminate) of the conductor term** — and on the MMIC technology, where
  the conductor term is 92-99% of the loss, that is about a tenth of every GaAs line's total α.
  It is still **laterally infinite, unmeshed and adds no unknown**: `Termination.LossyGround(σ, t)`
  with the ONE-SIDED `PlanarSurfaceImpedance.Plane` (a strip is excited on both faces; the plane
  carries its return on one, so CL1.1's halving does NOT apply here).
  **`PlanarExtractor.FloorFor` is the one place it is decided**, from the band CHOSEN as the return
  plane and from nothing else — a designated plane that was skipped over, or any conductor that is
  neither a level nor the return plane, is absorbed into a neighbouring dielectric and must not
  acquire a floor by accident. **Both spellings of the medium get the same floor**, `GroundedSlab.Floor`
  and the `LayerStack`'s bottom alike: writing it only where the general kernel was already selected
  would give two physically identical designs different ground physics according to whether the
  stackup carried one dielectric entry or two.
  **`PlanarProblem.PerfectGround` is the PEC ORACLE and stays permanently**, on `PerfectConductor`'s
  own pattern — every CL4/CL6/CL7 ground figure is a comparison against it. **`PerfectConductor` is
  NOT it and cannot be made to be**: that flag makes the STRIP perfect, because the plane is a
  termination of the Green's function and not a member of the fill. A ground layer with no σ gets
  `Termination.Pec` — not a perfect SPELLING of a conducting plane — so its provenance hash and every
  cached `.snp` are unchanged; the extraction's return-plane note says which state a run is in.
  No `.cem` key and no UI control. `RESOLVED.md` §CL1, §CL3, §CL4, §CL6, §CL7.
- **Staircase error is NOT monotone in cell size.** Local width error on MTaper/MKlopf is 17–24%
  worst, 5.5–11% RMS, against 0.47–0.59% global *area* error. Conformal tiling error vs the drawn
  artwork is 7.7e-16…6.5e-15; staircase is 0.096–0.593%.
- **Mesh frequency** (FR-4 hero 1–20 GHz, cells/λ = 20): 20 GHz N = 1,345 / 352.4 s (reference);
  **10 GHz N = 552 / 127.8 s, worst |ΔS| 2.97e-3 below and 1.50e-2 above**; 5 GHz N = 348 / 103.6 s,
  1.58e-1 above. **Halving is defensible, quartering is not.** Error concentrates ABOVE f_mesh.
  **The N column moved at M0 — 1,368 / 552 / 314 — and the |ΔS| column has NOT been re-measured**
  (that run is `MeshFrequencyAccuracyTests`, `Category=Benchmark`). The conclusion is not in doubt;
  the digits above are pre-M0.

---

## 6. Do not retry — measured negative results

- **Cross-frequency parallelism (M3), and the whole "just parallelise the sweep" family.** Its
  premise is that a de-embedded point leaves cores idle for another frequency to use.
  **Measured false.** One fill scales **5.3× on a 10-core box** and the whole de-embedded point
  scales **5.4×** — a point that scales as well as its own fill has no serial fraction left to
  overlap. Reduced to its essence: four independent frequency-shaped units run concurrently under
  one budget against one after another each using the whole machine is **1.09× / 1.15×** on two
  runs. **That is M3's entire ceiling**, before its cost — R-emp-12's 1.3–3.6 GB of concurrent
  working set, and making `_rawCache`, `SolveCount` and the branch state thread-safe in a shipped
  solver. **The fall-off is HARDWARE, not scheduling:** fill efficiency is 98% at 2 cores and 81% at
  4, then 74% at 6 and 53% at 10; solving for an Amdahl serial fraction gives 5.9% / 3.3% / 9.6% at
  caps 2 / 4 / 10 — not one number, so it is core heterogeneity or memory bandwidth, and running
  more fills at once cannot invent either. **P3 (2026-08-29) struck "memory bandwidth":** writing
  the contiguous triangle instead of the strided one left the 256 mm fill's serial time unchanged
  (70.9 → 71.3 s) and its fall-off unmoved; efficiency is 89–95% at cap 4 on every fixture and drops
  only when the cap admits the box's 6 efficiency cores beside its 4 performance cores — every
  cap-10 speedup solves 4 + 6f to f ≈ 0.2–0.4. There is no serial fraction; the extra cores are
  slow ones. `HISTORY.md` §P3. `CrossFrequencyParallelismTests` keeps both measurements.
  **What would change the answer:** a machine whose fill scales near-linearly to a high core count
  (then there is still nothing to overlap), or a fill that turns out to be limited by a genuine
  serial PHASE (then fix that phase — it is a smaller change and it helps every run, including
  single-frequency ones). Neither is this box.
- **THE UTD EDGE-DIFFRACTION ESTIMATE FOR A FINITE GROUND PLANE** (ANT-11). Refused on a measurement,
  not deferred on cost. Its input is the primary pattern at grazing, which is **identically zero** —
  measured at −281.66 dB below the peak where θ = 85° is 2.24 dB down, on both kernels and four stacks —
  and a vertical current, which the pattern now carries (R-pcm10-5), is zero at grazing over any
  dielectric too; only a via in bare air is not. An estimate built on it would be zero at every ground size and would pass
  its own converge-to-the-infinite-limit gate vacuously. **Two further things that would have to be true
  and are not**: UTD's coefficient is not where the accuracy is lost (it is exact for a half-plane, to
  1.6e-14), and the mechanism that actually carries back radiation on a thin substrate — the surface wave
  reaching a BOARD edge — needs a board edge the 2.5-D premise cannot express at all, which meshing the
  ground plane would not create. **What would change the answer:** an illumination taken from the
  spatial-domain surface field at the rim, together with a diffraction coefficient for a grounded
  dielectric slab's rim. §3.9 and `RESOLVED.md` §ANT-11 §6.
- **Rim / edge grading on curved geometry.** A graded fan on a **staircased** rim cannot help:
  quantisation error depends on how the grid *aligns* with an oblique edge, not only on fineness, and
  that artifact (0.669% band) is larger than anything the fan changes. `PerRunSampled` is measurably
  worse. Asserted as a negative in `E3`. The real fix is conformal cells — and since PCM, the conforming BAND, whose
  rows follow an oblique edge (PCM-3: β and R′ within 0.1 % of the 0° line at 15–45°, where the staircase is 4–8 % off).
- **DCIM knob tuning for `G_A^zz`.** `BranchPointOrders`, `BranchSamples`, `BranchExtent`,
  `FitTolerance` are **structurally inert** — `Dcim.FitAtHeights` re-references to the source
  region's own k_m and never reads them, and the interior kernel is finite at its own branch point so
  there is no branch-point Taylor sampling. Bit-identical over 30 configs. The reachable knobs trade
  the wrong way (23× worse inside ρ/λ ≤ 0.1). Per-component `DcimSettings` plumbing was therefore
  not built.
- **Amplitude-conditioning cap on the DCIM fit / depth set** — measured worse (14 → 39 on GaAs
  low–low at 1e4; every candidate rejected at 1e2). Diagnosis kept, cap not shipped.
- **Widening `ValidatedRhoOverLambdaAtHeights` on the 4.53e-7 fitted-vs-direct result** — one layout
  on one stack; FR-4 low–low is 1.1e-1 at ρ/λ = 1 where GaAs low–low is 14.
- **A plain Gauss rule in z for the via.** Structural: at Δ ≪ cell neither the 8-node cell quadrature
  nor the 2%-of-a-cell radial table resolves the ρ-structure, and a discrete rule keeps a
  `Σ w_a²·C/ρ` the exact integral lacks.
- **The z-segment chain (M2)** — 14.2% of a de-embedded point at n = 8 to move the answer
  0.077–0.141%. `ViaPhysicsTests.ChainVias` is the construction if ever needed.
- **The four-fit spatial recombination** — refuted by derivation (basis functions are functions of
  k_ρ); measured 8.8e-4, inside the fit's own envelope, so not contradicted.
- **ACA** — far-field blocks need 53–62% of min(m,n) rank at 1e-3 even with a full pivot; blocks
  under R17's ceiling are not many wavelengths apart, and a compressed matrix needs an iterative solver.
- **GPOF / any general complex eigensolver** for a better depth search — declined (D8).
- **Route B, a general non-symmetric complex eigensolver** (kernel A) — Route A's error is 4.9e-4
  |ΔS| on a realistic asymmetric copper pair, two orders below the `[C]` solve's own ≤1.3%.
- **Route B, an actual convex decomposition** — of 1,158 refused cells, 1,152 were flow-simple in
  both directions, 6 in one, **0 in neither**: the residue is empty.
- **`PlanarPairOracle` extended to a cut support** — its cross-correlation identity needs a
  **separable** weight, and a cut cell's ramp is affine in both coordinates at once. The replacement
  is a direct 4-D quadrature with `(x − x₀) = |d|·sinh w`.
- **Refusing on `ValidatedRhoOverLambdaInteriorHorizontal`** — nothing was measured past ρ/λ = 1;
  refusing would invent a limit and reject structures accepted today.
- **Calling the mesh frequency a quadratic saving** — N falls only ~2.5× for a 2× drop, because
  `MinCellsAcrossConductor` sets the transverse pitch. **This half stands.**
  ~~And on a narrow conductor, lowering the mesh frequency RAISES N (2 mm × 72 µm GaAs:
  773 / 705 / 2,014 at 20 / 10 / 5 GHz) — the edge fan must bridge a wider gap.~~
  **OVERTURNED at M0 (2026-09-09), and the stated cause was wrong.** It was not the fan spending back
  what the bulk saved; it was the grading marcher collapsing into a uniform crawl at the finest cell
  size, which a wider bulk cell makes LONGER. Same fixture, same settings, with
  `SurfaceMesher.PartitionGraded`: **297 / 229 / 212**, and monotone down to f_mesh = 0.5 GHz on five
  fixtures across both starters. The old marcher was not merely non-monotone — a 100 µm × 50 mm FR-4
  line at f_mesh = 1 GHz meshed at **N = 15,614 against 348 now**, three times past `UnknownCeiling`,
  i.e. a run refused outright because of a mesher defect. `RESOLVED.md` §M0.

### Oracle traps (this area has burned nine oracles — check the oracle first)

- Measuring a **polygonal** fixture against the true smooth shape measures the FIXTURE. Tell: the
  error is flat to four figures at every rung — a 96-gon's deficit is exactly `(2π/96)²/6` = 7.138e-4.
- Compare the fit against the **converged** direct block; against a fresh 128-sample table it reads
  8.67e-5, which is the table's own resolution, overstating the fit's error by two decades.
- Running the sliver sweep at a density that produces no sliver reads "the threshold barely matters"
  for the wrong reason. Use cells/λ = 130 / 250.
- Sharing one `nodes` parameter between the outer and inner quadrature makes the outer rule look like
  it is drifting; it is converged at 8 nodes once the inner is resolved.
- Disc fixture vertices must sit **ON** the axes — half-step-offset vertices make axis-straddling
  edges axis-parallel to 1e-12, splitting the ring into four runs (16 attractors instead of 4).
- The Sommerfeld oracle requires a **lossy** slab (tanδ > 0): a lossless one puts TM₀ exactly on the
  contour. `Dcim` has no such restriction.
- **`LayerStacks.OpenBelow` is DEGENERATE for second-branch-point questions** (alumina in air,
  k_b = k₀, both branch points coincide). Use `FilmOnSilicon`.
- Do not canonicalise cross-region height order to force bit-identity — the two chains are
  independent implementations agreeing to 2.7e-13, and **that agreement is the evidence**.

---

## 7. Refused by name / not built

**Structural obstructions (a remedy is named, not built):**
- **An open-below stack with a DENSER bottom cannot be fitted.** `k_zb` carries a second branch cut
  at `k_z0 = ±j·k₀√(εᵣµᵣ−1)`, in the half-plane the sampling path runs into; DCIM's exponential sum
  in k_z0 is entire and **cannot carry a cut**. `Dcim.CanFit(LayerStack)` refuses by name. Equal-
  density bottoms are fine.
- **Interior sources are refused by name** by `DcimModel.Evaluate(ρ,z,z′)`,
  `SommerfeldIntegral.EvaluateLayered` and `LayeredStaticGreens` — each of the three is referenced to
  the TOP HALF-SPACE and cannot be made to answer an interior pair. All three now name the object
  that does: `Dcim.FitAtHeights` / `SommerfeldIntegral.EvaluateInterior` at ω > 0, and
  **`InteriorStaticGreens`** at ω = 0.
- ~~**All of Part B** — the interior electrostatic Green's function and `C_pul` at a buried level.~~
  ~~**A port on a buried level de-embeds nothing.**~~ **BUILT at MIM-4 (2026-08-30)**:
  `InteriorStaticGreens` + `InteriorStaticImages` + `PlanarKernelTerms.StaticScalarAt` +
  `PlanarDeembed.CapacitancePerMetre`'s stack overload. `PlanarSolve`'s buried-level throw and
  `PlanarExtractor`'s stratified-sub-feed refusal are both retired; `RESOLVED.md` §MIM-4.
  **Two things that are now invariants rather than findings.** (1) **The C_pul route is chosen by
  comparing the MEDIUM structurally, never the level's height** — a single level over a stratified
  region sits at the slab's height too, so height alone would put a two-dielectric board's reference
  impedance on a one-dielectric series (`PlanarPortCalibrator.DescribedByTheSlab`). (2) An explicit
  `MediumStack` is now attached at ONE level too, whenever the medium has more than one layer.
  What is refused in their place: a de-embedded buried port whose interior fit's own spectral
  residual exceeds `PlanarSolve.InteriorCPulResidualCeiling` (1e-6; every stack measured is ≤ 2.1e-10).
- **A static kernel for a CROSS-LEVEL cell pair is still missing** — `PlanarStaticAim.Build` and
  `PlanarDeembed.StaticCapacitance` take ONE kernel evaluated at ONE height pair, so a multi-level
  static solve needs a per-pairing SET (the way `PlanarKernelSet` carries the full-wave one) and
  nothing builds it. A calibration standard is always single-level (D3), so nothing reaches it today.
- **A port ON a via** — a different object: a vertical basis has no end in the layout plane and no
  cell beyond the cut. **A port on a cut cell** is likewise refused: its reference plane is a shared
  edge whose transverse extent is no longer the grid's.
- **A calibration standard containing a via** — the two-line algebra models a uniform matched
  section. A standard also carries **no cut cell** (`BuildLine` never runs the conformal pass).
- `CanSolve` refuses: a level not on any interface, levels not bottom-to-top, a via skipping a level.
- **The ANTENNA METRICS refuse five things by name, each leaving the sweep and the other metrics
  intact** (ANT-5, §3.7). `FrontToBackDb` **always, in this kernel**, and it carries TWO sentences
  because there are two floors and the reason differs. On a PEC floor the field below is identically
  zero so the true ratio is infinite, and ∞, a large finite number and a missing metric are all worse
  than the sentence. **On CL4's conducting floor — which since CL7 is what every run with a σ on its
  ground layer gets, so this is now the COMMON branch — that reason is false**: a real plane leaks,
  so the true front-to-back of the structure a user drew is finite. What is still true is that a
  Leontovich impedance is a boundary CONDITION with no lower half-space behind it at all, so what is
  missing from the model is a REGION rather than a small number, and carrying it needs a two-sided
  plane and a different θ range rather than a tolerance
  (`PlanarMetrics.FrontToBackLossyFloorPreamble`; `FrontToBackRefusalFor` picks between the two on
  the problem's own termination). **ANT-11 narrowed it by the one
  predicate it was staged for** (`PlanarFiniteGround.CanCorrect`): it is now a function of the problem,
  refusing differently according to whether a ground outline was found, and naming a MEASURED reason
  instead of a future phase. It still refuses in both branches — §3.9 and `RESOLVED.md` §ANT-11. `DirectivityPeakPhiDeg` **at a broadside peak**, where every azimuth names the same
  direction. `PowerSurfaceWave` on a substrate whose pole is too far off the real axis for a
  simple-pole residue (|Im k_ρ|/Re k_ρ past 0.05), or whose mode is too close to cutoff to be
  separable from the continuum — and `PowerDielectricAndGround` goes with it, because the residual's
  meaning depends on the term taken out of it. `BeamwidthDeg` when there is no cut: no dominant linear current
  axis (a circularly polarized structure reads 1.0 exactly), no current moment at all, a grid that
  samples only part of the azimuth circle, or a cut with no 3 dB crossing inside the sampled θ range.
  **It is never defaulted to φ = 0.**
- **POLARIZATION refuses exactly one thing, and it takes TWO cubes with it** (ANT-6, §3.8): the
  Ludwig-3 REFERENCE ANGLE, when it was not named and cannot be derived — no dominant linear current
  axis (a circularly polarized structure reads minor/major = 1.0 exactly), no current moment at the
  peak at all, or a derived angle that disagrees across the sweep. `CoPolLudwig3Db` and
  `CrossPolLudwig3Db` go together, because both are one rotation about that angle. **It is never
  defaulted to φ₀ = 0**, and the refusal points at `AxialRatioDb`/`PolarizationSense`, which need no
  reference, are published regardless, and are the numbers that actually describe a circularly
  polarized antenna.
- **A BAND run refuses by name**: an edge port drawn on an oblique edge (before meshing, naming the edge —
  `PlanarBandMesh.ObliquePortRefusal`). Walls run in the accelerated solve (R-pcm10-3: the bordered operator carries them in
  its dense border) and radiate in the far field (R-pcm10-5); a stacked region's rim via stays a solid plate joint
  (R-pcm10-4, measured, not built). The accelerated-solve and general-kernel refusals PCM-6 shipped were removed at
  PCM-6b. Rooftop merging beside a band is declined, not built; a cut cell beside a band is refused by the fill.
- **The FAR FIELD refuses four things by name, and each leaves the sweep intact** (an
  `EmSuitability`, reported as a note — present and refused). A **CUT cell** (its metal is not its
  rectangle, so the rectangle's transform would be a smooth plausible wrong pattern; `Staircase`
  meshes what it can transform). A **VERTICAL basis on a problem that declares no via**
  (`VerticalBasisRefusal`) — the mesh and the problem disagree about the structure; a via, a probe
  (an internal port's via) and a wall all RADIATE since R-pcm10-5 (§3.6). A stack that is **not a CONDUCTOR below** —
  PEC or CL4's conducting plane; the θ range rests on the floor being OPAQUE rather than perfect, and
  a PMC or an open half-space genuinely radiates downward. The ground-attachment refusal
  (`PlanarProblem.CanSolve`) narrowed the same way, to `Termination.IsConductor`. A top half-space
  that is **not free space** (the pattern is written in k₀ and η₀).
- **Three per-cell conformal configurations fall back to the staircase for that cell**: >1 polygon of
  the layer touches it; a hole ring touches it; flow-simple in **neither** direction (measured at
  zero everywhere).

**The binding limit right now:** `R-cut-4`'s `Anchored` test is all-or-nothing over a support's
strips, so a shallow oblique rim declines a whole rooftop — **17.3% of the feed's width at
cells/λ = 20**, 11.4% at 40, 5.0% at 80. Accepting a nearly-swept support (0.994 A instead of
1.000 A) is deliberately **not** taken: it retires L8c's exact `∫f·û dℓ = 1 A` and needs its own
s-parameter measurement.

**Out of scope, deliberately:** stripline (needs an infinite image series, not one image);
frequency-dependent modal matrices; inhomogeneous-medium modal theory beyond quasi-TEM; surface
roughness (absent from the model rather than accepted and ignored); a sloped or vertical dielectric
boundary (outside the 2.5D premise — "layered" means N **horizontal** layers); triangles and rotated cells EVERYWHERE
(the band is O(perimeter) by design — PCM's D1 — so the interior keeps the grid's classes and consumers) and a
general-purpose quality mesher;
differential/multi-mode ports; a via with more than one degree of freedom in z (subdivide across
intermediate levels instead).

**Open items on the record:** R-gv-8's ω → 0 capacitance gate against `PlanarStaticLimitTests` — not
run. §11's L9 gate sentence — a proposal to strike "agreement with published reference structures" is
on the record, **owner's ruling pending**. ~~`SurfaceMesher.UnknownCeiling`'s message quotes 381 MB
against a real run cost of ~607 MB at the ceiling — owner's call.~~ **CLOSED at P1
(brief-em-p1-honest-memory-accounting.md, 2026-08-29): 607 was itself an underestimate. One dense
frequency point holds 3.52× the 16·N² all three refusals quoted — a flat, structural ratio measured
at N = 552, 1,980 and 4,836 alike — because NumFlat keeps `L` and `U` as two SEPARATE full matrices
beside the one `PlanarSystem` holds, and the cached cores add another half again. All three refusals
now quote `PlanarSystem.ResidentBytes` (1,338 MB at the ceiling, not 381) through one shared
function, so they cannot drift apart. The ceiling CONSTANT is untouched — that is P7's decision.
Tables in `HISTORY.md` §P1. **P2 (2026-08-29) then took ~24% off the cores term** — one of the three
O(N²) vector triangles held an outer product of an O(N) vector — so the flat ratio is now **3.39×**
and the refusals quote **1,290 MB** at the ceiling. `HISTORY.md` §P2. **P7 (2026-08-29) took both
FACTOR matrices out**: the complex-symmetric LDLᵀ overwrites Z, so the flat ratio is **1.39×** and
the refusals quote **527 MB**. R17 was re-asked and NOT acted on — 1 GB now buys N = 6,968 against
4,454, so memory no longer binds at 5,000, but nothing has re-measured the fill's time or a mesh's
accuracy at that size and moving the constant stays the owner's decision. `HISTORY.md` §P7 carries
the sentence that would change, written out and not applied.** Of
`brief-em-sweep-performance`: **M0–M2 are done** (§9), **the calibration standards' own saving is
done** (§10 — 1.52× off a wide-port point, bit-identically), **M3 is a MEASURED DEFERRAL** (§6 — its
premise was tested before it was built and its ceiling is 1.09–1.15×), **M4 is not started**, and
**M5 IS BUILT** (§11 is its decision gate, §12 is the accelerator and R-emp-16's two accuracy gates).
**M5 ships OFF and its win is MEMORY rather than time** — the near field is genuinely O(N)
(290 → 392 entries per row over 12× N) and GMRES stays flat (2 → 6 iterations) on the accelerated
product, but the FILL time falls far more slowly than the entry count, because AIM's near field keeps
exactly the pairs L8c's singular-extraction machinery makes expensive. Time crossover N ≈ 3,700;
58 MB against 223 MB there. *(Time figures superseded at P4–P6 — see §8's AIM paragraph: the
crossover is now N ≈ 1,100, measured.)* **What M5 owed — measurement above N = 3,731, on a via-bearing or cut
mesh, and a decision on whether R17's ceiling moves — is PAID, by `brief-em-aim-ceiling.md`
(2026-08-14).** The ceiling moves, to **12,000, for the accelerated solve on a single-level mesh
only**; see §8's own AIM paragraph for the number and §12's own closing subsection in `HISTORY.md`
for the two ladders, the conformal check and the calibration-standard limit that decided it.


---

## 8. Performance — current shipped state

- **CAP-1…3 (2026-10-31) — one dense frequency point is ~8·N² bytes** (measured ~12 % over it at the factorisation, CAP-3). The triangle is
  `BlockLowerMatrix` (`MatrixBytes` = 16·(N²/2 + N·nb/2)); the cores are COUNTED per mesh
  (`PlanarCoreFootprint`, class index + class table) rather than quoted at P4's
  ≈ 6·N²; the fill's m×m scalar potential is formed in bounded row panels (`PlanarPotentialPanels.cs`,
  `PlanarFill.PotentialBudgetBytes`) and charged in `ResidentBytes`. Hence the 40,607-unknown ceiling on
  16 GB in §4. **CAP-4 (complex-single factor + GMRES) was measured and NOT shipped**: GMRES stops
  converging below a mesh-dependent frequency, with no clean fallback point. `RESOLVED.md` §CAP-2…4.

- **~~Cost is the fill, not the LU~~ — neither, since P7. Both halves of a dense frequency point are
  now parallel and of the same order** (at N = 4,836, ten cores: a fill of a couple of seconds and a
  factorisation of 3.59 s). The original claim ("114× the LU at N = 552, still 1.8× at N = 4,933")
  was true of L8c and has been overturned twice — by P4/P5 cutting the fill, and by P7 replacing the
  LU.
  > **Corrected at P4, and again at P5 (2026-08-29):** no longer true even of a whole sweep once
  > the core build is amortised over more than a handful of points. P4 cut the per-frequency fill
  > 2.7–3× and P5's translation-class memo a further 2.8–5.8× (and the core build 3.7–41×), so per
  > frequency point the LU dominates from roughly **N = 1,000**: at N = 1,891 the fill is 0.41 s
  > against an LU of ≈ 2.4 s, at N = 3,731 1.25 s against ≈ 18 s (LU scaled by N³ from P1's 42.8 s at
  > N = 4,933, not re-timed). P7 (the factorisation) is where the time is. `HISTORY.md` §P4, §P5.
  > **Built at P7 (2026-08-29), and the whole sentence is retired rather than re-pointed.** There is
  > no LU on the dense path any more: Z is complex-symmetric bit for bit, so
  > `SymmetricFactorization` does an unpivoted blocked LDLᵀ **in place**, in half the arithmetic, with
  > the trailing update parallel over destination columns under the same one cap the fill spends.
  > Measured in Release on the three shipping-mesh rungs: **0.01 / 0.26 / 3.59 s at cap 10** for
  > N = 552 / 1,980 / 4,836, against NumFlat's **0.04 / 1.92 / 41.21 s** — 2.7× / 7.3× / **11.5×**,
  > of which 3.1–3.7× is the cores and the rest is the arithmetic. Neither half of a dense point
  > dominates now. **`dotnet test` builds DEBUG and that inverts this comparison** (139 s / 33.7 s
  > against an LU of 40 s at N = 4,836) because the LU is native and this is not — see §8's own
  > paragraph. `HISTORY.md` §P7.
- **A de-embedded point fills only the TWO calibration standards `GammaBest` actually reads**
  (`LineCalibration.SelectSeparation`, computable before any fill), not every standard built for the
  band — 1.23–1.80× faster across a band, smallest saving at the band's bottom (structural: the
  longest standard is always the one selected there). The standard *set* is unchanged; only what gets
  filled is. `StandardSolveCount` counts distinct frequencies; a replay may legitimately need one more
  mesh without it counting as a re-fill. `Mat<T>` is a **struct** — `Mat<Complex>?[]` is
  `Nullable<Mat<T>>[]` and needs `.Value`, not `!`, to unwrap.
- **Parallelism is ONE shared budget** (`PlanarSolveSettings.MaxDegreeOfParallelism`, default
  `null` = automatic), spent by the innermost fill work via a single semaphore — never add a second,
  independent cap. It changes no answer (gated as bit-identity at every cap) and therefore enters no
  provenance hash. The fill's own row-parallelism (present since L8c) is where nearly all the
  multi-core win already was (~5.4× on a 10-core box); fanning independent solves out on top of that
  buys ~1.06–1.18× at best, and effectively **zero in the shipped configuration**. Cross-frequency
  fan-out was measured and deliberately **not built** — see §6.
- **`PlanarFillSettings.Aim` (default `null` = OFF).** An AIM (Adaptive Integral Method) accelerator
  exists but ships disabled — every number elsewhere in this file is still the dense L8c/L8d path.
  Its win is **memory, not time**: ~4× less working set at practical N (crossover ≈ N 900), while the
  *time* crossover is much later (≈ N 3,700) and even past it the saving is only ~1.4× up to R17's
  5,000-unknown ceiling — because AIM's near field keeps exactly the pairs L8c's singular-extraction
  machinery already makes expensive, not the cheap far-field ones an entry-count reduction implies.
  > **Corrected at P6 (2026-08-29): the time half of that sentence is no longer true, and the
  > explanation is only half of why.** The expensive pairs are still the near ones, but their
  > singular quadrature is no longer paid per frequency at all: P5 keys it by translation class and
  > P6 builds the accelerator's frequency-independent state ONCE per mesh (`PlanarAimGeometry` —
  > stencils, near set, and every near pair's singular cores, warmed at build; `PlanarAimOperator`
  > is per frequency over it, holding only the grid kernels, the near entries' remainders, the
  > correction and the sparse LU). Measured, not scaled: one dense point (P5 fill + LU) against one
  > accelerated point is 0.24 / 0.54 / 2.03 s vs 0.37 / 0.71 / 0.96 s at N = 552 / 994 / 1,912, so
  > **the time crossover is N ≈ 1,100** and the accelerated point is ~13× faster at N = 3,731. What
  > is left per frequency is, largest first, the AIM correction itself (43–46% at N ≥ 3,731 —
  > `AimEntry`'s 256 lookups per near pair, restructurable to 49; recorded for P7/P8), the sparse LU
  > and the remainder quadrature. The memory sentence stands: 195.8 MB at N = 11,959, the `double`
  > stencils (−3 MB) covering the class-keyed core store (+2.5 MB); the brief's mirror index was
  > measured at 18 MB there and is NOT held. Counters: `PlanarCoreBuildCounter.AimGeometryTotal`,
  > `PlanarEntryCores.CorePasses`. `HISTORY.md` §P6.
  **These are two different measurements in two different units, and CLAUDE.md used to state them as
  if they were one — corrected 2026-08-14 (brief-em-aim-ceiling.md §3).** §11's decision gate (the
  question of whether an iterative solve converges AT ALL, run before a line of AIM existed) measured
  a near-field radius in MESH CELLS on the dense matrix: **3 cells degrades with N and is beaten by no
  preconditioner at all on a refined mesh; 8 cells is flat (3–6 GMRES iterations across a 6.7× N
  range)**. That settled viability, nothing more. R-emp-17 (§12), on the accelerator that was actually
  built, measured `PlanarAimSettings.NearRadiusFactor` in units of the LARGEST BASIS SUPPORT — a
  different, coarser unit by construction — and its own order × radius table put the shipped default
  at **radius 6 supports**, not 8: order 3 landed `|ΔI|` at 8.7e-7 there, inside L8c's own 5.0e-6 fill
  accuracy, and radius 8 supports bought a further 3.6× for cost that table itself showed was not
  worth spending. **`NearRadiusFactor = 6.0` in code is correct and was never the discrepancy; the
  prose was the bug**, conflating the pre-build viability check's "8" with R-emp-17's shipped "6" as
  though they were the same knob. Shipped defaults where it's turned on: projection order 3,
  auxiliary-grid pitch 0.5 of the largest basis support, near radius **`max(6 supports, 2h)`** — P8
  put a floor on it in METRES, because a radius measured in supports shrinks when the mesh is refined
  and the slab's image at depth 2h does not move (see the ceiling bullet below, and
  `PlanarAimSettings.NearRadiusMinM`). **The PITCH is deliberately NOT floored**: it sizes the
  stencil's own resolution of the kernel and has nothing to do with the slab.
  **The "working set under 200 MB at the ceiling" figure above is P1-corrected and it is now tight**:
  honestly counted at N = 11,959 it is 196.2 MB, and it fits only because P1 releases the near set's
  EXACT entries once the preconditioner has been factored from them
  (`PlanarAimSettings.KeepNearExact`, new, default false — the accelerated product reads the
  CORRECTION, never the exact). With those entries still held, which is what shipped until
  2026-08-29, the same operator holds 269 MB and the sentence was false.
  `PlanarAimReport.ApproximateBytes` is now **`ResidentBytes`** and carries the sparse LU's own
  fill-in, which `PreconditionerNonZeros` never did — that field is the NEAR MATRIX's nnz under a
  name that reads like the factor's; **`FactorNonZeros` is the factor's**. See `HISTORY.md` §P1.
  ~~**Multi-level/via meshes are refused by name**~~ — **retired at P12
  (brief-em-p12-aim-bordered-vias.md, 2026-08-29). A multi-level and/or via-bearing mesh now runs
  accelerated, as a BORDERED system** (`PlanarBorderedAimOperator`): the horizontal prefix — R-via-5
  already makes it a prefix — is projected onto ONE shared auxiliary grid with a kernel table per
  (level, level) pairing, and the ẑ unknowns are a DENSE BORDER filled by `PlanarFill`'s own via arms.
  Nothing about a ẑ basis is projected, which is what the old refusal was actually about. The
  preconditioner is the near-field LU with the border folded in exactly, by block elimination on an
  `N_z × N_z` Schur complement; `N_hh⁻¹ Z_hz` is deliberately not stored. `PlanarAimOperator` still
  refuses a via mesh and now names the bordered one — it holds ONE grid kernel pair, i.e. one height
  pairing. A non-converged GMRES throws rather than returning a smooth-but-wrong current
  distribution. Turning it on changes no provenance hash, same reasoning as the parallelism cap
  above.
- **The ceiling MOVES for the accelerated solve, to `SurfaceMesher.AcceleratedUnknownCeiling` =
  12,000, single-level meshes only** (`brief-em-aim-ceiling.md`, 2026-08-14 — the decision M5 left
  open). Grown from N = 3,731 by two ladder constructions that told two different stories: growing a
  part's LENGTH at the shipping mesh (the construction that matches how a real board gets big — a
  wide-to-narrow taper included) stayed flat to N = 12,894 (near/row 392 → 399, GMRES 6 → 7 iterations,
  accelerator working set 53 → 188 MB); refining the RESOLUTION at a FIXED footprint instead — the
  brief's own trap check for a ladder that changes the mesh's CHARACTER rather than only its size — is
  a genuinely different regime and broke: GMRES climbed 21 → 143 → 372 iterations as cells/λ went
  80 → 100 → 120 (still converging), then FAILED to converge at cells/λ = 140 (N = 13,967). 12,000 sits
  at the healthy construction's own top rung, with margin under the one that failed. **P8 fixed that
  breakage and the ceiling did not move — but what it has margin under is now a different thing**
  (`brief-em-p8-aim-near-radius-floor.md`, 2026-08-29): the near radius is floored at 2h
  (`PlanarAimSettings.NearRadiusMinM`), the resolution ladder runs 21 → 28 → 36 instead, and the wall
  past the ceiling is no longer a GMRES that will not converge but a near matrix — 8.9% dense at
  N = 13,967 — whose exact sparse LU will not FACTOR in useful time. So `PlanarAimOperator.Solve`'s
  non-convergence throw is no longer the only backstop an over-refined mesh leans on, and **N alone no
  longer bounds the accelerated working set** (426 MB at N = 10,708 on a refined mesh against 188 MB at
  N = 12,894 on a coarse one). Moving 12,000 would need a check on near entries per row rather than a
  bigger integer; `RESOLVED.md` §P8 and `HISTORY.md` §P8 §M5 carry that sentence, written out and not
  applied. The floor is inert on every mesh either starter technology produces at a shipped resolution,
  so none of this changed an answer anyone already had. A CONFORMALLY CUT mesh carries no penalty of
  its own (measured: 4-5
  GMRES iterations, `|Δcurrent|` 1.6e-6 to 5.5e-5 across N = 1,538 to 2,232), so the ceiling does not
  depend on `PlanarBoundaryCells`. ~~**A de-embedded run's calibration-standard capacitance step is a
  SEPARATE, always-DENSE m×m cell system**~~ — **corrected at P11
  (brief-em-p11-accelerated-static-capacitance.md, 2026-08-29): it is not dense any more.** It was
  the last step of a de-embedded run that ignored the run's own settings, and it could refuse a whole
  run on a wide port even when the DUT's own accelerated solve would have succeeded — measured on the
  owner's own reported taper (§0), where the wide port's calibration standard alone meshed at
  N = 6,466. `P` is exactly the scalar block M5 projects (the same cell-pulse potential, with
  `PlanarKernelTerms.StaticScalar`), so `PlanarStaticAim` solves `P q = ε₀·1` over CELLS with the same
  projection, near set, grid FFT and sparse-LU-preconditioned GMRES, and an accelerated run's
  standards are judged against the SAME ceiling as its DUT. That taper now runs de-embedded
  (`HISTORY.md` §P11 Table 3: 3 points in 107 s; the N = 7,603 standard's static solve is 9.7 s and
  222 MB against 683 MB for the dense route's three m×m matrices). **The dense path is untouched and
  bit-identical**, and its refusal now names turning the accelerator on as the first remedy — which
  it could not before, and which nothing had ever asserted, because that refusal was unreachable
  behind `PlanarSolveContext`'s own eager ceiling guard until P11 moved it (`RESOLVED.md` §P11).
  **The near radius is read in BASIS supports there too, deliberately** — the same quantity and the
  same 6 — because the near/far boundary is a property of the KERNEL rather than of what is being
  projected; the PITCH is sized from the largest CELL span, which is that operator's own source
  support. `PlanarAimSettings.StaticTolerance` (1e-10) is the static solve's own GMRES tolerance and
  is measured rather than shared with `Tolerance`: `C_pul` DIFFERENCES two totals, so the residual's
  contribution is amplified. `SurfaceMesher.Mesh`'s own `accelerated` parameter and
  `PlanarSolveContext`'s constructor are the two places the ceiling is enforced, alongside the dense
  path's unchanged three (`SurfaceMesher.Mesh`'s verdict, `PlanarSystem.GuardCeiling`,
  `PlanarFill.cs`'s own copy) and, since P11, `PlanarDeembed.GuardCapacitanceCeiling`.

Full derivations, every measured table, and the M3/Jacobi/3-cell negative results behind these
numbers are in `HISTORY.md` §"Sections 8–12" — grep `AIM`, `MaxDegreeOfParallelism`, or
`GammaBest`. The ceiling decision's own two ladders, the conformal check and the calibration-standard
finding are in `HISTORY.md`'s closing AIM subsection — grep `AcceleratedUnknownCeiling`.
- **PCM-6b — the band under AIM.** A band stencil carries BOTH current components (`AimStencil.CurrentY`), projected from
  exact polygon moments (`PlanarBandFill.ProjectionMoments`); a near pair with a band half takes `BandEntryFill` (the band
  fill's own per-support-pair kernel, cached moments transposed when stored the other way round), a grid pair today's
  `PlanarEntryFill` by GRID index — so the grid's near entries are today's bit for bit. A band basis's support box is its
  two half POLYGONS' (`PlanarAimGeometry.SupportBox`, read by `PlanarNearFieldEstimate` too). The bordered operator indexes
  the grid's own arithmetic on the grid mesh and takes `ViaBand` for a band row's border. Measured against dense: 9.4e-5 on
  PCM-6's 45° line (today's grid operator 1.5e-3 there), **3.2e-6 on the chamfered patch against the grid's 3.1e-7 —
  untraced**. `RESOLVED.md` §PCM-6b.


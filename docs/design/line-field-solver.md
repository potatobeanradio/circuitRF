# 2D PCB Line Field Solver — Architecture & Physics Design

## 1. Purpose

The **Line Field Solver** (`Tools ▸ Line Field Solver…`) is a standalone 2D boundary-element
transmission-line cross-section field solver built natively inside `circuitRF`. It computes
characteristic and modal impedances (`Z0`, `Zdiff`, `Zodd`, `Zeven`, `Zcomm`), effective
permittivity (`εeff`), propagation delay, per-unit-length `RLGC(f)` matrices, conductor/dielectric
attenuation (`αc`, `αd`, `αtot`), and single-ended or mixed-mode Touchstone S-parameters across
broadband sweeps from **1 kHz to 40+ GHz**.

---

## 2. Layer Separation & UI Firewall

All computation, document modeling, and 2D drawing live strictly **below the UI firewall** so the
solver can be reused identically by the desktop UI and by automated tests:

| Layer / Project | Responsibility | Key Types |
| :--- | :--- | :--- |
| **`src/RfCore`** | Mixed-mode 4-port S-parameter algebra | `RFNetwork.SingleEndedToMixedMode`, `MixedModeToSingleEnded`, `DifferentialPortPairing`, `MixedMode4Port` |
| **`src/Engine/Mom/LineSolver`** | Pure numerical 2D BEM, Green's functions, dispersion, roughness, 2D PEEC internal impedance | `CrossSectionBemSolver`, `ParallelPlateGreen2D`, `InternalImpedance2D`, `DispersiveDielectric`, `RoughnessSpec`, `FaceRoughness` |
| **`src/Design/Layout/Em/LineSolver`** | Framework-free structure catalog, trapezoidal & conformal mask builders, Goal Seek, sensitivity, `.ctech` stackup import, via stub check, Touchstone/CSV export | `LineStructureKind`, `LineStructureCatalog`, `LineSolverService`, `LineStructureParameters` |
| **`src/Render/Renderers`** | Framework-free Skia cross-section renderer (Light & Dark themes, dimension callouts, BEM mesh overlay) | `LineCrossSectionRenderer`, `LineCrossSectionRenderOptions` |
| **`src/Ui`** | Thin Avalonia window, MVVM view model, Skia canvas host, Data Display plots, and `Tools ▸ Line Field Solver…` menu wiring | `LineFieldSolverWindow`, `LineFieldSolverViewModel`, `LineCrossSectionCanvas` |

This boundary is enforced automatically by `tests/Firewall.Tests` (zero `Avalonia*` assembly
references below `src/Ui`, and user-facing text gate compliance across `RfCore`, `Core`, `Engine`,
and `Design`).

Existing Kernel A EM classes (`ChargeSolver`, `BoundaryMesher`, `RlgcExtractor`, `QuasiStaticKernel`)
remain untouched and bit-identical.

---

## 3. Physics Formulations

### 3.1 2D Electrostatics & Exact Parallel-Plate Green's Function (`ParallelPlateGreen2D`)

For structures bounded by a single bottom reference plane (microstrip, CPWG), the solver uses free-space
2D boundary-element kernels (`Kernel2D`) with an exact image across `y = y_bot`.

For stripline structures bounded by both bottom (`y = y_bot`) and top (`y = y_top`, separation `b = y_top - y_bot`)
reference planes, `ParallelPlateGreen2D` evaluates the exact closed-form infinite image series:

$$G_{\mathrm{pp}}(z, z') = -\frac{1}{2\pi\varepsilon_0}\ln\left|\frac{\sinh\!\left(\frac{\pi(z - z')}{2b}\right)}{\sinh\!\left(\frac{\pi(z - z'^*)}{2b}\right)}\right|$$

The free-space logarithmic singularity is subtracted out and integrated analytically using `Kernel2D`,
while the smooth remainder $G_{\mathrm{reg}} = G_{\mathrm{pp}} - G_{\mathrm{free}}$ is integrated via
4-point Gauss-Legendre quadrature. Overflow-safe `LogAbsSinh`, `StableCoth`, and `CothMinusInvZ` avoid
floating-point overflow for wide horizontal spans (`|x - x'| >> b`).

### 3.2 Conformal Dielectric Polygons & Coplanar Ground Conductors

- **Conformal solder mask (`DielectricPolygon`)**: Piecewise-linear closed polygons (e.g. solder mask
  specified by substrate thickness `C1`, trace-top thickness `C2`, and sidewall thickness `C3`) are
  meshed along non-ground, non-slab boundary edges with permittivity contrast
  $K = (\varepsilon_1 - \varepsilon_2)/(\varepsilon_1 + \varepsilon_2)$ probed consistently against
  segment outward normals.
- **Coplanar ground pours (`GroundConductors`)**: Grounded coplanar waveguide (`CPWG`) side pours are
  modeled as explicit `V = 0` Dirichlet conductors in the BEM matrix without adding signal ports, so
  fringing capacitance and side-gap loading are captured natively.

### 3.3 Causal Dielectric Dispersion (`DispersiveDielectric`)

- **`Constant`**: Fixed $(\varepsilon_r, \tan\delta)$.
- **`WidebandDebye` (Djordjevic-Sarkar)**: Causal Kramers-Kronig wideband relaxation model anchored
  exactly at $(\varepsilon_{r,\mathrm{ref}}, \tan\delta_{\mathrm{ref}}, f_{\mathrm{ref}})$ over
  band $[f_1, f_2] = [10\,\mathrm{kHz}, 1\,\mathrm{THz}]$.
- **`Tabular`**: Piecewise log-frequency interpolation of measured $(\varepsilon_r(f), \tan\delta(f))$.

When dispersion is active, the BEM capacitance matrix `[C(f)]` is solved at a small set of
logarithmically spaced frequency knots and smoothly interpolated across the full sweep.

### 3.4 Per-Face Copper Roughness & Wheeler Incremental Inductance (`RoughnessSpec`, `FaceRoughness`)

Each conductor face (matte core-facing bottom, shiny top, etched sidewalls, ground planes, and
coplanar grounds) can carry an independent surface-roughness specification:

- `Smooth` ($K = 1$)
- `HammerstadBekkadal` (RMS $R_q$, classic 2× saturation ceiling)
- `Groisse` (RMS $R_q$, exponential transition)
- `CannonballHuray` (peak-to-valley $R_z$ or explicit snowball radius $a$ and surface ratio $SR$;
  does not saturate at 2× and tracks matte PCB foils above 20–40 GHz)
- `Gradient` (RMS $R_q$, smooth conductivity-gradient model without the 2× ceiling)

The real power-loss multiplier $K(\omega) \ge 1$ scales the complex finite-thickness surface impedance
$Z_s(\omega)$ so internal reactance remains minimum-phase/causal. Each face group's partial inductance
sensitivity $\partial[L]/\partial n$ is extracted via Wheeler's incremental inductance rule by perturbing
that face inward by a small normal step and re-solving the air-filled `[C0]` problem.

### 3.5 Low-Frequency 2D Filamentary PEEC Internal Impedance (`InternalImpedance2D`)

At low frequencies (1 kHz – 10 MHz) where the skin depth $\delta$ is comparable to or larger than the
copper thickness $T$, the Wheeler high-frequency sheet approximation breaks down. `InternalImpedance2D`
discretizes each trapezoidal signal conductor and finite return-plane strips into skin-graded 2D
sub-filaments and solves the gauge-invariant saddle-point system:

$$\begin{bmatrix} R + j\omega L & \mathbf{1} \\ \mathbf{1}^\top & 0 \end{bmatrix} \begin{bmatrix} I \\ \lambda \end{bmatrix} = \begin{bmatrix} C V \\ 0 \end{bmatrix}$$

This recovers exact DC resistance $R_{\mathrm{DC}} = 1/(\sigma A)$, low-frequency internal inductance
$L_{\mathrm{int}}(\omega)$, current crowding, and proximity effect, then blends smoothly via a $C^2$
Hermite handoff (`δ/T` between `0.35` and `0.15`) into the rough per-face Wheeler model at high
frequencies.

### 3.6 Modal Decomposition & Mixed-Mode S-Parameters

Multiconductor `[R(f)]`, `[L(f)]`, `[G(f)]`, `[C(f)]` matrices are decomposed using `RfCore`'s
`MulticonductorLine.Decompose` and `MulticonductorLine.EvaluateAt` to assemble reciprocal 2N-port
S-parameters (`SNP`). For 2-conductor differential structures, `RFNetwork.SingleEndedToMixedMode`
transforms the 4-port network (in `NearFarPairs` port order `P1=near+, P2=far+, P3=near-, P4=far-`)
into the exact unitary mixed-mode matrix `[Sdd, Sdc; Scd, Scc]`.

---

## 4. Canonical PCB Structures (`LineStructureCatalog`)

Twelve structures ship out of the box with 50 Ω / 100 Ω defaults:

1. Surface Microstrip
2. Coated Microstrip (conformal solder mask `C1, C2, C3`)
3. Embedded Microstrip
4. Edge-Coupled Surface Microstrip
5. Edge-Coupled Coated Microstrip
6. Centred Stripline
7. Offset Stripline
8. Dual-Dielectric Stripline
9. Edge-Coupled Offset Stripline
10. Broadside-Coupled Stripline
11. Coated Grounded CPW (CPWG)
12. Edge-Coupled CPWG

---

## 5. What a solve costs, and the etch factor

The geometric matrix depends on the mesh only. Conductor rows hold potential coefficients and interface
rows hold the normal field, so a knot rebuilds its system by scaling the interface rows by −2ε₀Kᵢ(f)
and adding the identity. One complex factorisation, at the middle knot, preconditions GMRES for the
other knots; a knot that does not converge is factorised on its own, so the answer never depends on
the iteration. A single frequency is one knot. A conductor-only mesh (the air capacitance, every
Wheeler recession) is real and takes a real factorisation.

`Prepare` returns everything that does not depend on the line length. `Evaluate` turns it into a sweep,
so a length change recomputes S-parameters only. `QuickImpedance` is the lossless impedance from [C₀]
and [C(f)], which is what Goal Seek, the tolerance corners and a parameter sweep iterate. Goal Seek
measures the internal-inductance offset with a full solve and removes it, then verifies.

A positive etch factor replaces the typed upper width: W₂ = W₁ − 2·T/EF, where EF is the copper
thickness divided by the undercut on one side.

## 6. Verification Gates

- `tests/RfCore.Tests/MixedModeSParameterTests.cs` — Exact round-trip, unitary norm preservation,
  reciprocity, and even/odd decoupling (`Sdd == S_odd`, `Scc == S_even`, `Sdc == Scd == 0`).
- `tests/Engine.Tests/Mom/LineFieldSolverTestdataTests.cs` — thin microstrip and centred stripline against `testdata/line-solver/refs.json`, the closed forms computed outside circuitRF.
- `tests/Engine.Tests/Mom/LineFieldSolverTests.cs` — `ParallelPlateGreen2D` finite-difference gradient
  and boundary conditions, centred stripline vs Cohn closed-form (`< 1.5%`), microstrip vs Kernel A
  BEM (`< 0.2%`) and Hammerstad-Jensen thin-strip (`< 0.5%`), trapezoidal etch and conformal solder-mask
  loading, CPWG gap scaling, differential stripline mode conversion & passivity, Wideband Debye
  causality, roughness ordering above 2× at 40 GHz, 1 kHz DC resistance & internal inductance rise,
  GMRES against a direct factorisation, the single-frequency knot, `QuickImpedance` against the
  lossless summary, length-independent `Evaluate`, and the field map.
- `tests/Ui.Tests/Em/LineSolverServiceTests.cs` — All 12 canonical structures, Goal Seek convergence
  (`< 0.1 Ω` preserving etch delta), RSS/worst-case sensitivity ordering, `.ctech` stackup import,
  quarter-wave via-stub check, Touchstone/CSV export, the etch factor, field-solution reuse across a
  length change, the setup file, and a parameter sweep.
- `tests/Ui.Tests/Render/LineCrossSectionRendererTests.cs` — Headless Skia PNG generation (Light & Dark).
- `tests/Firewall.Tests` — Full UI firewall & user-facing text gate verification.

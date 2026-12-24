# The Line Calculator's field solver — architecture and physics

## 1. Purpose

`src/Engine/Mom/LineSolver` is a 2D boundary-element solver for a transmission line's cross-section. **Tools ▸ Line Calculator**
is its window. It computes characteristic and modal impedances, effective permittivity, delay, per-unit-length `RLGC(f)`,
conductor and dielectric attenuation, and single-ended or mixed-mode S-parameters.

The window shows two answers for a line: this solve, and the closed-form model the schematic component simulates by. Both are
kept because they answer different questions. The solve sees the coat, a second layer, the etch and the metal's thickness as they
are; the model includes a microstrip's dispersion, which a quasi-static solve does not, and is what a simulation will give.

---

## 2. Layer Separation & UI Firewall

All computation, document modeling, and 2D drawing live strictly **below the UI firewall** so the
solver can be reused identically by the desktop UI and by automated tests:

| Layer / Project | Responsibility | Key Types |
| :--- | :--- | :--- |
| **`src/RfCore`** | Mixed-mode 4-port S-parameter algebra | `RFNetwork.SingleEndedToMixedMode`, `MixedModeToSingleEnded`, `DifferentialPortPairing`, `MixedMode4Port` |
| **`src/Engine/Mom/LineSolver`** | Pure numerical 2D BEM, Green's functions, dispersion, roughness, 2D PEEC internal impedance | `CrossSectionBemSolver`, `ParallelPlateGreen2D`, `InternalImpedance2D`, `DispersiveDielectric`, `RoughnessSpec`, `FaceRoughness` |
| **`src/Design/Layout/Em`** | The lines offered, their cross-sections from the same boxes the formulas read, the board's variations, synthesis on either answer, tolerance | `LineCalcElement`, `LineCrossSection`, `LineBoardDetails` |
| **`src/Render/Renderers`** | The cross-section drawn with its dimensions, or its electric field | `LineCrossSectionRenderer` |
| **`src/Ui`** | The window, its view model, the drawing's host and the plot | `LineCalcWindow`, `LineCalcViewModel`, `LineCrossSectionCanvas` |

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

- **Conformal solder mask (`DielectricPolygon`)**: a closed polygon following the metal, one thickness everywhere, is
  meshed along non-ground, non-slab boundary edges with permittivity contrast
  $K = (\varepsilon_1 - \varepsilon_2)/(\varepsilon_1 + \varepsilon_2)$ probed consistently against
  segment outward normals.
- **An open board with no ground under it** ends in air at its lowest slab's bottom, which is meshed as an interface like any
  other. Without it the board would go on downwards for ever.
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

**A finish** (`SurfaceFinish`) replaces the surface impedance of the top and the sides, the foot keeping the bare metal's. Each plated layer transforms the impedance under it,
$Z \leftarrow \eta\,(Z + \eta\tanh\gamma t)/(\eta + Z\tanh\gamma t)$ from the copper outwards, so a layer thin against its skin depth is not there and a thick one is a solid conductor of that metal.
The outline includes the plating; the low-frequency solve takes one conductivity with the same DC resistance. The layers are non-magnetic.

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

More than two conductors (a line beside its neighbour) take `CrossSectionBemSolver.ChainS` instead: the matrix exponential of the line's own Z and Y, by its series over a short piece and
repeated squaring. Lines between two planes in one dielectric have equal lossless modes, so their modal basis is arbitrary, and a loss that is not diagonal in it would be dropped.

### 3.8 A shield

A lid over an open board is `TopGround`, with an air slab under it. With a plane under the line this is the parallel-plate Green's function; with none the single image is the lid's. The dielectric's
interface is meshed out to four plate spacings when the lid is nearer than the ground. `ShieldRows` finds the height for a 1 % change of impedance from `QuickImpedance`, by interpolation on the
logarithms of the change and the height. A finite-difference solve of the default microstrip (H 1.6 mm, W 2.9 mm, εr 4.4) has −14 % to −16 % at 2 mm and −1.1 % at 11.4 mm, against −14.3 % and −1 % here.

---

A pair's even and odd numbers are the symmetric average of its two strips' own terms, the convention of
`BroadsideCoupledPair`, so that a stacked pair on an open board reads as its component does. A pair of like strips is unchanged by it.
The S-parameters are formed from the true modes.

---

### 3.7 The field drawn

`ComputeFieldMap` sums the solved charges' own kernels on a grid. H is not solved separately: with the current on the metal's surface, A_z is in
proportion to the potential of the same metal in air, so H is that field turned by 90° for a current out of the page. The map's scale is its own,
so |H| is relative. It does not show the field inside the metal, nor the lower frequencies where the current fills it.

---

## 4. Synthesis

`LineCalcElement.Field.cs` finds the root of the field answer itself, starting from the dimensions the model's synthesis gives:
one dimension by a bracketed secant in ln Z against ln x, two dimensions by Broyden on ln √(Ze·Zo) and ln(Ze/Zo). The length then follows
from the phase, which is in proportion to it. An offset passes through zero, so it is searched linearly.

A new line is a `LineCalcElement` with a `SectionCore`; the window, the drawing, synthesis, the sweep and the tolerances need
nothing else.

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
and [C(f)].

The etch is given as how much narrower the metal is at its top, both sides together; W is the width at the foot.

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
- `tests/Ui.Tests/Em/TransmissionLineCalcTests.cs` — the board with no ground against an outside finite-difference solve, every line's
  field answer against its component's model, field synthesis on a coated, etched and rough board, and the window.
- `tests/Ui.Tests/Em/LineShieldFinishCrosstalkTests.cs` — a shield against the stripline it makes and against none, a finish against bare copper and its own solid metal, a line and its
  neighbour against the coupled pair, and two pairs far apart against one.
- `tests/Ui.Tests/Render/LineCrossSectionRendererTests.cs` — every cross-section drawn with the dimensions typed.
- `tests/Firewall.Tests` — Full UI firewall & user-facing text gate verification.

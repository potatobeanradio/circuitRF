# Measurements — Design

Status: implemented — measurements evaluate end-to-end on a UI run: both cube-reference notations
(accessor and bracket), composition, units, run wiring, and the `.cnl` round-trip all work. The
remaining pieces are the **MEAS authoring component** (creating measurements from the schematic UI —
see `docs/skills/adding-a-library-component.md`) and CLI evaluation. This doc is the reference for the
measurement system end to end.

Read with: `data-model.md` + `src/Core/Data/CLAUDE.md` (the DataSet/DataCube the engine returns and
measurements consume), `data-display.md` (how result `.npy` files become plottable data sources),
`parametric-sweep-ux.md` (swept cubes the measurements address), and `analysis-cards-ui.md` (where the
analyses a measurement references come from).

## What a measurement is

A **measurement** is a named post-processing equation evaluated over a run's analysis results. It is
*not* a circuit element — it draws no current and stamps nothing. It is cube algebra: `PAE = ...`,
`Gain = dB(HB1.V("out", 1, All) / ...)`, etc. The result is a `DataCube` added to the run's output and
plottable like any other trace. Measurements are the RF engineer's "equations" pane: derived figures
of merit computed once the analyses have produced their cubes.

Measurements compose: each is evaluated in declaration order and may reference earlier measurements by
name, so a complex figure of merit can be built from intermediate ones.

## Referencing analysis cubes (two notations)

A measurement pulls values out of an analysis's result cubes. There are **two equivalent notations**
for doing that — they produce identical results and may be mixed freely in one equation. Pick whichever
fits how you are working.

### 1. Accessor — name-keyed: `HB1.V("Vout", 1, All)`

You name what you care about. The first argument is the **node** (for `V`) or **branch** (for `I`) by
its label; the remaining arguments are positional — harmonic index, then any sweep axes. Omitted
trailing axes default to `All` (keep the whole axis).

```
Gain_dB = dB( HB1.V("Vout", 1, All) / HB1.V("Vin", 1, All) )
Idc     = DC1.I("Iout")                      # no-sweep DC → a scalar
```

- `HB1.V("Vout")` — node Vout, all harmonics, all sweep points.
- `HB1.V("Vout", 1)` — node Vout, fundamental, all sweep points (trailing `All` implied).
- `HB1.I("M1:d", 1, All)` — device-port branch current, fundamental, swept.

**Why use it:** it is **order-independent and durable.** You name only the node/branch and the
harmonic; the engine locates each axis by name, so adding or reordering sweep axes does not break the
expression. This is the right choice for measurements you author by hand and keep — figures of merit
that should survive sweep changes and re-runs.

**Two-tone (mixIndex).** In a two-tone HB run the spectral axis is `mixIndex`, not `harmonic`, and its
members are labelled by their integer mix-product pair `"(k₁,k₂)"`. The accessor's spectral argument
accepts that **label string** — resolved against the axis labels by `Evaluator.ResolveSpectralArg` →
`ResolvePin` — so you address a product by its tag rather than an opaque grid index:

```
IMD2 = dB( HB1.V("Vout", "(1,-1)") ) - dB( HB1.V("Vout", "(1,0)") )   # IM2 (f₁−f₂) rel. carrier, dBc
IMD3 = dB( HB1.V("Vout", "(2,-1)") ) - dB( HB1.V("Vout", "(1,0)") )   # lower IM3 (2f₁−f₂), dBc
```

Because the accessor keeps swept axes automatically, the **same** expression evaluates whether or not the
HB is wrapped in a Pin sweep — a single value with no sweep, a curve over Pin with one. That
sweep-agnostic behaviour is the main reason to prefer the accessor for two-tone IMD figures of merit (the
Pin sweep is often added later). The positional bracket equivalent is `HB1.V[:, "Vout", "(1,-1)"]` **with**
a Pin sweep (3 axes) but `HB1.V["Vout", "(1,-1)"]` **without** (2 axes) — both correct, but the token count
must track the cube's axis count, so a bracket expression breaks when the sweep is added or removed.

### 2. Bracket — positional: `HB1.V[:, "Vout", 1]`

You write **one token per cube axis, in cube-axis order** (numpy-style):

- `:` keeps the axis whole (it stays in the result).
- A name (`"Vout"`) or integer (`0`) **fixes** the axis to a single value and drops it.
- `a:b` keeps a sub-range (end-exclusive, same as C# `Range`).
- All axes fixed → a scalar (`DC1.I["Iout"]`).
- `~` (the trace card's *family* marker) is rejected with a clear error — a measurement has no curve
  families; use `:` to keep an axis.

```
Pout_W = 0.5 * real( HB1.V[:, "Vout", 1] * conj(HB1.I[:, "Iout", 1]) )
```
Here the cube is `[sweep, node, harmonic]`: `:` keeps the sweep, `"Vout"`/`"Iout"` fix the node/branch,
`1` fixes the fundamental → a swept 1-D result (one Pout per sweep point).

**Why use it:** it is **exactly what the trace card shows.** When you dial in a trace in the Plot
Inspector, the card writes the correct bracket expression for you — it always gets the axis order and
the labels right. Copy that string straight into a measurement and it works, with no need to remember
the accessor's argument order. This is the fast path for **exploration** and for **reusing a plot you
have already set up.**

The catch: brackets are **positional**, so they are tied to the cube's current axis order. If you later
add an outer parametric sweep, a hand-edited bracket can address the wrong axis (the accessor would
not). So: prefer the **accessor** for durable hand-authored measurements; reach for the **bracket** when
copy-pasting from a trace you already have on screen.

### 3. Pinning an axis by NAME: `at(x, "axis", index)`

The accessor keeps every sweep axis by name, but **fixing** one is positional in both notations above —
so a reference value ("the first drive point") is the one thing that still breaks when a sweep is added.
`at` closes that gap: it pins ONE axis of any cube-valued expression **by name** and keeps the rest.

```
trans_phase = phase( HB1.V("Vout", 1) )
AMPM        = trans_phase - at(trans_phase, "Pin", 0)
```

That pair is **one text at any sweep depth**:

| Run | `trans_phase` | `at(trans_phase, "Pin", 0)` | `AMPM` |
|---|---|---|---|
| Pin swept | `[Pin]` | a single number | `[Pin]`, first point 0 |
| RFfreq × Pin swept | `[RFfreq, Pin]` | `[RFfreq]` — **one reference per frequency** | `[RFfreq, Pin]`, each row starts at 0 |

The second row is the point: `at` **keeps** RFfreq, and cube arithmetic broadcasts by axis name, so the
subtraction lines each curve up with its own first point instead of one global number. Written
positionally the same reference is `HB1.V("Vout", 1, 0)` with one sweep and `HB1.V("Vout", 1, All, 0)`
with two — and the bracket form is `HB1.V[0, "Vout", 1]` / `HB1.V[0, 0, "Vout", 1]`.

- **Negative index counts from the end**: `at(x, "Pin", -1)` is the last drive point, `-2` the one
  before it. "Referenced to the top of the sweep" should not require knowing the sweep length.
- Works on **any** cube-valued expression, not just an accessor — a bracket slice, an earlier
  measurement by name, an arithmetic result.
- **Deliberately strict.** A value with no such axis is an error naming the axes that *do* exist; a
  scalar argument is an error too. Silently returning the value unchanged would make a mistyped axis
  name — or a sweep that is switched off — read as "AM-PM is identically zero", which is the exact
  failure mode this function exists to remove.

> **Related trap, worth knowing.** Extra *accessor* arguments are silently ignored (the sweep loop is
> bounded by the cube's actual sweep count). So `HB1.V("Vout", 1, All, 0)` — correct with an outer
> RFfreq sweep — quietly means "**all** Pin points" when that sweep is absent, and the measurement
> comes out identically 0 with no error anywhere. The bracket form errors instead ("expected 4 axis
> tokens, got 3"), which is the safer failure. `at` has neither problem.

### 3a. One point by its VALUE: `value_at(x, v [, "axis"])`

`at` names a position, which is a different point as soon as the sweep changes. `value_at` names the
value: `value_at(dB(SP1.S(2,1)), 2.45GHz)` is the gain at 2.45 GHz on any grid that reaches it. Axis
`freq` unless named, then a rank-1 cube's only one. A grid point (to `max_over`'s 1e-9 relative edge
tolerance) is read off; otherwise linear interpolation between the two neighbours, as a complex number
when the cube is complex. Every other axis is kept. A value outside the axis is refused with its extent,
never extrapolated. Implemented in `Evaluator.Reductions.cs` and listed in `AxisFunctions`, so a trace
expression evaluates it over whole cubes. Gate: `tests/Core.Tests/Expressions/ValueAtTests.cs`.

### S-parameters: `i`/`j` are 1-based port numbers (both notations)

An S-parameter cube has axes `[freq, i, j]` (plus a leading sweep axis when swept), where `i` is the
response port and `j` the drive port. On **these two axes the index is the port number, 1-based** — the
way RF engineers name S-parameters — in both notations:

```
s21    = SP1.S(2, 1)         # accessor: S21 over frequency
s21_db = dB( SP1.S[:, 2, 1] ) # bracket:  S21, freq kept (:), ports fixed
s11    = SP1.S[:, 1, 1]       # S11
```

`SP1.S(i, j)` and `SP1.S[:, i, j]` are equivalent and both give Sij. `SP1.S[:, 2, 1]` is **S21**, not
"row 2, column 1 by zero-based index." Only `i`/`j` carry port numbers; `freq`, sweep, harmonic, and
node/branch axes are unchanged (`:` keeps them, integers index 0-based, names fix labeled axes). A port
outside `1..nPorts` is a clear error listing the available ports. For a swept S cube the leading sweep
axis stays 0-based positional — `SP1.S[0, :, 2, 1]` is S21 at the first sweep point.

> **Multi-`:` note.** In a measurement every `:` axis is *kept* — `HB1.V[:, :, 1]` is a 2-D `[sweep,
> node]` result. The trace card reads a second `:` as a *family of curves*; that family concept does not
> exist in measurement algebra, so the same string means "keep both axes" here. Single-`:` specs (the
> common copy/paste case) mean the same thing in both places.

The shared shorthand grammar is documented in `docs/design/trace-card.md` §5.

### Port ranges: a sub-matrix by port number

`SP1.S(3:4, 3:4)` is ports 3 to 4 of the S cube as a matrix of its own: every other axis kept, `i`/`j`
holding the selected ports renumbered 1…k (labels carried), so a measurement holding it is read back
as `DUT_2(2, 1)` — the bench's S43. `lo:hi` is port NUMBERS, both ends included, and selects the ports
the axis has inside it (Terms 1, 2, 9, 10 give `S(9:10, 9:10)` as a 2-port); a plain number on one side
pins that port. It is a `PortRangeExpr` argument (`Parser.ParseCallArg`) and is evaluated only as an
argument of a port matrix — `Analysis.X(…)` where `X` has `i` and `j`, or a name in scope holding such a
cube (`Evaluator.PortBlock.cs`). Anywhere else it is refused (`measure.ports.range-misplaced`).

**The bracket form refuses a range on `i`/`j`** (`measure.ports.bracket-range`). Brackets count positions
from 0 with the end excluded while a pinned `i`/`j` is a port number, so `SP1.S[:, 1:2, 1:2]` meant port 2
alone. The Data Display and `plot --trace` rewrite `Name(i, j)` on a port-matrix cube to
`Name[:, …, i, j]` before parsing (`PortPairSpelling`), so the card shows its port rows pinned.

### WSProbe: the reference document's derived metrics

A run carrying a `WSProbe` adds the `wsp` matrix cube, six default cubes per probe and the
`__WspProbes` label ↔ idx metadata (`stability-wsprobe.md` §3), reachable through the accessors
`SP1.wsp`, `SP1.wsp(r, c)`, `SP1.idx("GATE")` and `SP1.H0("GATE")` … `SP1.F("GATE")`.

Everything the reference document derives from **one** probe's block of that matrix is a built-in of
the expression engine, under the document's own name and argument order — the full table is in
`stability-wsprobe.md` §5.2, and `expressions.md` §7 lists the names. They are **derived metrics**,
not scripts, and they are available in a `measure` line and in the Data Display alike:

```
measure zg    = wsp_ZG(SP1.wsp, SP1.idx("GATE"))            # Ω over freq, Eq. 67
measure Yred  = wsp_yparam(SP1.wsp, SP1.idx("GATE"))        # {freq, i, j}, Eq. 44
measure lg    = wsp_loopgain(Yred, "REV", 50)               # Eq. 97
measure fosc  = wsp_unstable_freq_kurokawa(SP1.Y0("GATE"))  # {n} Hz, Eq. 108 — possibly empty
measure cpar  = y_to_pc(SP1.Y0("GATE"))                     # FARADS, not the document's picofarads
```

Three shapes come out of them and they follow the rules above: a reduction is `{…, freq, i, j}` with
`i`/`j` the **1-based port numbers** of the reduced two-port (the same shape an `S` cube has, so the
network-parameter paths accept it), a per-frequency quantity is `{…, freq}`, and the Kurokawa search
returns a `{n}` list of frequencies which is **empty** when none was sampled. `GainDEFs` returns
`{…, freq, gaindef}` with the labelled axis `GT_dB`, `GP_dB`, `GA_dB`, `Gmax_dB` — pick one with
`at(...)`, exactly as any other labelled axis.

`wsp_unstable_freq_kurokawa` and `enc` refuse swept data rather than guessing a shape for it; the
refusal names `at(...)` as the way to pin the sweep first. A misspelled probe label lists the probes
present.

The six **stability-margin** metrics — `wsp_rY`, `wsp_iY`, `wsp_rH`, `wsp_iH`, `wsp_SM_Y0`,
`wsp_SM_H0` — and `wsp_stability_margin` (their pairwise minimum) return **Real** `{…, freq}` cubes
in `[0, 1]`; `wsp_sm_z(ZG, ZL)` / `wsp_sm_y(YG, YL)` take the margin of any two same-shaped
immittance cubes, which is how a `Z_in` from a plain S-parameter source gets one. Read them in dB
with the ordinary `dB(...)` — `20·log10`, so a conjugate-matched node reads −6 dB and a node with
positive resistance on both sides never reads below −12 dB (`stability-wsprobe.md` §9).
Under mismatch, `wsp_loadpull_margin` returns `{…, gS, gL, freq, env}` and
`wsp_loadpull_margin_env` the collapsed `{…, gS, gL, item}`; `wsp_loadpull_ndf` returns the Complex
NDF locus and `wsp_loadpull_ndf_enc` the Real encirclement count. The pairs are two functions rather
than one because a cube is single-kind and the two answers of each pair differ in rank or kind.

### 3b. Field measurements over a fields analysis (brief-sar-10)

`B1pMean(F1, "brain")`, `psSAR(F1, 10)` and five more read a `type=fields` analysis's recombined field by the analysis's name,
each one Real, per watt as the analysis normalises; the recombined field is held open for the measurements and goals of the
evaluation that produced it and computed only where one asks (`sar.md` §12, `expressions.md` §7). `RealizedGainDbi(F1)` and five more read its far field the
same way, each the cube of its name (`sar.md` §11.11).

### 4. Reductions over an axis, and the statistics of a sample

`Evaluator.Reductions.cs`. Every reduction takes `f(x [, fixed…] [, lo, hi] [, "axis"])`: the axis defaults to
**`trial`** (a Monte Carlo or yield run's, `yield.md` §8), then `freq`, then a rank-1 cube's only axis; `lo, hi`
keep the points whose axis value lies in the range (inclusive to a relative 1e-9); the axis is reduced away and
every other axis kept, so a swept run gives one value per sweep point. Real values only — a complex cube is
refused, naming `dB`/`mag`/`real`.

| Function | Value | NaN |
|---|---|---|
| `max_over`, `min_over` | the band worst case (the spec check) | **propagates** — a bad grid point is never hidden |
| `mean_over`, `median_over`, `std_over` (n − 1) | in the operand's unit | skipped |
| `pctl_over(x, p)` | p from 0 to 100, linear between order statistics at rank (n − 1)·p/100 | skipped |
| `skew_over`, `kurt_over` | moment coefficients m₃/m₂^{3/2} and m₄/m₂² − 3 (divisor n, not bias-adjusted) | skipped |
| `yield_over(cond)` | fraction of non-zero values | skipped |
| `cpk(x, lo, hi)` | min((hi − μ)/3σ, (μ − lo)/3σ) over the limits given; either may be `"none"` | skipped |
| `sigma_to(x, limit)` | (limit − μ)/σ | skipped |

**A NaN is a missing value to the statistics** — over trials it is a trial that did not evaluate — so they skip it
(`SampleStatistics`, `src/Core/Expressions`; in Core rather than `src/Engine/Statistics` because the evaluator may
not reference the numeric layer).

**Four build a new axis** from a rank-1 operand (anything else is refused, naming its axes):
`histogram(x, bins[, lo, hi][, "count"|"percent"])` — counts over a `bin` axis of centres (equal widths over
[lo, hi] or the values' extent; a bin holds its lower edge, the last its upper), or with `"percent"` each bin's share
of every present value in percent (unit `%`); `cdf(x)` — a `value` axis of the sorted present values against i/n (over several axes, one curve per point of the others along the named or last axis, on one shared `value` axis of at most 1,024 points);
`normq(x)` — the normal probability plot: the same `value` axis against Φ⁻¹ of Blom's plotting position
(i − 3/8)/(n + 1/4), so a Gaussian sample is a straight line; `yield_sens(pass, x, bins)` — per bin of x, the fraction
of trials with a non-zero pass (NaN for an empty bin), counting only trials where both are present. Φ⁻¹ is
`NormalDistribution` in `src/Core/Expressions`, which `Engine.Statistics.SpecialFunctions` forwards to.

**Companions.** What an axis-building call has to say beyond one cube — the bin `width`, the per-bin `count` of
`yield_sens` — it leaves in `Evaluator.TakeCompanions()`, and `MeasurementEvaluator` stores each beside the
measurement as `<name>:<companion>` (a `measure H = histogram(…)` line yields `H` and `H:width`).

**Comparisons and logic over cubes.** `<`, `<=`, `>`, `>=`, `==`, `!=` with a cube on either side are taken element
by element, broadcast as arithmetic is, and give a real cube of 1 and 0 (a NaN element stays NaN); `&&`, `||` and
`!` with a cube take non-zero as true and do not short-circuit. A scalar comparison is unchanged.

These are ordinary functions, so they work in `measure` lines and in goals. A goal written over the spread of a
run's trials is legal, and each evaluation of it costs a Monte Carlo run (`reference statistics` says so).

### 5. Time-domain functions over a transient's waveforms (brief TRN-5)

`Evaluator.TimeDomain.cs`. `rise`, `fall`, `overshoot`, `undershoot`, `settle`, `period`, `frequency`, `tmin`, `tmax`,
`avg`, `rms`, `fft`, `fft_power` and `thd` read a real waveform along a cube's `time` axis and keep every other axis;
`value_at(x, t)` reads one instant (its default axis is `freq`, then `time`). Each is listed with `AxisFunctions` for a
trace's whole-cube evaluation. `fft` returns a `harmonic` axis shaped and scaled as a harmonic-balance spectrum, so one
trace plots either; `fft_power` is HB's `Pprobe_W`. A value with no `time` axis is refused naming the function, and `check`
says so first for a measure written over an S-parameter, DC or HB result (`TimeDomainUse`). Definitions:
`docs/design/transient.md` §8. Gates: `tests/Core.Tests/Expressions/TimeDomainFunctionsTests.cs` (closed forms),
`tests/Engine.Tests/Transient/TransientMeasurementTests.cs` (against HB).

### 6. S-parameter data in time: `impulse`, `step`, `tdr`, `timegate`

`Evaluator.SParamTime.cs`. Each reads complex data along a uniform `freq` axis and keeps every other axis; `impulse`,
`step` and `tdr` put a `time` axis (`tdr`: `distance`, given a velocity factor) where `freq` was, and `timegate` returns
the data over its own `freq`. They are listed with `AxisFunctions`, so a trace evaluates them over whole cubes, and
`circuitrf plot file.s2p --trace "cube=tdr(S, 1)"` draws one with no further CLI code. They are **not** time-domain
functions in `TimeDomainFunctions`' sense — they take frequency data — but three of them make a waveform, so `TimeDomainUse`
(`check`) skips a waveform argument that calls `impulse`, `step` or `tdr`, and a measurement defined by one
(`Evaluator.MakesTimeAxis`): `tmax(impulse(SP1.S(2, 1)))` is the delay, not a misuse.

- **Low-pass** (default): a grid starting at DC or one step above it; the spectrum is extended as its conjugate, so the
  response is real. A missing DC is a + b·f² through the first two points, (4·Re x(Δf) − Re x(2Δf))/3, Im = 0 — Re x is
  even in f. (The causality check in `TouchstoneHealth` takes Re x(Δf) instead; it measures pre-cursor energy, which DC
  hardly moves, while a step is offset by the whole DC error.) **Band-pass**: any uniform grid, |envelope| only.
- **Window:** Kaiser, `KaiserWindow` in `src/RfCore/Numerics` (shared with `ModulatedSignal`'s interpolator, which is
  bit-identical through it), β = `Evaluator.TimeDomainDefaultBeta` = 6; half of it from DC in low-pass, all of it over
  the band in band-pass. FFT length the power of two ≥ 8× the spectrum's points (`RfCore.Signals.Fft`, radix 2). Time
  runs over −T/2 … T/2, T = 1/Δf. An impulse is divided by the window's sum over the two-sided spectrum (a constant 1
  peaks at 1); the step is the running sum of the unscaled impulse over the FFT length, which ends at the DC value.
- **`tdr`**: Z0·(1 + ρ)/(1 − ρ), ρ the step. `tdr(S, port)` reads the run's S cube through `ReadSNetwork` (owner,
  Z0), takes S[port, port] at the port's own reference, renormalised to its real part when it is complex, per sweep
  slice; `tdr(Γ, Z0)` takes the reference as an argument, and `tdr(Γ)` is refused rather than assumed 50 Ω. `vf` > 1
  is ε_eff (vf = 1/√ε_eff).
- **`timegate`**: window, inverse FFT, gate, FFT, divide by the window. The gate is 1 on [t1, t2] and a half cosine
  4/B wide beyond each end (B = 2·f_max low-pass, f_max − f_min band-pass, about the main lobe of a β = 6 impulse), so a
  gate over −T/2 … T/2 is the identity to round-off.
- **Refusals** (coded): `measure.time-domain.operand`, `.grid-short`, `.grid`, `.harmonic`, `.gate`, `.mode`,
  `.argument`, `.reference`.

Gate: `tests/Core.Tests/Expressions/TimeDomainSParameterTests.cs` (a line section's TDR, a delay's impulse, an RC
step, a gated DUT beside a fixture, the refusals, and `check`'s reading).

## Current state (honest inventory)

What works (end-to-end on a UI run):
- **`Measurement` model** (`name`, `expression`, `unit`) on `TestBench.Measurements` (Core.Design).
- **`.cnl` round-trip:** `CnlWriter` emits `measure Name = expr [unit]`; `CnlReader` parses them back
  into `tb.Measurements`. Verified symmetric.
- **Engine evaluator:** `MeasurementEvaluator` (src/Engine) builds a `MeasurementContext` over the
  analysis results, injects resolved globals, evaluates each measurement in declaration order, injects
  each result so later ones compose, and adds each result cube to the DataSet.
- **`MeasurementContext`** (Core.Expressions) resolves qualified analysis accessors and optionally
  carries per-analysis linear back-solvers.
- **Run wiring:** `SchematicRunService.RunNetlist` evaluates measurements after dispatching the
  analyses and folds the results into the run's `measurements` group (see "Run wiring").
- **Both reference notations:** the name-keyed accessor and the positional bracket index (above).

What remains:
- **Authoring (planned):** there is no way to create a measurement in the schematic UI yet —
  `tb.Measurements` is populated only via the `.cnl` `measure` lines today. The plan is a **MEAS
  Library component** (below); the vestigial `SchematicEditModel.Measurements` list is superseded by it.
- ~~CLI evaluation~~ — **done**: `Cli hb` evaluates the `measure` lines exactly as the GUI does and
  prints each result cube (root `CLAUDE.md` §Build/test/run). Verified 2026-08-19.
- **Lazy node back-solve:** see v1 limitations.

## Evaluation pipeline

`MeasurementEvaluator.EvaluateInto(ds)` does the following, in order:

1. Build a `MeasurementContext` over the run's analysis results (a name → `DataSet` map) plus optional
   back-solvers.
2. Create a `globals` scope and inject every resolved global (the VAR variables, from
   `ElaboratedNetlist.ResolvedGlobals`) so measurements can reference them by name. Each swept variable
   overrides its scalar with its axis cube. Each global derived from a swept one is evaluated at every point
   of its sweeps and overrides its scalar with that cube (see **Swept variables** below).
3. Create a child `measurements` scope. For each measurement in declaration order: evaluate its
   expression against the context and scope, inject the result back into the scope under its name (so
   later measurements compose), and add the result cube to `ds` (scalars are wrapped as scalar cubes).
   The run pipeline passes a dedicated DataSet here and then folds those cubes into the run's
   `measurements` group (see Run wiring).

The expression surface (the evaluator is the source of truth) includes qualified cube accessors such
as `HB1.V("n_drain", 1, All)`, `HB1.I("M1:d", 1, All)`, element-wise cube arithmetic that broadcasts
over `DataCube`s, the element-wise helpers `conj`, `real`, `imag`, `mag`, `phase`, `dB`, `dB10`,
`dBm`, `log10`, `ln`, `sqrt`, and the one-argument maths functions. Cubes are referenced by either the
name-keyed accessor or the positional bracket index — see **Referencing analysis cubes (two notations)**
above for both forms and when to use each.

**The one-argument maths functions take a cube element by element** (2026-11-12, `src/Core/RESOLVED.md`):
`sin cos tan asin acos atan sinh cosh tanh exp floor ceil round int`, as `^` and `pow` broadcast. The axes
are kept, a Real cube stays Real and a Complex one Complex, and NaN stays NaN. Each element is its number
form's result. `conj` and `sign` take a Real cube too. `imag`, `phase` and `phase_rad` still refuse one: a
Real cube is often a complex quantity already reduced (`log` of a cube is ln|z|), and reading 0 or 180 there
would be a wrong answer with no error. `sqrt` has its own rule (2026-09-15): on a Real cube it stays Real
unless an element is negative, which promotes the cube to Complex, matching `Value.Pow`'s own rule for a
negative base so the two spellings cannot disagree. `atan2`, `min`, `max`, `polar` and `complex` take
scalars only, and so does the condition of `if` and `?:`.

**`freq` is the run's own frequency axis**, injected into measurement scope as a 1-D cube (2026-09-22,
`src/Engine/RESOLVED.md`) — so a measurement that needs ω can be written directly: an earlier
measurement publishing a reactance in ohms can be divided, `Lval = Xm / (2*pi*freq)`, for one henry
per frequency. It is a cube rather than a scalar for the same reason a swept variable is: it broadcast-aligns by axis name and values
with the analysis cubes it is used alongside. The name is the same reserved `freq` the engine injects
per stamping frequency into a component-value scope (`expressions.md` §3), so a user variable still
may not shadow it.

It is injected only when the run's results agree on ONE frequency grid. With none (a DC-only run) or
with two analyses on different grids, `freq` stays unresolved and the measurement's error names the
reason rather than leaving a bare "Unresolved name" — picking one of two grids would produce a
plausible cube computed against the wrong frequencies.

**There is still no accessor for a cube's own axis VALUES in general** — nothing yields a `harmonic`
or `gS` vector — so `freq` is the one axis a measurement can read back.

**Branch-current accessor** (`brief-unify-i-cube-engine`, 2026-06-18) — `HB1.I("branchName", ...)` pins
the `branch` axis of the single `I` cube, exactly mirroring `HB1.V("nodeName", ...)` for the `node`
axis. Branch labels are device-port paths (`"M1:d"`, `"M1:g"`) or IProbe names (`"Ids"`). `HB1.I("name",
k)` pins harmonic k; `HB1.I("name", k, All)` slices over sweep; `HB1.I` (bare) returns the whole
`[branch, harmonic]` cube. Unknown branch names throw with an "Available:" list. Two-tone `I` uses
`[branch, mixIndex]`; IProbe two-tone back-solve is deferred (no `__ProbeBranches` in two-tone DataSets).

## Run wiring

After `SchematicRunService.RunNetlist` dispatches the analyses, it assembles **one grouped DataSet** for
the whole run: a group per analysis (keyed by the analysis's results name) plus a `measurements` group.
When `tb.Measurements` is non-empty and at least one analysis produced a result, it builds a
name → `DataSet` map from the per-analysis results, calls `EvaluateInto(measDs)` on a fresh DataSet, then
folds those cubes into the run DataSet's `measurements` group. A failing measurement is caught and
surfaced as a run note rather than failing the whole run.

The whole run is one dataset, so a measurement is in scope no matter which group holds it — there is no
per-analysis attachment and no cube duplication. The measurement reads any analysis by name
(`HB1.V(...)`) and its result lives once in the `measurements` group. `RunResultsWriter` writes the
grouped DataSet as a single `results/<schematicKey>/run.npy`; in the Data Display the measurements appear
under a `measurements` group alongside the analyses and plot like any trace (addressed
`measurements.Name`).

## Reference contract

A measurement references an analysis by the **name it appears under in the results** — the name shown
in the data-source tree. For a plain analysis that is the analysis name; for a parametric-sweep chain
it is the base analysis name the cube is produced under. Qualified access then reads from that
analysis's cubes (e.g. `HB1.V("out", 1, All)`). Resolved globals (VAR variables) are in scope by name,
and earlier measurements are in scope by name. Referencing an unknown analysis raises an error naming
the available analyses; the run reports it as a measurement note and continues.

**Swept variables** (`brief-measurement-swept-variable`, 2026-06-18) — a global variable that is also
a parametric-sweep axis is injected as a 1-D cube (one element per sweep point) rather than a scalar,
so `Pin_avail_dBm = Pin` over a 10-point `Pin` sweep yields a 10-element result cube that plots as a
curve. The cube's axis has the same name and values as the `Pin` axis in the swept analysis results, so
it broadcast-aligns with swept analysis data (e.g. `Gain = dB(HB1.V("out",1,All)) - Pin` resolves
element-wise without a shape error). A non-swept global stays a scalar. If a sweep is disabled/collapsed
and its axis is absent from the results, the variable falls back to its scalar global value. This
override applies for the duration of measurement evaluation only. A global **derived** from a swept one
(`y = 2*x`, through other globals and user-function bodies) is evaluated at each sweep point exactly as the
elaborator evaluates it there: in the elaborator's global scope (every global with its expression and unit,
and the ambient `temp` where the design declares none), with the point's values bound as
`ParametricSweepEngine.PointVariable` binds them, in plain numbers, with the user functions and the trial's
draws. The values are stacked over the sweeps it depends on, in the results' axis order. So the measurement
and the circuit agree by construction, units included. A point that fails is an error naming the point, never
the nominal value.

## Authoring — the MEAS Library component (completed)

Measurements are authored with a dedicated **MEAS** Library component, built on the same archetype as
VAR: a floating annotation component with no ports, skipped from instance emission, whose parameter
rows are `name = expression [unit]` lines edited through the same multi-line text editor VAR uses. The
one difference is routing: `NetExtractor` collects a MEAS component's rows into `TestBench.Measurements`
(exactly as it collects VAR rows into `GlobalVariables`). The order of rows — and of multiple MEAS
components — is the declaration order the evaluator composes in; a duplicated measurement name is a
reported conflict, first definition kept (mirroring the VAR duplicate rule).

This component is the worked example in `docs/skills/adding-a-library-component.md` (the "annotation
component" archetype). The vestigial `SchematicEditModel.Measurements` collection is superseded by this
path and can be retired or left inert.

## v1 limitations

- **No lazy node back-solve.** The run wiring passes no back-solvers, so `V(node)` for un-probed
  linear-interior nodes is unavailable; qualified access against stored result cubes works. Wiring the
  HB/linear back-solvers through is a follow-on.
- ~~UI-run only~~ — superseded: `Cli hb` evaluates measurements too.
- **Markers on measurement traces** follow the cube-bound trace rules (no network markers).

## Key files

- `src/Core/Design/TestBench.cs` — `Measurements` list; `Measurement` model lives alongside the design
  types (`Variable.cs` is the structural twin).
- `src/Engine/MeasurementEvaluator.cs` — evaluation, scope chain, result-cube emission (`EvaluateInto`).
- `src/Core/Expressions/MeasurementContext.cs` — analysis-result resolution + optional back-solvers.
- `src/Core/Expressions/Evaluator.cs` — `EvalAt` (the `at` axis pin); `src/RfCore/Data/DataCube.cs` —
  `At(axisName, index)` and the name-based broadcast (`ElementWise`/`UnionAxes`) it relies on.
- `src/Core/Netlist/CnlWriter.cs` / `CnlReader.cs` — `measure` line round-trip.
- `src/Ui/Schematic/SchematicRunService.cs` — run wiring: grouped-DataSet assembly + `measurements` group.
- `src/Design/Schematic/NetExtractor.cs` — (planned) MEAS-component row collection into `tb.Measurements`,
  mirroring the VAR → `GlobalVariables` path.
- `src/Ui/Schematic/RunResultsWriter.cs` — writes the run's one grouped `run.npy` (measurements group included).

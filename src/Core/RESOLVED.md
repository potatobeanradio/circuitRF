# src/Core — resolved briefs (detail, off the CLAUDE.md growth path)

`src/Core/CLAUDE.md` was archived to `src/Core/HISTORY.md` once already (see that file's own note).
Going forward, a completed brief's detail lands here instead — one `##` section per brief, sparingly,
only for findings that are still true, still surprising, and would cost someone real time to
rediscover. Mirrors `src/Ui/DataDisplay/RESOLVED.md`'s own pattern.

## A drain fed through a line alone had no supply in harmonic balance (2026-12-31)

- A line's stamp at 0 Hz is its resonance clamp. It was imaginary, and harmonic balance's DC equations keep the real part, so an ideal supply, a line and a drain gave 0 V with no message, or a run that never
  converged. Any resistance in the way hid it, an ideal choke's 1 µΩ included. The clamp is real at γl = 0 now (`TLineModel.ClampedSinh`, `CLineModel`).
- **Not by `DcLineShorts`, as the two DC engines do it**: exact shorts make two lines in parallel a loop with no solution, and the trace temperature reads a line's DC current back through the same clamp
  (`UniformLinePinCurrent`), which has to be the one that was stamped.

## A model's equations in a narrower dual number (2026-12-29)

- **`Dual` carries sixteen gradient lanes whatever the equation needs**, and a transistor model's equations have two to four variables. Clearing and copying 144 bytes an operation was most of a harmonic-balance or
  envelope run of a composed model. `Dual4` is the same arithmetic in the same order on two vector registers, used by `CompiledSddExpr.EvalDualInto` where the equation has four variables or fewer.
- **Same results to the bit** (`NarrowDualTests`; and a three-device drive-up exported to text before and after is the same file), at a third less processor time for that run.

## A ComposedFET's drain current was under the wrong name (2026-12-28)

- **The core's port currents were keyed by the port's index into `TerminalNames`, and its terminals come in pairs.** Port 1, the drain, landed on `core:si` and port 0's own key was overwritten,
  so the I cube read zero at `core:di`. Nothing failed: a reader saw a device that conducts nothing. `ComponentModel.PortCurrentName` is virtual now and the core names both terminals of a port.
- **A loadline cannot be read off the I cube even so.** A port's current there has the charge current in it, which is not on the IV curves. The channel's own current is
  worked out from the run's intrinsic voltages (`ChannelCurrent`): the traps are held where their current averages to zero over the period, which is within 0.02 V of what HB settles on.

## A small inductance folded into the nodes made the envelope diverge (2026-12-27)

- **An automatic width step, a cross, a square bend and a miter were stamped as nodal admittances, 1/(jωL).** The envelope takes its baseband from stamps at 1 and 2 Hz, their
  value and slope. For tens of picohenries that is 4e9 S and a capacitor of 2e8 F, beside picofarads: rounding made a pole that is not in the circuit, real, faster at a
  smaller step, and there with no signal at all. It showed as "envelope step n did not converge" at a peak, which reads as a transistor driven too hard.
- **Every inductor's current is an unknown now, at every frequency, DC included** (`LumpedNetwork.Stamp`; the miter stamps its chain matrix). All entries are then constant
  or proportional to ω. A part added later must do the same: `LumpedJunctionStampTests` holds it for these.
- **To tell such a pole from a real oscillation**: run the envelope at 4, 8 and 16 times the rate and look at the growth. A real one settles to one rate in time and has a
  frequency; this one stays at 0 Hz and keeps getting faster.

## A placed SPICE file goes to ngspice as it is (2026-12-27, `docs/design/spice-models.md` §15.9)

- **Runs used the translation, exports the file.** The deck writer found placed files by walking the TestBench, which only the export passed it. It now reads
  `ElaboratedNetlist.SpiceCalls`, and the request has no TestBench to forget.
- **The value on an R, C or L line was dropped when the line also named a card** (`R1 a b rmod 1e3`): the card's own `R`, 1 by default, was used, silently. The line
  wins. Where a capacitor or inductor card states a value too, the two are a refusal, since the dialect multiplies them.
- **`T_ABS=-273.15` on a resistor card means "no noise"**, and ngspice reads it only under `ngbehavior=ps`. Without it an op-amp's output noise came out 9 times too high.
- **`ngbehavior=ps` renumbers MOS levels in included files**: 8 becomes BSIM4, 6 and 7 BSIM3v3.2, 5 an error. A BSIM3 card written `LEVEL=8` gave 2.838 V where the
  right model gives 2.963 V, with a warning about the version only. `SpiceFileText.Bsim3` turns the mode off for such a file.
- **Net names were case-sensitive in the translation.** A port declared `VO+` and written `Vo+` inside became two nets, so an op-amp's two clamp stages drove nothing. Small
  signals agreed with ngspice to 1e-6, and a current-limited output read 1.53 V, converged, where ngspice gives 0.674 V. VACASK showed it, by refusing the floating node.
  `SpiceNetCase` gives each net one spelling, expressions included. With the clamps in place that overload does not converge natively (reported as such); VACASK solves it.
- **A comment between a line and its `+` took the continuation with it.** In a copied definition a diode card lost its `RS`, and the run converged on 0.72 V for 1.35 V.
- **ngspice 47 reads no `LAPLACE`, `FREQ` or `CHEBYSHEV` source in an included file**, in any compatibility mode; `POLY(n)` it does.
- **Both deck writers left out a device equation spelled `I[p]` or `Q[p]`**, silently: they matched `I[p,w]` alone, so ngspice and VACASK gave 1 V where circuitRF gave
  0.5 V. The spellings are one regex beside the factory that reads them now, `ComponentModelFactory.RxSddEquation`.
- **ngspice and VACASK read the current of a voltage source and of nothing else** in an equation. `DeckNetlist.For` gives the deck writers a copy of the
  netlist in which a sensed SnP or Z_Port port, inductor, VCVS or delayed tone source has a 0 V source in series; the run's own netlist is left alone.
- **The same copy holds the RLC parts and Z_Port as elements both dialects have**, so neither writer has a case for them. A parallel RLC's sensed current is its inductor's
  alone, as in DC. A Z_Port that is `A + jωB` at every frequency used is exact, noise included; the frequencies are a grid plus those the analyses state.
- **A multiplier on a device that holds a voltage was dropped** by `HeldVoltages.AsCurrents`, where DC refuses it. Both refuse it now.
- Gate: `tests/Ui.Tests/Transient/SpicePassThroughTests.cs`, `SpiceSourceImportTests.S16b`.

## BUMP and BUMPS state their net counts (2026-12-26)

`InstanceNetContract` had no row for either, so a netlist line with too few or too many nets elaborated without the usual refusal. `BUMP` takes 2; `BUMPS`
takes two for each net its `Map` names, which `reference components` states as a rule, since a count would be that of the default map.

## A bump's inductance is not that of the bump by itself (2026-12-25, FC-5)

The partial inductance of a rod in space is far too high for a bump in a circuit whose lines end under its centre: 75 µm across, 60 µm high, 150 µm apart,
two 3D solvers say a ground-signal-ground joint adds −4.3 pH where such rods in the signal and grounds add 12.5. The bump replaces a length of strip with
more inductance than its own. So `BUMP` has R and only a typed L, and `BUMPS` subtracts the strip. Formulas, range and gaps: `docs/design/flip-chip.md` §6.3.

- **Subtract the strip after reducing the rods to nets.** Taken off each bump first, the matrix turns indefinite for dense arrays.
- **C uses a logarithm for its kernel.** The two-cylinder acosh is exact for one pair and gives negative eigenvalues for an array.
- **Measuring it:** two heights alone hide the sign; solve the height with no bump too. A strip drawn past the pad's edge adds its own C. With a ground plane
  below, each side needs its own reference line, since the die's line is higher over the plane. EMerge's default edge mesh is far wider than such a strip.
- **LVS cannot see two nets of a `BUMPS` exchanged**: one bump is like another to the comparison. `lvs.schematic.bumps-miswired` compares the pin names.
- **`Bump.Net` is a label's name only.** `Bumps.PinsAt` finds the pin through the copper, a second bump on the same pad included.

## Stacked pairs solved as a field, CPWCLIN, and heat over an opening (2026-12-23)

- **MBCLIN's two strips are unlike**, so its field solve stamps through its own two modes (`FieldSolvedStackedPairModel`, `CLineModel.GeneralBlocks`).
  The formula model averages them. The two answers differ for that reason, not from an error in either.
- **`GeneralModesAt` works on a copy of C.** At 0 Hz it writes to the matrix, and the solve is shared by every instance of the geometry.
- **`SideCoupledGeometry.Plane = false`** is a board over air 4·(Span + H) deep with side grounds that wide. The exact pair in air has
  k² = (b² − a²)/(c² − a²) for the even mode, and that times c²/b² for the odd, with a, b, c the distances of the strip's inner edge,
  its outer edge and the ground from the centre.
- **`TraceTemp` was silently absent over a `Cutout`.** `TraceLine.Fields` carries the solved line's waves, loss and heat path instead of the
  closed forms, which are those of a whole plane. A new model with a trace needs only `Trace`; the opening is added by the field-solved model.
- **`InstanceNetContract` had no net count for CPW, GSLIN, COAX, the side-coupled pairs or a field-solved line**, so a short net list ended in an
  index error. Its exhaustive test skips a type it cannot build from `MinimalParameters`, so a part that refuses a zero width needs its row there
  or the test says nothing about it.

## Lines solved as a field, `FieldSolve=yes` (2026-12-23)

`docs/design/planar-line-models.md` §8 has the design.

- **`FieldSolve` is a word to the elaborator** (`Elaborator.IsPlanWord`): a bare `yes` is otherwise read as a variable's name.
- **Steps, open ends and noise go by component type, not by model class**, so they needed nothing. A check on
  `is MicrostripLineModel` anywhere would silently drop them from a field-solved line.
- **SCLIN was missing from the transient refusal**, which listed the pair models by class. It asks for `ICoupledPair` now, after CLIN's own case.

## CPW, COAX, SCLIN and CPWGCLIN (2026-12-23)

The Line Calculator's last four lines without a component. `docs/design/planar-line-models.md` §7 has the models and what each was
checked against.

- **`CPW` is the engine name of the line with no plane, but "CPW" is also CPWG's instance prefix.** `CPW1` in an older schematic is a
  CPWG; the new line's prefix is `CW`.
- **Side grounds in `QuasiStaticSolver2D` are ordinary strips held at 0 V**: the pair's modes read only the first two rows of C, and Λ
  for those rows already holds the loss in the grounds.
- **A stripline pair needs one solve.** With one dielectric between the planes C is εr·C₀, so the filled solve is skipped.
- `BroadsideCoupledPair.ModesOf` is the one mode reduction for every two-strip section.

## A spiral is a network of its sides (2026-12-19)

`SPIRAL` and `OSPIRAL` used to be one series R-L with a capacitor at each end, which has one resonance where a coil of
several turns has many, so the part was wrong at every frequency above the first. `SpiralNetwork` now makes every side a
section of its own (R, L, mutual inductance to every other side and to the images, capacitance to ground, to the turns
beside it and to the escape where it crosses) and reduces them to the two terminals at each frequency. `RSPIRAL` is the
same network for a rectangular coil stated by its side lengths.

- **The inductance at low frequency is still the sum over the drawn path.** `SpiralNetworkTests` holds it, together with
  passivity and a second resonance.
- **`Ks` matters as much as `Kg`.** A turn between two others has far less capacitance to ground than a lone line. Summing
  lone-line capacitances puts the first resonance too low, and no single scale on the total serves one turn and seven.
- **The current is on both faces of the strip.** With the skin depth well under the thickness, the resistance uses two
  skin layers; one layer reads nearly twice the loss.
- **The corrections (`Kg Ks Km Ma Mb Lc Lx`) are for one set over many sizes.** Fitted with the band widened in steps, the
  set converges. Started at full bandwidth it settles on a wrong resonance.
- **Its limit** is the next resonances of a coil with many turns, where the answer depends on small capacitances.

## Decimal comma accepted in every input field (2026-09-21)

Owner report: circuitRF refuses `1,5` in its editable numeric fields, and much of the world writes
one and a half that way. Requested rule: either separator is valid **regardless of the machine's
region**, which is not the same thing as following the locale and is the reason the change is safe.

### This reversed a documented decision, deliberately

`docs/design/expressions.md` §15A and `brief-localization-groundwork.md` §6 (R-loc-3) both stated
that a comma decimal parses *nowhere, ever*, gated by a test named
`CommaDecimal_IsNeverAcceptedAsADecimalSeparator`. The argument was: a grammar cannot hold both
`if(a,b,c)` and a comma decimal, because `f(1,5)` would mean two things at once.

**That argument is correct only INSIDE the brackets.** Every separator comma in this grammar sits
inside `(…)` or `[…]` — `Parser.cs` consumes one at exactly five places, all of them within a call,
a ternary, a qualified accessor or a cube index — and `Parser.Parse` requires `Eof` after one
expression. So a comma at bracket depth 0 parses to nothing at all today; it is a hard
`ParseException`. Rewriting it therefore cannot change what any text that parses now means, which is
what makes the widening total rather than a judgement call.

Two failures fell out of the existing gate when the change landed (`1,5` and `1,5e9`), both the
intended reversal. `1.234,5` kept failing on its own — the scan rewrites it to `1.234.5` and the
PARSE refuses it, which is the behaviour wanted and worth knowing is not the scan's doing.

### Where the rule lives, and why it is one place

`NumericText.NormalizeDecimalSeparator`, in `src/Diagnostics` — the leaf project every other can
see, `WBond` included, for the same reason `Diagnostic` is there and recorded in that `.csproj`.
`Tokenizer`'s constructor runs its source through it, so every expression-valued field in the
application (schematic parameters, VARs, sweeps, measurements, SDD equations, harmonicaRF) inherits
the behaviour from one line rather than from dozens of call sites that could drift.

The rewrite is one character for one character, so every `Token.Position` still indexes the
character the user typed and parse errors still point at the right column.

### What must NOT be routed through it

A field whose own grammar separates values with commas. Three were found and left strict:

- **`.cnl`'s `Values=`** and the List-mode sweep behind it (`CnlReader.cs`, `SweepExpander`) —
  `1,2,3` is three points.
- **`WBond/ProfileCoordinateText`** — splits a PASTED table on `['\t', ',']`, so a comma is a column.
- **`render --window 0,0,500,300`** — four coordinates. Safe by construction anyway, since
  `LayoutUnits.TryParse`'s pattern is anchored and captures one number, but the reason is worth
  writing down because the obvious "normalize the whole string first" would have broken it.

A decimal comma inside an argument list stays impossible and always will: `max(1,5)` is genuinely
ambiguous and nothing in the text resolves it. That is the documented boundary, not an oversight.

## SMT footprints brief 2 — dropping an artwork parameter before resolution (2026-09-20)

`Footprint` is an ordinary instance parameter that must never reach the evaluator: `smt:0402@N` is
not an expression, and the resolver reads it as an identifier and fails. `ArtworkParameters` is the
one place the name lives and the one place the drop happens. Four things about where it could go.

### The drop cannot live in `Instance`'s constructor, which is the obvious place

`Instance.Overrides` is what `CnlWriter` writes FROM. A filter in the constructor would therefore
have deleted the footprint from every `.cnl` the application emits — and `circuitrf netlist` writes
the netlist a run consumes, so a headless Update Layout would have had nothing to read (R-fp2-6d).
The parameter has to travel in the netlist and be ignored at elaboration, which are two different
points.

### …and it cannot live in `ResolveParameters` either, which is the second obvious place

That method is a dispatcher over a dozen per-family `Resolve…Parameters` methods, each of which
reads `inst.Overrides` for itself. Dropping at the top means reconstructing the instance anyway, and
dropping inside them means doing it a dozen times — which is exactly the shape of
`_snpStringParams`, the per-family list the brief says not to copy.

It went at the head of `FlattenInstances`' own `foreach`, which is the single point every instance
at every level passes through. That placement is also what covers the SUB-CELL branch: a footprint
on a cell instance would otherwise have been pushed into the child's scope by `BuildCellScope` as a
variable, which `ResolveParameters` never sees at all.

### `Instance.RefNetBinding` is `init`-only and the constructor does not carry it

Rebuilding an `Instance` to filter its overrides drops it silently, and it is the whole N-or-N+1
rule: an SnP with an external reference pin would have been re-grounded by an unrelated change to
its footprint. `WithoutArtworkOverrides` copies it explicitly, and returns the original instance
untouched when there is nothing to drop — which is every instance in every design that has no
footprints, so the ordinary path allocates nothing.

### None must REMOVE the parameter, never blank it

The picker's **None** row deletes the `Footprint` entry rather than setting it to `""`. A blank
would be emitted as `Footprint=` with nothing after it, and this reader glues the next token on as
the value and silently eats the parameters behind it — the empty-parameter-value trap already
recorded in `src/Core/HISTORY.md`. Absent is also what None already MEANS on load (R-fp2-1b), so
removing keeps the two spellings of None one spelling.

A footprint that is a relative PATH may carry a space, and a `.cnl` is whitespace-delimited, so
`CnlWriter` quotes an artwork value only when it has one and `CnlReader` takes the quotes back off.
Unquoted, the tail would have been read as a unit and the whole line refused — loud, but wrong.

## The RLC family grew from two parts to nine, and `C = ∞` is a NaN (2026-09-20)

Owner: add `SRL`, `PRL`, `SRC`, `PRC`, `SLC` and `PLC` beside the existing `SRLC` and `PRLC`.

**One piece of arithmetic each, with elements left out — not eight pieces that agree.**
`SeriesRlcBranchModel` and `ParallelRlcBranchModel` carry an `RlcElements` flag set and the
concrete models are one line apiece. The SRLC stamp IS the SRL stamp with `L ∈ elements` and `C`
not. A second copy of a branch constraint is exactly the thing that drifts.

**`C = ∞` is the wrong way to spell "no series capacitor", and it fails only at DC.** An absent
series element contributes nothing to Z, which for a capacitance means C → ∞, and
`1.0 / (omega * double.PositiveInfinity)` is 0 at every ω the eye checks. At **ω = 0** it is
`1/(0 · ∞)` = `1/NaN` = **NaN**, so an SRL's branch diagonal came back `(−R, NaN)`, the
factorization found no pivot, and the refusal said *"Singular MNA matrix … likely cause: a KVL
Short loop"* — pointing at the topology, which was fine. The capacitive term is now **dropped**
rather than valued. The DC row of `TwoElementRlcTests` is what caught it; the AC rows all passed.

**Only the members that carry an L implement `IInductiveBranch`, and that is load-bearing.**
`SeriesRcModel` and `ParallelRcModel` deliberately do not. A `Mutual` resolves its ends through
`target.Model as IInductiveBranch`, so implementing it on a part with no inductor would stamp
−jωM onto a diagonal that is not an inductance — and a `ParallelRcModel` allocates no branch at
all, so the index would be −1. Worse, `MutualInductanceModel.Resolve` then reads
`ec.Parameters["L"]`, which those two do not have: a `KeyNotFoundException` in place of the
sentence that names the part. Absent interface → `AsInductive` refuses first, by name.

**One completeness test had to be widened and would have been silent otherwise.**
`InstanceNetContract.Expected` matched `SeriesRlcModel or ParallelRlcModel` by TYPE; it now matches
the two BASES, so the six new members answer without six more names to forget.
`NetlistContractTests` is what failed — a registered primitive whose net count nothing states.

## `sqrt` over a swept cube, and the coupling factor that needed it (2026-09-15)

Owner, on the shipped `CoupledInductors` example: `k_implied = mag(SP1.S(2,1))` is not a coupling
factor — make it a real one, extracted from the s-parameters.

**The arithmetic is short and needs nothing new.** Each winding is grounded at one end, so the
two-port impedances ARE the windings: Z₁₁ = jωL₁, Z₂₂ = jωL₂, Z₂₁ = jωM. Converting S → Z and forming
k = Z₂₁/√(Z₁₁Z₂₂) = M/√(L₁L₂) makes **both Z₀ and ω cancel**, so the answer is exact and flat —
measured 0.500000000 at all 99 points of a 0.1–5 GHz sweep, against `mag(S21)`'s 0.013 → 0.436 over
the same band.

**What was missing was the square root.** Every spelling of one over a frequency-swept cube failed
with `Value is Cube, not Complex`:

| spelling | why it failed |
|---|---|
| `sqrt(x)` | `UnaryMath`, scalar only — despite the table comment above it saying "cube-aware variants handle DataCube args" |
| `x^0.5`, `pow(x, 0.5)` | both route through `Value.Pow`, scalar too |
| `exp(0.5*log(x))` | `log` IS cube-aware; `exp` is not |

So there was no way to write a per-frequency square root at all. `sqrt` is now cube-aware
(`Evaluator.EvalSqrt` → `DataCube.Sqrt`), and the rest of the `UnaryMath` family is deliberately left
alone: this is the one with no workaround, and widening the others is a behaviour change with no case
behind it.

**A Real cube with a negative element promotes to Complex** rather than going NaN — the rule
`Value.Pow` already applies to a negative base with a fractional exponent, so `sqrt(x)` and `x^0.5`
cannot disagree about it. Promotion is whole-cube because a cube is single-kind by construction. A
Real cube that is non-negative throughout stays Real, which is what keeps the ordinary case plottable
on a real axis. **The scalar path is untouched**, including its `DomainException` on a negative real.

Gates: `tests/Core.Tests/Expressions/SqrtOnACubeTests.cs` and
`tests/Ui.Tests/Em/CoupledInductorsExampleTests.cs` (the example RUN, not just parsed).

### Two traps found on the way, both worth knowing

**A measurement's `; comment` is stripped by `CnlReader`, not by the expression evaluator.** A test
harness that called `NetExtractor.Extract` directly reported every measurement in that example as
`Parse error at position 20: Unexpected character ';'` — five failures the application does not have.
Both the GUI's `SchematicRunService` and every CLI run verb go through the `.cnl`
(`CircuitSource.FromSchematic`), so that is the only route a test of a schematic's measurements may
take. This is the same rule `CLAUDE.md` already states for the elaborator, reaching further than it
appeared to: it is not only about bare words.

**There is no frequency accessor in a measurement expression.** Nothing exposes a cube's own `freq`
axis values, so a quantity that needs ω — an inductance in henries from a reactance — cannot be
written. It is why the example publishes `wL1`, `wL2` and `wM` as reactances in ohms and tells the
reader to divide. Not fixed here; recorded because it is the second thing a user will try.


## A dead worker's last words were lost to the THREAD POOL, not to the pipe (2026-09-10)

`AWorkerThatDiesImmediately_StillReportsWhatItSaidOnTheWayOut` failed again — the guard on the race
where a worker that dies during start-up is reported with the one line that explains it still in
flight. The flush that was added to close it was already there and correct in shape; two things in
it were wrong.

**1. `Task.Run(...).Wait(FlushTimeout)` measures the thread pool, not the pipe.** The wait ran as a
pool item, so under a full test run — or any solve with every core busy — the two-second bound could
expire *with the wait never having started*. That is why the guard looked load-dependent and why an
isolated run always passed: the failure was a saturated pool, which is exactly the condition a full
suite creates. It is a **dedicated background thread** now, which starts regardless of what the pool
is doing. `WaitForExit()` with no timeout is still the overload — it is the only one that also waits
for the redirected readers to reach end of stream — and it still runs off-thread so a grandchild
holding the pipe open cannot wedge the failure path.

**2. `HasExited` is an instant question, and the report is composed inside the window.** The old
flush returned immediately unless the process had *already* been reaped, so a worker that wrote its
reason and closed its pipes could lose by microseconds: the read ends in EOF, the failure is built,
and the answer is "not exited yet, so nothing to wait for". `DeviceWorkerChannel.Failed` now asks
through `ErrorOutputAfterConnectionFailure()` when — and only when — the failure came from the WIRE
(a non-null inner: the write, the read, or a reply that would not parse). An in-band refusal has a
null inner and still reads `RecentErrorOutput`, which never blocks: that worker is alive and well and
must not be stalled for two seconds per refusal.

**And the `_flushed` latch is set only on SUCCESS.** Latching a wait that timed out would skip the
real flush later — the same empty report, by a different route.

**A single green full-solution run does not prove this closed** (the original was ~1 in 17). The
test's own header states the standard: it must be run repeatedly under load to mean anything, and an
isolated pass is evidence of nothing either way.


## The net contract had to answer about a TYPE, not only about a model (AUT-10, 2026-09-08)

AUT-8 gave `InstanceNetContract.Expected(ComponentModel)` — asked of the CONSTRUCTED model, so a
parameterised type answers from its own resolved parameters. The generated catalogue
(`brief-automation-10-generated-reference.md` R-aut10-2) needs the same fact keyed on the `.cnl` TYPE
TOKEN, before any instance exists, and that is a different question in three ways worth recording.

**The count is measured at three port counts, not one.** `ForToken` builds the type at 2, 3 and 4 and
asks `Expected` of each. Three equal answers is a fixed count; an affine progression gives a rule with
its multiplier and intercept read off the measurement. Two points would have been enough for `SDD`
(`2N`) and wrong for `Switch`, which is `2N + 2` — the common port is not a throw, and an intercept
assumed to be zero would have published a number that is plausible, specific and wrong for every
`Throws` but one.

**A minimal parameter set is not an invented one.** Six types refuse to construct at all without a
value: `Tuner` (`Z[1]`), `Mutual` (two inductor NAMES, not nets), `Match` (a `Design` payload — the
empty design, base64 of `{}`, constructs), and `SnP`/`SDD`/`Z_Port` (a port count). None of those can
move the net count, and the three-point probe is what establishes that rather than a comment claiming
it. This is the distinction R-aut6-9 draws: reading a port count off a model built from made-up
parameter VALUES is forbidden; supplying the value whose absence is a refusal is not.

**The port-count parameter's netlist spelling is not its symbol's.** `ComponentTypeRegistry.PortCountParameter`
answers `NumPorts` for `SnP`, `Z_Port` and `SDD` alike, because that is what the parameter panel calls
it. A `.cnl` line spells them `NumPorts`, `ZPortCount` and `SddPortCount`. `InstanceNetContract.PortCountKey`
is the netlist side, and the catalogue prints both — a client that copied `NumPorts` off the panel into
an SDD instance line would set nothing at all.

**Four tokens state a sentence instead of a number**, and all four are cases where the rule genuinely
is not one: `SnP` (N or N+1, the extra being a floating reference), `wBond` (2 per array plus an
optional return), `ExtDevice` and `VerilogA` (the model file's own external pin count). Three are
`Expected`'s own `null` arms; the fourth is a second token over `ExternalDeviceModel`.
`NetlistContractTests` holds the set exhaustive, so a new primitive is either measurable or given a
sentence — never a third category.

**A test that could not construct a type said nothing about it, and looked as if it did.**
`EveryRegisteredPrimitiveEitherStatesANetCountOrIsANamedException` used a private minimal-parameter
table covering `SDD`, `Z_Port` and `SnP`, and skipped anything that threw. `Tuner` — the type this
whole series exists because of — was among the skipped. It now uses the production
`InstanceNetContract.MinimalParameters` and asserts that `Tuner`, `Match` and `Mutual` are actually
reached, so the exhaustiveness claim is one the test can make.


## A `.lib` section could be read but never asked for (2026-09-01)

`Session.Run` has tracked `.LIB <name>`/`.ENDL` framing since it was written — above conditionals,
because a section frame outranks one — records every name it sees into `SpiceNetlistResult.Sections`
grouped by file, and skips every section when none was requested. `PdkCorners` used all of it.
**`SpiceNetlistReader.ReadFile` and `Read` both hard-coded `section: null`**, so nothing else could
reach any of it. Both now take an optional `section`; nothing inside the session changed.

Three things worth keeping:

- **A blank section name is NO section, not a section called `""`.** The value now arrives from a
  stored component parameter and from a combo box, and both spell "unset" as an empty string. A `""`
  that reached the framing test would match no declared section, so `foundWanted` would stay false,
  every section would be skipped, and the file would read as empty — while reporting that it does not
  declare a section nobody named. `Blank()` at the entry points is the whole fix, and it belongs there
  rather than in `Session.Run`, whose `null` genuinely means "the whole file".
- **One read learns both halves.** The `.LIB` framing line is recorded whether or not that section is
  the one being read, so a read FOR a section still populates `Sections` — which is what lets a picker
  keep offering the other alternatives after a choice has been made, with no second parse.
- **A requested section the file does not declare leaves `IncompleteCells` EMPTY.** `MarkIncomplete`
  records the *enclosing* subcircuit and there is none at end-of-file, so the reader's note is all it
  can say and the read looks exactly like an empty file. Anything upstream that wants to distinguish
  "this file has nothing in it" from "this file has alternatives and you picked none" has to consult
  `Sections` itself — which is what the SpiceModel panel and the import picker now do.

## Two element letters the SPICE reader was missing (2026-09-01)

Found while building the `.subckt` importer (`src/Ui/Schematic/RESOLVED.md`), and both were silent in
the way that matters — the reader refused a line the file was right to have written.

- **`M` required FOUR nets.** A lateral MOSFET states drain/gate/source/bulk; a **vertical** one
  states three, because the source-to-body short is inside the silicon — and both are written with an
  `M`. Every VDMOS line was therefore refused outright, with a message about a missing net. The
  minimum is 3 now. Nothing else changed: the name-is-the-last-bare-word rule the reader already uses
  separates the nets from the model name at either width, which is exactly the reasoning `N` (a
  compiled-model instance, whose terminal count is its model's) was given when it was added.
- **There was no `J`.** circuitRF has had a JFET model since the model-card work, but with no element
  letter, a netlist instantiating one was skipped as "a kind this reader does not read" — which marks
  the enclosing cell INCOMPLETE, so one JFET took the whole subcircuit with it.


## Six engine models for the refused model-card types (2026-09-01)

The device half of the SPICE `.model` import work. The importer already refused `NJF`/`PJF`, `PMF`,
`NMOS`/`PMOS`, `VDMOS`, `NIGBT`/`PIGBT` and `BEAD` **by name**, each saying what circuitRF lacked;
this is the engine side of removing most of those refusals. New: `MosfetLevel1Model` and
`MosfetLevel3Model` (`MOS1_N/P`, `MOS3_N/P`), `VdmosModel` (`VDMOS_N/P`), `JfetModel` (`JFET_N/P`),
`IgbtModel` (`IGBT_N/P`), `BeadModel` (`Bead`), and a p-channel `Channel` on `FetModelBase` for three
of the five MESFET laws.

### The one rule that shaped all six: a POLARITY is a sign, a LEVEL is a law

`BjtModel` already established that a polarity is one sign applied on the way in and on the way out,
with **the Jacobian passing through unchanged** — the sign appears once on the current and once on
the voltage, and the two cancel. Every new family here uses it, and every one has a test asserting
the exact mirror term for term. `Channel.N` is `+1` and every multiplication by it is exact, so the
five MESFET laws are **bit-identical** to what they were before polarity existed, which is what lets
their own tests stand as the proof the change moved no number.

**Three of the five MESFET laws have a p-channel form and two do not, and that is a decision.** A
mirror is unambiguous only where the gate dependence is anchored to a threshold and is EVEN in it —
the quadratic, Statz and Materka laws. The Curtice–Ettenberg cubic (`A0`–`A3`) and Angelov
(`P1`–`P3`) are polynomials fitted *directly* against the gate voltage, so mirroring would have to
negate the odd-order coefficients and leave the even ones alone, and no published convention says a
p-channel parameter set is written that way. **The factory refuses `PFET_CurticeCubic` outright**
rather than stripping the prefix and building an n-channel one — a test caught that hole, and what it
would have produced is a device that solves, draws current in the right direction, and is wrong in
its odd-order terms only.

### The MOS transistor has FOUR terminals, and that is load-bearing

Tying the bulk to the source internally is one line and silently deletes the body effect. A card that
states `Gamma`/`Phi` would then import, simulate, and be wrong by hundreds of millivolts of threshold
with nothing reporting it. `VdmosModel` is a separate three-terminal component for exactly that
reason: there the short really is inside the silicon, and it is what turns the substrate junction
into a **body diode** that carries load current.

### Charge is charge-based, not capacitance-based, and the reason is harmonic balance

The MOS intrinsic gate charge is the **long-channel charge-based** result, not the Meyer capacitance
set a transient simulator conventionally uses. Meyer states three capacitances that each depend on
more than one terminal voltage, so the charge they imply is **path-dependent**: around a harmonic
cycle it does not return to where it started, and a periodic steady-state solve has nothing to
converge to. Integrating the channel charge directly is conservative by construction and its
derivatives reduce to exactly Meyer's wherever Meyer's are right — `Cox` at `Vds = 0`, two thirds of
`Cox` in saturation, zero in cutoff, all three asserted. Written in `u = Vdse/Vgt` as
`−Cox·Vgt·(2/3)(3 − 3u + u²)/(2 − u)` rather than as a ratio of two expressions that both vanish, so
there is no singularity anywhere in `[0,1]`. The drain/source split is **50/50**, stated as a
modelling decision rather than left as an approximation nobody made.

The same argument drives the VDMOS's and the IGBT's bias-dependent Miller capacitance: both integrate
`Cgd(V) = Cgdmin + ΔC·½·(1 + tanh(V/Vgdt))` in closed form to
`Cgdmin·V + ΔC·½·(V + Vgdt·ln cosh(V/Vgdt))`, with `ln cosh` in its overflow-safe form (written
directly it is `Infinity − Infinity` past about 710, which a Newton iterate reaches long before the
circuit does).

### Reverse operation is chosen by the PORT, not by rewriting a difference

Every MOS-like device here is symmetric: which end acts as the drain is decided by the bias. The swap
is done by choosing **which port carries** the effective gate-source and bulk-source voltages —
`(gate,drain)` and `(bulk,drain)` instead of `(gate,source)` and `(bulk,source)` — rather than by
rewriting them as differences of other ports. Both are already ports in their own right, so the
derivatives land in the columns the quantities came from. **Getting this wrong is invisible in a
per-port finite-difference check and shows up only at the node level**; the first draft computed the
reverse-mode current from `v[PGd]` while writing its derivative into the `v[PGs]` column via a chain
rule that assumed the difference form, and the node-level test is what caught it.

For the VDMOS this is not a formality: third-quadrant conduction with the gate on *is* synchronous
rectification, which is what the part is bought for.

### A clamped value with an unclamped derivative is worse than either

`√(Phi − Vbs)` is continued to keep the threshold finite when the bulk is driven forward past the
surface potential. The first draft **clamped the value and kept the true slope**, so the function was
flat there while the Jacobian still claimed the square root's unbounded one — exactly the
inconsistency Newton turns into a stall. Both the threshold and the depletion charge under the gate
now go through one `BodySqrt`, so they cannot disagree. **A tangent was the second draft and is also
wrong here — see the review section at the end of this brief for what replaced it and why.**

Level 3's channel-length modulation has the same shape of problem for real: `Δl ∝ √(Vds − Vdsat)` has
an unbounded derivative exactly at the saturation boundary, where a Newton iterate spends its time.
With `Vmax` stated the published form carries the pinch-off field and is finite on its own; without
it, the argument is shifted by 1e-4 V and the same offset subtracted, so `Δl` is still exactly zero at
the boundary and the slope is large but finite. The `Δl > Leff/2` substitution
(`Leff − Leff²/(4Δl)`) is continuous in **value and slope** there — both sides give `Leff/2` and a
slope of 1 — so it is a smooth ceiling rather than a clamp with a kink in it, and what it leaves is a
current growing like `√Vds`.

### Level 3's derivatives are carried exactly, not hand-derived

`Grad3` is a four-double readonly struct carrying a value with its exact partials in `Vgs`/`Vds`/`Vbs`,
with the product, quotient and chain rules in its operators. **This is not a finite difference and
not an approximation** — it is the analytic derivative, obtained in a way that cannot drop a term.
The level-3 law is a dozen stages deep (a short-channel factor inside a threshold, inside a
bulk-charge factor, inside a saturation voltage, inside a velocity-saturation denominator, inside a
channel-length-modulation multiplier) and hand-deriving that chain is several hundred lines of
algebra in which one wrong term gives a Jacobian that is plausible everywhere and right nowhere. The
repo already carries dual numbers for the same reason in `SddEvaluator`.

**Two findings from writing it:**

- **The narrow-width term must NOT be subtracted back out of `Vbi`.** The first draft made
  `Vth(Vbs = 0)` come out as exactly the card's `Vto` whatever `Delta` said — a parameter read,
  carried, and doing nothing. It is an *addition* on top of `Vto`: a narrow device's threshold is
  higher than the card's stated one, and the charge-sharing factor lowers it the same way. Neither is
  a correction to `Vto`; both are what the geometry does to it.
- **Level 3 is not level 1 with extra terms switched off.** Turn all six short-channel parameters off
  and the square law comes back only on a device with **no body effect** — the bulk-charge factor is
  itself a level-3 term, replacing `Vds/2` with `(1 + fb)·Vds/2`, and `fb` is driven by `Gamma`. The
  two levels differ by about fifteen percent of drain current on a device that states a body effect
  and nothing else. A test asserts both halves of that.

### The IGBT is the equivalent circuit, and its card still cannot be imported

`IgbtModel` is an insulated-gate channel driving the base of a wide-base bipolar, with the internal
base node as a genuine unknown the elaborator always mints. That structure is what gets the two
defining behaviours right without either being fitted: the **junction drop in `Vce(sat)`** (the
solver finds the base voltage where the channel current equals the bipolar's base current, so the
on-state voltage is the channel's drop plus a junction's) and the **current tail** (the bipolar's
diffusion charge `Tau·I`, which turn-off cannot remove through the gate). It does not conduct in
reverse, structurally — which is why an IGBT half-bridge needs a discrete anti-parallel diode and a
MOSFET one does not.

**`NIGBT`/`PIGBT` cards are still refused, and the refusal now says something different.** circuitRF
HAS an IGBT; the card's parameters belong to the published ambipolar transport model and describe the
SILICON (base width, doping, carrier lifetime, mobility), while this one is parameterised by what a
data sheet gives. Neither set can be derived from the other by renaming — that is a device-modelling
extraction — so carrying the numbers across would produce a transistor wearing default values under
the card's own name. That is a *different* refusal from "no model exists" and the text has to say so.

### The ferrite bead: a four-element network, because the loss has to move with frequency

`BeadModel` is linear, two-terminal, `Z(ω) = Rdc + [jωL ∥ Rp ∥ 1/(jωCp)]`, on `SeriesRlcModel`'s own
branch-constraint shape (which works for an arbitrary `Z(ω)`, including `Z = 0` — a bead with no
parameters is a wire, a short constraint rather than a division). The old refusal was right that a
*fixed* RLC cannot reproduce a bead: an inductor's loss is zero and a series RLC's is a constant `R`,
while a bead's rises from nothing at DC to a maximum at its ferromagnetic resonance and falls again.
`Rp` is what **caps** the impedance — at resonance the reactive branches cancel and `|Z| = Rdc + Rp`,
which is the peak a data sheet plots — so a bead fitted without it has no maximum at all.

**Zero means NOT MODELLED for each of the three parallel elements**, never a short. Reading a zero
parallel resistance literally would short the tank and leave a few milliohms, which is the opposite
of what an omitted parameter means and would still simulate. At DC the inductive branch shorts the
tank, so the bead is `Rdc` — which is both the physics and what a DC operating point needs, since a
bead in a supply rail must not open it.

### `JunctionMath`, and the three older models that still have their own copies

The saturation-current exponential and the depletion charge are now shared
(`src/Core/Devices/JunctionMath.cs`) by every model added here — the same arrangement `Temperature`
was pulled out to create for the temperature relations. **`DiodeModel`, `BjtModel` and
`FetModelBase` still carry their own copies and were deliberately not converted in this pass**: the
copies agree, the conversion is mechanical, and folding it into a change this size would conflate
"did a number move?" with "did a model change?". Converting them is a separate change whose gate is
their own existing tests.

### Two defects the palette-wiring test found, and neither was findable any other way

`DevicePaletteWiringTests.P4`'s idea — perturb every parameter name the registry offers and require
the device's behaviour to MOVE — was applied to the new families in
`tests/Ui.Tests/GateControlledPaletteWiringTests.cs`. It caught two things nothing else would have:

- **The MOS bulk capacitance pair read its precedence backwards.** A stated absolute `Cbd`/`Cbs`
  must WIN over `Cj` times a junction area; it was the other way round, so an explicitly stated
  device capacitance was silently inert on any card that also carried the process constant — which is
  most cards. Note the two rules genuinely differ in direction: for the saturation currents the
  DENSITY (`Js` × area) wins over the absolute `Is`. Both are published, and both are now in the test's
  own `ReadOnlyWhenAbsent` table, which is what forced the question.
- **The IGBT's `Bv` was on the wrong junction.** It sat on the bipolar's emitter-base junction, so it
  could only trigger with the collector far BELOW the base — a reverse-conduction condition the
  device never reaches. An IGBT's forward blocking voltage is sustained across the DRIFT REGION,
  which in this equivalent circuit is the base-to-emitter span, and when it breaks over the current
  flows base→emitter and turns the bipolar on with it. The parameter had been offered, carried, and
  unreachable at every bias a circuit could produce.

**One testing trap worth keeping:** the perturbation comparison must be EXACT inequality, with no
tolerance at all. A parameter that is genuinely unread leaves the two probes bit-identical (same code
path, same inputs), so any difference whatever is real. P4's own `1e-14 · max(1, |x|)` floor reads a
fully-wired `Cgso` as unwired, because gate overlap charges are of order 1e-14 C — which is exactly
what a first draft of the new test did.

**And a parameter read only when another is ABSENT has to be probed with that other one cleared.**
`Uo` (only without `Kp`), `Nsub` (only without `Gamma`/`Phi`), `Rsh`/`Nrd`/`Nrs` (only without
`Rd`/`Rs`), `Cj` (only without `Cbd`/`Cbs`), `Is` (only without `Js`). That is a real property of the
models and worth knowing at the parameter dialog too: setting `Uo` on a device that already states
`Kp` does nothing, and nothing on screen says so.

### Testing: what the per-port Jacobian check cannot see

Every family has a central-finite-difference check of the whole analytic Jacobian, **twice** — once
per port, and once at the NODE level after applying the elaborator's own node map. The first catches
a wrong derivative; the second catches a right derivative written into the wrong column, which the
first cannot see because the port voltages are a redundant coordinate system. Three real defects were
found this way and none would have been visible in the other check.

**Three finite-difference traps, all arithmetic rather than modelling, all worth recognising:**

- **A node current is a SUM, and a bad bias makes it cancel.** With the bulk forward-biased 1.5 V the
  substrate junction passes tens of kiloamps, so node 0 sums a 7e-4 channel current against 4e+4 —
  eight digits gone before the difference quotient starts. The fix is to place the bulk relative to
  the LOWER of the two channel terminals, i.e. to test the device where it operates, not to widen the
  tolerance until nothing is asserted. Where a large current is genuinely wanted (the IGBT's grid),
  the node-level tolerance carries an explicit `eps·|f|/h` floor instead.
- **The square law's SECOND derivative steps at `Vds = Vgt`.** A central difference straddling the
  saturation boundary returns `gds + h·Δf''/4` rather than `gds`. The JFET's grid landed exactly on it
  and the offsets are now chosen to miss it, with the reason written down — a future failure of that
  shape is the grid, not the model.
- **A "temperature is inert at nominal" test must exclude `kT/q`.** Every temperature RELATION
  collapses to the identity at `Temp == Tnom`, however far the pair sits from nominal — but the
  thermal voltage is the temperature itself, not a departure from an extraction point, so the bulk
  junction currents legitimately differ at 85 °C. Asserting them equal would be asserting the
  junctions are not temperature-aware at all.

**And the elaborator's node maps needed their own end-to-end tests.** Every one of these devices is
three or four PINS to the user and five to eight PORTS to the engine, and the map lives in
`Elaborator.cs` — a different file from the model, stating the same port order a second time. A wrong
entry there elaborates, solves, and is a different circuit, with every unit test still passing.
`tests/Engine.Tests/Devices/GateControlledDeviceIntegrationTests.cs` drives real netlists through
real DC solves and checks the answers against arithmetic done in the test.

### The reader was dropping a card's bare words

`.model` cards were parsed with `var (_, assignments) = SplitBareAndAssignments(...)` — the bare
words discarded, silently. Several dialects state a device's channel type that way (a lone `pchan` on
a vertical-MOSFET card is the usual example), so an n-channel and a p-channel VDMOS card read
**identically**, with every number right. `SpiceModelCard` now carries `Flags` and a `HasFlag`, both
verbatim and uninterpreted exactly as `Parameters` is.

**A negative threshold with no channel keyword is reported, not guessed at.** It is what a p-channel
part looks like — and also what a (rare, real) depletion-mode n-channel part looks like, and nothing
on the card separates the two.


### Three defects a post-hoc review found, and why none of them was reachable from the tests above

Every one of them is a silent-wrong-answer, and every one survived a per-port finite-difference
Jacobian check over a bias grid — which is worth stating on its own, because that check is the
strongest thing in this brief and it was never going to see any of these.

**1. Level 3 froze the body effect at `Vbs ≥ Phi − 1 mV`, and the current and the charge then
disagreed inside one device.** `MosfetLevel3Model` had its own local `if (arg.V < 1e-3) arg =
Grad3.Const(1e-3)` instead of going through the base's `BodySqrt`. That clamps the value **and** all
three derivatives, so past the changeover the threshold stopped moving, `gmbs` read **exactly zero**
and the drain current sat on a plateau while the transistor was plainly still conducting — measured
at 5.3065e-5 A for every `Vbs` from 0.60 to 2.00 with `Phi = 0.6`, against level 1's smooth
2.5e-4 → 1.0e-3 over the same range. Worse, the base computes the gate charge from the same square
root through its **own** continuation, so the charge went on moving while the current was frozen: one
device holding two answers about one quantity.

The Jacobian check could not see it because a clamp is **self-consistent** — value frozen, derivative
zero, finite differences agree perfectly. And the bias grids deliberately keep the bulk at or below
the lower channel terminal (see `MosfetLevel3ModelTests.BiasGrid`'s own comment), so no test went
there at all.

**The tangent this family uses everywhere else is ALSO wrong here, and that is the interesting
half.** Continuing `√arg` along its tangent from `arg = Floor` crosses zero at `arg = −Floor` and
goes negative about two millivolts past the changeover — and level 3 **divides** by that square root
in its bulk-charge factor `fb = Gamma·fs/(4·sq)`. A tangent puts a genuine pole at an ordinary
forward bulk bias, which is strictly worse than the freeze it was meant to fix. `BodySqrt` now uses
the published **reciprocal** continuation

```
r(arg) = √Floor / (1 + (Floor − arg)/(2·Floor))
```

which matches the square root's own value and slope at the changeover (so nothing below it moves by a
bit) and decays toward zero **without reaching it**. Staying positive is a correctness requirement of
the caller, not a numerical nicety — which is why this one square root is not continued the way every
other runaway expression in this directory is.

**2. `Vtotc` was applied in a different coordinate system by three families than by the fourth, and
all three said in a comment that they matched it.** `FetModelBase`'s laws do
`sign · (Vto + Vtotc·ΔT)` — the shift in the **card's** coordinates, the channel sign afterwards,
which is the order the card itself states the pair in. `JfetModel`, `VdmosModel` and `IgbtModel` did
`sign·Vto + Vtotc·ΔT`.

**The two are indistinguishable on an n-channel device**, where the sign is +1 — which is the whole
reason it survived, since every polarity test in this brief checks the mirror at `Vtotc = 0`. On a
p-channel one they drift in **opposite** directions, by twice the whole shift: a p-JFET with
`Vto = +2`, `Vtotc = −5 mV/°C` at ΔT = +100 landed at −2.5 V in n-channel coordinates where the
MESFET convention gives −1.5 V.

**3. The card translation carried `LAMBDA` onto a level-3 binding, where nothing reads it.**
`SpiceModelCardTranslation.Mosfet` strips the six short-channel parameters off a **level-1** binding
for exactly the stated reason — a parameter on a device that never reads it looks honoured — and had
no symmetric rule for the one parameter that runs the other way. Level 3 has no `Lambda` (it computes
the output slope from a real channel shortening), `MosfetLevel3Model` has no such constructor
parameter, and `ComponentTypeRegistry.DefaultParameters` already leaves the row off the level-3
tile — so the UI knew and the translation did not. An imported card's `Lambda` landed on the
transistor with the card's own value in it, absent from `Unmapped`, read by nothing. Both directions
now go through one `DropOntoUnmapped`, and the two tests are written as an explicit pair.

### Gates for the three

`MosfetLevel3ModelTests.T10` (the forward-bulk region the other grids exclude: the current keeps
responding, stays finite, and is continuous in value **and** slope across the changeover — asserted
for both levels, since the point is that they share one continuation),
`TemperatureTests.AThresholdTempCoefficient_IsAppliedInTheCardsOwnCoordinates_InEveryFamilyThatHasOne`
(all four families, both channel types; the n-channel case is the control that passes either way),
`ModelCardImportTests.Lambda_ReachesLevel1_AndIsReportedAsDroppedOnLevel3`. **Each was run against
the defect it describes and observed to fail** — the tempco one failing only on its p-channel row,
which is the point.

### What the review checked and found correct

Worth recording so it is not re-derived: every analytic `Dg`/`Dc` entry against central finite
differences across cutoff/linear/saturation, forward **and** reverse orientation, both polarities,
every ohmic-port configuration and `T ≠ Tnom`, for all six models plus the newly mirrored MESFETs;
level 3's `dfdu`, `fs`, `fb`, `vdsat`, `vc` and the `Δl > Leff/2` ceiling's continuity in value and
slope; the elaborator's pin expansions against both the declared port orders and `SymbolPortDefs`.

Two artefacts that look like findings and are not. A **charge** derivative kink in `Vds` at exactly
`Vds = 0` (~3e-15 F here) is inherent to the symmetric 50/50 partition under the drain/source swap and
is present in every SPICE-lineage MOS. And the IGBT's `dg[4,4]` reads as a finite-difference mismatch
wherever the bipolar's exponential is large — a 1e-7 conductance under a ~1e5 A cancellation — while
matching analytically wherever it is small.

Two things left alone, deliberately. `VdmosModel`'s body diode steps by `IBV` at `V = −Bv`
(−1e-12 A → −1.0039e-3 A across 0.1 mV, measured); it copies `DiodeModel`'s existing convention
exactly, so changing it is a change to the diode, not to this brief — but avalanche is a **rated**
mode for a power MOSFET, unlike a signal diode's breakdown, so it is worth revisiting on its own.
And `BeadModel` with `Rp = 0` has its tank admittance vanish at parallel resonance: measured
1.4e17 Ω at ω₀, finite only by floating-point luck, and `1/Complex.Zero` would fill the MNA with NaN
if the two susceptances ever rounded equal.


## SRLC and PRLC, and the interface that let a Mutual reach them (2026-08-31)

Two lumped parts — `SeriesRlcModel` (`SRLC`) and `ParallelRlcModel` (`PRLC`), both linear,
two-terminal, R/L/C parameters, defaults 1 Ω / 1 nH / 1 pF. The owner's brief said `C = 1 pH`; pH is
an inductance, so it was read as 1 pF (also the standalone capacitor's own default) and confirmed
before building.

**1. SRLC is arithmetically the same branch `InductorModel` already stamps for optional `R=` plus
`C=`, and it is a separate model anyway.** The shared arithmetic is deliberate and is pinned by a
test that runs both and requires bit-identical S-parameters. What is NOT shared is everything a user
sees: a series-RLC glyph rather than a coil, three required and shown parameters rather than one
required and two optional, and a netlist line reading `SRLC:` rather than `L:`. The commonest reason
to place one is a ceramic capacitor whose vendor states an ESR and an ESL — a part that *is* a series
RLC, and which as three wired elements is three instance names and a schematic that no longer matches
the bill of materials. Folding it into `L` would have saved a file and cost the whole point.

**2. PRLC's inductor cannot be an admittance, and that is what makes a Mutual possible.** R and C go
in through `AddAdmittance`; L takes its own Group-2 branch, because `1/(jωL)` diverges as ω→0 and
there is no Group-1 form of an ideal inductor at DC. The branch constraint `V_a − V_b − jωL·i = 0`
degenerates cleanly to `V_a − V_b = 0` at DC — the exact short, no gmin fudge. The side benefit is
the one the brief asked for: that branch carries a bare `−jωL` diagonal with no R or C mixed in, so a
mutual's `−jωM` off-diagonal lands on exactly the term it means to.

**3. Six sites pattern-matched `InductorModel` by TYPE, and a pattern match was the wrong shape.**
`IInductiveBranch` (one member, `LastBranchIndex`) now carries the contract, and
`MutualInductanceModel`, `SParameterEngine`'s regularization and SDD control-current resolution,
`HbLinearExtractor`'s regularization and branch labelling, and both engines' SDD validation read it
instead. The failure mode a type check leaves behind has no error message: inductance regularization
that silently skips a branch is not a warning, it is a singular matrix reported somewhere else
entirely, and an SDD reference that "is not a referenceable device class" for a part that obviously
carries a current reads as a bug in the SDD. Two follow-on repairs came with it — the Mutual's
refusal now names the kinds that DO work instead of an internal class name (`is not an
InductorModel` gave a user who had pointed a Mutual at a resistor nothing to act on), and
`HbLinearExtractor`'s branch labels now name the component TYPE rather than always saying `L`, so a
diagnostic about an SRLC does not send the reader hunting for an inductor the schematic never had.

**4. The oracle is a closed-form impedance, never a second circuitRF path.** `SeriesParallelRlcTests`
computes each element's own `Z(ω)` by hand and turns it into S11 with the one-port reflection
formula; the mutual cases build the coupled 2×2 Z (SRLC) or invert the coupled inductive block and
add the shunt admittance (PRLC). Comparing an SRLC against three wired elements would have been
cheaper to write and much weaker — the two paths share the whole engine underneath, so a sign error
in a constraint diagonal would have agreed with itself.

---

## The ideal mixer: what it can be, and why S-parameters say nothing (2026-08-31)

`MixerModel` (`Mixer`), placed by two schematic tiles — `SymbolKind.Mixer` (3 pins, ground-referenced)
and `SymbolKind.MixerD` (6 pins, differential) — over ONE engine component, the TermG pattern.

**1. The mixing law had to be a PRODUCT, and that was not a preference.** `Evaluate` is memoryless in
the port voltages: no time argument, no internal oscillator, no way to put a local oscillator inside
the device. So the LO must arrive through a port, and the only ideal mixing law expressible that way
is `v_if(open) = K·v_rf·v_lo`. The alternative worth wanting is a **commutating** mixer — the LO
switching rather than scaling, which is why a real diode mixer's conversion loss barely moves once
the LO is hard enough to switch, and why its conversion is `2/π` regardless of drive. That needs
`sgn`, whose derivative is a delta function, and no Newton step survives it. A `tanh` approximation
of the switch is expressible but changes the gain calibration (the fundamental of `B·tanh(cos θ)` is
not `B`), so it was left out rather than shipped miscalibrated.

The honest cost is stated everywhere it matters: **conversion gain tracks LO amplitude**, +3 dB for
+3 dB. That is why `ConvGain` is meaningless without `Plo`, why the two are the only parameters shown
on the schematic, and why they are quoted together in the docs the way a datasheet quotes them.

**2. The user never types the multiplier constant, and one closed form connects the two ends.** With
every port matched, `G = P_if/P_rf = K²·B²·Zrf/(16·Zif)` — two factors of two, one from the
product-to-sum identity and one from the `Zif`/load divider — so `K = (4/B)·√(G·Zif/Zrf)` at
`B = √(2·Plo·Zlo)`. The RF amplitude is absent from it, which is what makes the result a *gain*.
Nothing but a test connects the dB the user types to the volt⁻¹ the model runs on, so
`MixerModelTests.ConvGain_IsWhatComesOutOfTheStatedGain` does the arithmetic independently rather
than reading a number back out of the model, and `MixerHbTests` closes it end to end through the real
two-tone solver (−20 dBm in at −7 dB reads −27.000 dBm out).

**3. An S-parameter run of a mixer reports NO conversion, and that is an answer, not a gap.** It
looks exactly like a missing feature — sweep a mixer, read S21 = 0, conclude the device was never
stamped — so it is worth knowing why. The linear engines route a nonlinear device through
`ComponentModel.StampLinearized`, which linearises at the DC operating point; the mixer's RF-to-IF
small-signal gain is `∂i_if/∂v_rf = −K·v_lo/Zif`, and `v_lo` at DC is zero. S-parameters are a
single-frequency measurement and conversion is the business of moving energy *between* frequencies,
so there is nothing there for them to report. What they DO report is real and worth having: the port
matches, and the three leakage paths. `MixerSParamTests` pins both halves — including a detuned
`Zrf` reading Γ = −1/3 exactly, which is what proves the device is in the matrix rather than absent
from it. (A side effect worth knowing: give the LO port a DC bias and the same device becomes a
linear amplifier in S-parameters, because a multiplier driven by a constant is exactly that.)

**4. The non-idealities are OFF at a large number, and "off" is snapped to EXACTLY zero.** The
expression engine has no `inf`, so the three isolations default to 200 dB and `IIP3` to 100 dBm.
Those are honest numbers, not sentinels — but a leakage coefficient of 1e-10 is not the same thing as
an absent one: `StampLinearized` skips a zero admittance (`if (y == Complex.Zero) continue`), so the
model snaps anything above `IsolationOff` (150 dB) / `CompressionOff` (90 dBm) to a hard zero and the
ideal mixer stamps no off-diagonal terms at all.

**5. The compression limiter is `tanh`, not the textbook `a₁x − a₃x³`.** A bare cubic turns over and
goes NEGATIVE past its peak; Newton then finds that root and the run converges cleanly onto a wrong
answer — the expensive failure mode. `tanh` is monotone and bounded everywhere and has the same
third-order term, so matching it to `IIP3 = √(4a₁/3a₃)` gives `IIP3 = 2·Vsat` exactly.

**6. Leakage is deliberately one-directional** (LO→RF, LO→IF, RF→IF and nothing back). It cannot form
a loop the solver has to break, and each isolation names one path — getting two of them the same way
round is the kind of mistake that survives every other test, so `MixerSParamTests` asserts the
destination port of each.

**7. The single-ended tile mints its own ground returns at extraction**, in `NetExtractor`, the same
way `TermG` does with Term's port 2 — three pins in, six nets out, `[rf+, 0, lo+, 0, if+, 0]`. The
engine never learns there are two tiles. A wrong net count from a hand-written netlist is refused by
name in `Elaborator.ResolveParameters`, because without that it is an index-out-of-range thrown from
inside a Newton iteration, where nothing left on the stack can say which instance was wrong.


## The two current sources: ITone and the VCCS (2026-08-29)

`CurrentToneSourceModel` (`I_1Tone`/`I_nTone`) and `VccsModel` (`VCCS`). Five things worth keeping.

**1. The two sources point in OPPOSITE directions, deliberately, and each glyph says which.**

- **ITone delivers into pin 1** (arrow up). It is an independent source and calls
  `AddCurrentInjection`, whose convention is fixed in `src/Engine/CLAUDE.md` → "Current-source
  direction": `J` injects into its FIRST node. That is the opposite of the SPICE `I` element.
- **The VCCS draws current out of `out+` and delivers it at `out−`** (arrow down, owner's call,
  2026-08-29). It never calls `AddCurrentInjection` — it stamps admittance — so the injection
  convention does not reach it, and it is drawn the way a small-signal transconductance is drawn in
  every device model. This IS the SPICE `G` element's direction, so a VCCS across a grounded load is
  inverting.

Neither direction is discoverable from a result: the sign flips and everything still solves,
converges and plots. So both are pinned by SIGNED assertions rather than magnitudes — the S-param
gate asserts **S21 = −0.25**, the DC gate **V = −2 V**, and one glyph test asserts the two arrowheads
point opposite ways so a later "make them consistent" tidy-up cannot silently flip one alone.

**2. The tone machinery is now a base class, and engine code must test the BASE.** `ToneSourceModelBase`
holds the tone table, the DC offset, the sweep-time re-evaluation of amplitude/phase expressions and the
zero-Hz warning; the two leaves differ only in `Stamp` (Group 2 branch constraint vs Group 1 RHS
injection). Every engine site that asks "is this a tone source" — the two commensurability checks,
`UpdateSweepPoint`'s re-evaluation, `HbLinearExtractor`'s drive-zeroing — was re-pointed at the base.
A check left naming only `ToneSourceModel` would let a current tone source sit off the mixing grid, or
skip its `ReevaluateFromGlobals`, and both failures are silent.

**3. A current source is NOT an SDD control-current reference, and the generic refusal was the wrong
message.** It allocates no branch: its current is an input, not a solved unknown. All three resolvers
(DC, HB, S-param) therefore gained an explicit arm naming it, rather than letting it fall through to
"allowed: Vdc, V_1Tone/V_nTone, IProbe, L, SnP, Z_Port" — from which the obvious inference, "but the
other tone source is on the list", is exactly wrong. The arm points at the remedy: a series `IProbe`.

**4. The VCCS's control rows must stay EMPTY, and that is the only thing making it ideal.** The stamp
is four entries (`Y[out+,c+] += G`, `Y[out+,c−] −= G`, `Y[out−,c+] −= G`, `Y[out−,c−] += G`), all in
the two OUTPUT rows against the two CONTROL columns. A control-row entry would
draw current through the sense pair, and the resulting error is a few percent on a divider — small
enough to pass any tolerance set from the output voltage alone. `Vccs_ControlPairDrawsNoCurrent_…`
therefore asserts the CONTROL node's own voltage against an unloaded 1 k/1 k divider, which is where
the loading would actually show.

**5. Both work in HB, because both are `ModelKind.Linear`** — stamped into the linear partition at
every retained harmonic, like a resistor, and therefore in DC, S-parameters and everything built on
them (parametric sweep, loadpull, pursuit) too. `CurrentSourceHbTests` measures that rather than
asserting it: the VCCS's transconductance is checked at k=0, k=1 AND k=2 of one run, because a device
stamped only into the DC solve passes the first and fails the others. The corollary the user
documentation now states: an ideal transconductance has no frequency dependence, no compression and
no delay — `G` is the same number at every harmonic, and anything else needs an SDD.

## The prefixed voltage, current and power units did not scale (2026-08-29)

`Vdc=2 mV` resolved to **two volts** and `I=2 mA` to **two amps** — measured directly, not inferred.
`Units.cs` kept `mV`, `kV`, `uV`, `nV`, `mA`, `uA`, `nA`, `mW`, `uW`, `kW` in `_identityUnits`, so
`Units.Scale` returned null for every one of them and `Evaluator.ApplyUnit` fell through to a
multiplier of **exactly 1**. The value parsed, stamped, converged and plotted; nothing anywhere
reported it. Surfaced by ITone, whose natural default unit is `mA`.

**Identical in kind, cause and fix to the `nm`/`cm` bug of 2026-08-07**, whose own note in
`_identityUnits` already stated the rule this violated: a prefixed unit is physics, not a
dimensionless marker, and it belongs in `_scales` with its real value. Fixed the same way.

**The three BASE symbols `V`, `A` and `W` deliberately did NOT move**, and that is the part worth
remembering. Their multiplier of 1 is already correct through `ApplyUnit`'s identity fallback, so
there is nothing to gain — and moving them would flip `Units.IsKnown`, which the CONSERVATIVE `.cnl`
token gates read (`CnlReader`'s parameter-declaration peek at line 316, and `SplitTrailingUnit` with
`includeIdentityUnits: false`). **`W` is this codebase's own name for a microstrip WIDTH**, so
`L = 2 * W` would have started splitting into the expression `2 *` and the unit `W` — a new silent
bug traded for the old one. The repo's own `GenuineIdentityUnits_AreStillIdentityOnly` already held
that line for `V`; it now covers `A` and `W` too.

**Second-order fix, the same one R-len-2 recorded for `nm`/`cm`.** Several `.cnl` and vendor-dialect
token gates consume a trailing unit through `IsKnown` rather than `IsRecognizedUnit`. While these
units were identity-only, `IsKnown` was false and those sites left the token **unconsumed** —
silently dropping the unit from a cell-parameter declaration, which is the same shape as the
phantom-node failure `Units.cs`'s `TOhm` comment records. All three parse sites (instance line,
top-level variable assignment, cell-parameter declaration) are now gated separately in
`ElectricalUnitsTests`, because `src/Core/CLAUDE.md` warns they are separate code paths and that
fixing one has repeatedly left the others broken.

**The sweep path needed no engine change, and that is asserted rather than assumed.**
`ParametricSweepEngine`'s own rule — *scale and mark must come from the same unit or they contradict
each other* — was being broken by the null `Scale`: it scaled by 1 while re-attaching the base symbol
that MARKS the values as already-SI. A 1 → 3 mV sweep therefore ran at 1 → 3 volts, which is the 2 GHz
→ 2 Hz bug in a new dimension. `SweptElectricalUnitTests` covers it in both directions (spec-carries-
the-unit, and spec-inherits-the-VAR's), mirroring `SweptLengthUnitTests`.

**Blast radius was small:** nothing in `testdata/` used one of these spellings. Any design that did
was previously running 1000× off and is now correct.

## The bipolar transistor: six things that were not obvious (2026-08-29)

`BjtModel` — the charge-control BJT, both polarities, added as `BJT_NPN`/`BJT_PNP`. The equations are
the published ones and hold no surprises; these seven do.

**1. The reverse Early voltage moves the current the OTHER way, and it is not a sign slip.** `Vaf`
enters through `Vbc` and `Var` through `Vbe`, both inside `q1 = 1/(1 − Vbc/Vaf − Vbe/Var)` — and `q1`
ends up in the DENOMINATOR of the transport current through `qb`. A reverse-biased collector junction
therefore RAISES `Ict` (the familiar Early slope) while a forward-biased emitter junction LOWERS it.
A model that made both raise it would have `Var` backwards and would still look completely plausible
on an output-characteristic plot, because nothing there varies `Vbe`. `T5` in `BjtModelTests` pins the
ratio at `1 − Vbe/Var` exactly, not merely the direction.

**2. A few-millivolt `Vtf` turns the transit-time enhancement into a step, at every bias.** The term is
`Xtf·(Icc/(Icc+Itf))²·exp(Vbc/(1.44·Vtf))`. With `Vtf` around 4 mV — which is what an extraction
returns when the fit found no `Vbc` dependence worth naming — the exponent is about −550 anywhere in
forward active (underflows to zero, so the parameter is inert) and about +130 anywhere in saturation
(e^130, so the stored charge and its derivative reach values that wreck the conditioning of the whole
matrix). Neither is a bias a user would consider unusual. Hence `MaxTransitEnhancement = 1e4`, which
holds the factor in value AND slope: base pushout multiplies a transit time by tens, not thousands, so
it never binds on a card that means something by the term. **The same shape is why the palette-wiring
test's activation table uses `Vtf = 0.5 V` rather than the shipped default** — at the default there is
no bias at which a perturbation test can tell the parameter from an unwired one.

**3. `Xcjc`'s split needed no conditional port, because two ports across the SAME node pair simply
add.** The fraction `Xcjc` of `Cjc` belongs on the internal base node and the rest from the external
base to the internal collector. The obvious design is a fourth intrinsic port present only when `Rb`
is non-zero — and it is unnecessary: when `Rb` is zero the elaborator gives that port the same two
nets as the internal one, the engine stamps both, and `Xcjc·Qjc + (1 − Xcjc)·Qjc` is `Qjc`. The port
is therefore unconditional and the conditional code does not exist. (This is the same reason
`FetModelBase` can put two ports on a shared source net.)

**4. The Jacobian is polarity-invariant everywhere except the ohmic base port.** Writing the p-n-p as
"every internal voltage and current negated" makes `dI/dv` carry one factor of the sign from each,
and `s² = 1` — so `Dg` and `Dc` are literally the same matrices for both polarities. The one exception
is the base-resistance port: its current is ohmic and does NOT flip, while the junction voltages that
modulate its resistance do, so those two cross terms carry a single factor of `s`. Getting that wrong
is invisible in any test that only ever builds an n-p-n.

**5. The same node voltages are not the same operating point for the two polarities.** An n-p-n and a
p-n-p biased identically are in forward-active and reverse-active respectively, and in reverse-active
everything that lives in forward conduction — `Tf` most obviously — reads as an unwired parameter.
Any probe over the family has to MIRROR its bias grid; `BjtModel.IsNpn` exists for that and for
nothing else.

**6. `TerminalNames` is ONE name per port, and two older models in this directory say otherwise.**
The base class's own default is `Enumerable.Range(1, PortCount)` and both consumers — the HB branch-
current key builder (`I:Q1:collector`) and harmonicaRF's port axis — index it by PORT.
`MicrostripTeeModel` and `MicrostripCrossModel` agree. `DiodeModel` and `FetModelBase` return TWO
entries per port (`["gate","source","drain","source"]`), which predates both consumers; the second
entry of each pair is simply never read, so a FET's port-1 branch key reads `source`. Copying that
shape for the BJT — the obvious move, since the ports genuinely span named net pairs — would have
mislabelled every published trace. The BJT's ports are therefore named for what they CARRY
(`ibe`, `ibc`, `ic`, `icx`) with only the three ohmic ports named for a terminal, because those
alone carry the external terminal current exactly.

**7. Package parasitics are not part of the transistor, and `Eg` is read as the 0 K bandgap.** A
published model for a packaged part typically wraps the intrinsic device in lead inductances and
package capacitances; those are ordinary components a user places around it, exactly as they are for
the diode and the FET family, and folding them in would make the component a packaged part rather
than a transistor. Separately, circuitRF's shared junction relations (`Temperature`) read `Eg` as
`Eg(0)` — the value Varshni narrowing subtracts from — while several parameter tables quote a
room-temperature figure there. It costs nothing at `Temp == Tnom`, where every relation is the
identity; it shifts the SLOPE of the saturation currents away from it. Same reading as the diode and
the FET family, so at least the three cannot disagree.

## An SnP with no Touchstone file named neither itself nor its problem (2026-08-26)

Owner-reported. A schematic with an unset `File` on an SnP failed the run with:

```
Running 'S-Param_Test.csch' 0 / 101 - 'SP1': SnP: Touchstone file not found: '/…/Documents/<workspace>'
```

Two independent defects, one line.

**1. The only name in the line belonged to the ANALYSIS.** `SchematicRunService` prefixes every
analysis failure with `pa.ResultName`, so `'SP1'` is the S-parameter analysis — not the component.
`SnpModel` had no idea who it was: `ComponentModelFactory` hands it resolved parameter VALUES, and
resolved values carry no identity. On a design with several SnPs, one of them nested inside a cell,
there was nothing to search the schematic for.

The name does exist — `ElaboratedComponent.InstancePath`, the dotted top-down path the elaborator
builds (`X1.X2.SP1`) — but only AFTER flattening, and `Stamp(mna, c, omega)` is the first place the
model sees it. So the refusal moved into the stamp and now reads `SnP 'X1.X2.SP1': …`. The path is
carried VERBATIM: read left to right it already is the route through the hierarchy, so a first cut
that appended `(inside 'X1' then 'X2')` was saying the same thing twice and the owner had it removed
the same day. **A missing `File` parameter is therefore no longer refused in the factory either** — it
constructs with an empty path and lets the model raise the named message, rather than throwing an
anonymous `"SnP: File parameter is missing or not a string"` from a place that cannot name anyone.

**2. A blank path resolved to a real directory.** `Path.Combine(dir, "")` is `dir`, and both readers
resolved a quoted relative `File` unconditionally — so `File=""` became the netlist's OWN folder, and
"not found" then pointed at a path that exists and that the user never typed. `CnlReader` and
`VendorAReader` now leave a blank path blank, which is what lets the model distinguish three cases the
one message used to collapse: no file specified, a path naming a folder, and a genuinely absent file.
The folder case is kept as its own sentence because a blank path is no longer the only way to reach it
— one can still be typed or pasted.

Gate: `tests/Engine.Tests/Linear/SnpMissingFileMessageTests.cs` (5 tests), T5 of which drives the
whole `.cnl` → `Elaborator` → `Stamp` path and asserts the netlist's own directory does NOT appear in
the message.


## `DeviceWorkerProcessTests` is FLAKY — one static event, two workers (2026-08-26, observed, not fixed)

Found while checking a full-suite run for an unrelated change (`brief-cli-em-verb.md`), and recorded
because a flake nobody has written down gets re-diagnosed every time it appears.

`DeviceWorkerProcessTests.AWorkersOwnLog_ReachesTheHost_WhenItIsAskedFor` fails intermittently:

```
Assert.Contains() Failure: Item not found in collection
Collection: ["osdi-worker: dlopen failed: dlopen(/var/folders/k7"...]
Not found:  "measured node 6 as undriven"
```

**It is not about the reference worker.** `ProcessDeviceWorkerTransport.Logged` is a PROCESS-WIDE
static event, and `OsdiWorkerTests` / `OsdiModelDiscoveryTests` / `CompiledModelValidationTests` run
concurrently in the same assembly and publish into the same subscriber. The test's
`WaitForDelivery(transport, () => seen.Count > 0)` then returns on the FIRST line to arrive — which
on this machine is a foreign `osdi-worker: dlopen failed` — and asserts against a collection the
reference worker has not written to yet.

Measured: `dotnet test tests/Core.Tests` on its own fails 2 runs in 3. It needs no other test project
and no change to reproduce, so **it is intra-assembly and pre-existing** — worth stating, because it
turns up in a full-suite run of a change that touched nothing near it and reads like a regression.

The fix, when someone picks it up, is to wait for the line the test is actually about rather than for
any line at all (`seen.Any(l => l.Contains(expected))`), or to key the collector on the transport it
started. Left alone here deliberately: it is in a subsystem this change did not touch, and a "while I
was in there" edit to someone else's flaky test is how two problems become one confusing commit.

## `at(x, "axis", index)` — a reference value that survives adding a sweep (2026-08-19)

Owner's question, and it is the right shape of question: *"AMPM = trans_phase − phase(HB1.V[0, "Vout", 1])
works when only Pin is swept. Add an RFfreq sweep and it's invalid. Is there a single expression that
works either way?"* The answer was **no**, and the reason is a real gap rather than a missing convenience.

**The accessor is shape-independent for KEEPING axes and positional for FIXING one.** `HB1.V("Vout", 1)`
locates node and harmonic by name and keeps every sweep, so it survives any sweep depth. But the
reference term has to fix the Pin axis, and both notations fix by POSITION: `HB1.V("Vout", 1, 0)` /
`HB1.V[0, "Vout", 1]` with one sweep become `HB1.V("Vout", 1, All, 0)` / `HB1.V[0, 0, "Vout", 1]` with
two. There is no third spelling.

**The two failure modes are asymmetric, and the quiet one is the dangerous one.** The bracket form
ERRORS when the axis count changes ("expected 4 axis token(s), got 3") — that is what the owner saw. The
accessor form does not: `EvalQualifiedAccessor`'s sweep loop is bounded by the cube's OWN sweep count,
so surplus arguments are silently dropped. `HB1.V("Vout", 1, All, 0)` — correct with an outer RFfreq
sweep — quietly means "all Pin points" without one, and AM-PM comes out identically 0.00 with nothing
reported anywhere.

**The capability already existed one layer down and was simply unreachable.** `DataCube.At(axisName,
index)` pins by name and keeps the rest, and `ElementWise`/`UnionAxes` already broadcast by axis NAME —
so `[RFfreq, Pin] − [RFfreq]` lines each curve up with its own reference. Both verified numerically
before proposing the feature, not assumed. Exposing `at` as one evaluator function is therefore the
whole fix:

```
trans_phase = phase(HB1.V("Vout", 1))
AMPM        = trans_phase - at(trans_phase, "Pin", 0)
```

End-to-end on the owner's own netlist through `Cli hb`: `[RFfreq:3 × Pin:4]` with **every row starting
at exactly 0** (a per-frequency reference, not one global number), and the single-sweep run reproducing
the 2 GHz row value-for-value from the identical expression text.

**Two things the wiring had to fix, both in the no-sweep direction.** `DataCube.At` did `result.Cube!`
on a `SliceResult` — but pinning the ONLY axis leaves a bare element with a null `Cube`, so it threw a
`NullReferenceException` on exactly the case a shape-independent expression hits first (one sweep, no
RFfreq). It now returns a rank-0 cube. And `AxisIndex`'s "No axis named 'x'." said nothing about what
was there; it now names the axes, because its callers are user expressions.

**Strict by choice.** A missing axis, a scalar argument, and an out-of-range index are all errors — the
last naming both usable ranges (`0..2, or -1..-3`). Returning the value unchanged would have made a
mistyped axis name read as "AM-PM is identically zero", which is the very failure mode the function was
added to remove. Negative indices count from the end (`-1` = last), because "referenced to the top of
the sweep" should not require knowing the sweep length.

Tests: `tests/Core.Tests/Expressions/AtAxisPinTests.cs` (10) — the same expression text against a
`[Pin, …]` and a `[RFfreq, Pin, …]` fixture, the per-frequency reference, negative indexing, the rank-0
result, and each refusal.

## Starting a worker is announced, once, before it starts (2026-08-19)

Owner report: the first time a worker is launched to evaluate an external model there is no feedback
at all.

**It is the one step in evaluating an external model that a user waits on and cannot see.** The
worker process starts, loads the vendor's model library and describes its device types — and on macOS
all of that happens inside the Linux VM circuitRF ships, which has to boot first. Until it finishes, a
run proceeding perfectly normally is indistinguishable from one that has hung, and the next thing
printed is whatever the run says NEXT, which is a result or a failure and never mentions the worker.

**`ProcessDeviceWorkerTransport.Starting`**, a static event carrying a `DeviceWorkerStart(Provider,
Command)`. Three things about the placement are load-bearing:

- **Raised immediately BEFORE `Process.Start`, not after.** The wait is the whole reason for
  announcing it; a message that waited for a successful start would arrive after the thing it
  explains, and would be missing entirely from the case a user most needs it in — a start that never
  completes.
- **At the process, not at the provider lookup.** `ExternalDeviceRegistry.Find` keeps what it
  resolved, so a design placing forty devices from one kit starts one worker and gets one line. That
  is what makes "once" true without anything having to remember whether it has spoken. A worker
  genuinely started a second time — a different kit, or the same kit after the workspace changed — is
  a second thing happening and is reported as one.
- **Structured, not a formed sentence.** How it is worded belongs to whoever shows it; a headless
  host may want it in a different shape entirely. `src/Ui`'s `WorkspaceViewModel` subscribes once, in
  its constructor, beside the other process-lifetime static it already listens to, and posts through
  the dispatcher because this arrives on whatever thread the run is on.

A subscriber that throws is swallowed: a host's own reporting must never be the reason a worker fails
to start, because the failure would then be attributed to the kit, and the kit would be fine.

**Gate:** `tests/Core.Tests/Devices/External/DeviceWorkerStartNotificationTests.cs`, 5 tests —
announced before the process exists (checked by starting a path that is deliberately not an
executable, so the announcement has to precede the failure), one event per started process, a caller
with no provider name still announces, a throwing subscriber does not stop the worker, and a second
lookup of the same provider starts nothing and says nothing. The UI half is a source-level check in
`tests/Ui.Tests/KitLayoutGeneratorRefreshTests.cs`, since the event means nothing until something
subscribes and the subscription is one line in a constructor.

## An ExtDevice selector taken verbatim swallowed a REFERENCE, not just a literal (2026-08-19)

Owner report: a kit transistor that used to simulate failed every operating point, and the worker's
own per-create log read:

```
create <TYPE>: File=File (NOT READABLE HERE)
create <TYPE>: TSNK=-1 (supplied)
create <TYPE>: RTH=1e-06 (supplied)
create <TYPE>: probe eval at zero bias FAILED
```

**The `File` parameter arrived as the literal four characters `File`.** The numeric parameters beside
it — and they varied correctly per device, so the design was plainly reaching the model — did not,
which is what makes this read as a model or a bias problem rather than a plumbing one.

**Root cause.** `Elaborator.ResolveExtDeviceParameters` treats `Provider`, `Type`, `File` and `Model`
as SELECTORS and stored them **verbatim, never evaluated**. That rule exists for good reasons and
they are still good: a path is not an expression (a leading `/` alone stops the parser at position 0
— the same trap `SnP`'s `File=` hit), and falling back to verbatim only when evaluation throws is not
enough, because a path that happens to parse as arithmetic would be silently turned into a number.

What the rule did not allow for is that `File=File` is not a literal at all. It is the ordinary way a
netlist passes a value down: the kit's device cell declares its data file as a cell parameter and
forwards it into the device by name, which is the only way one part can be instantiated at several
file-backed sizes. Verbatim turned the reference into its own name.

**Fix: the QUOTING decides, and the netlist already states it.**

- Quoted → a literal, always. Never looked up, not even when something in scope is spelled the same.
- A bare name the scope BINDS → resolved through the ordinary evaluator, in the scope the device sits
  in, so both an instance override and a cell's declared default work, at any nesting depth. Handed
  on as text whatever kind it resolved to, because `ComponentModelFactory` requires `Provider` and
  `Type` to be strings.
- Anything else — an unquoted path, an enum value, a name nothing binds — is left exactly as it was.

So nothing that worked before changes, and this is a reading of the netlist rather than a heuristic
about it.

**Verified against the reported design end to end**, by elaborating its real `.cnl` against a stub
provider: five devices, each now handed its own correct `.mdl` path, with the thermal parameters
differing per device as the design says. Before the fix all five got `File`.

**Gate:** `tests/Core.Tests/Devices/External/ExtDeviceSelectorForwardingTests.cs`, 8 tests — four for
the forwarding (one instance, two instances at different files, the cell's declared default, and the
non-selector parameters that were already right and must stay so) and four for what must NOT change
(a quoted literal is never looked up even when a scope binding shares its spelling; an unquoted path
stays verbatim; a bare name nothing binds stays verbatim; `Provider`/`Type` follow the same rule).
The first four were confirmed to fail before the change and the last four to pass throughout.

## The SDD evaluator: what `dut.Evaluate` actually costs, and what closing the gap bought (brief-harmonicarf-r3b §1, 2026-08-13)

**The measurement that started this:** on the shipped default harmonicaRF document (Hero 2's GaN
HEMT as an SDD, K = 3, no package), `dut.Evaluate` cost ~9–13 µs and was reported as "100% expression
evaluation, nothing else in it" — `SddEvaluator.EvalDual` tree-walked the parsed AST against a
**freshly-built `Dictionary<string,Dual>` on every single call**, with `"_v{i+1}"` string
interpolation and a string-hashed lookup at every `RefExpr`, even for a one-node expression.

**Fix, in two measured steps, `SddEvaluator.EvalDual`/`EvalDouble` left completely UNTOUCHED as the
reference implementation:**

1. **`CompiledSddExpr`/`SddCompiler` (new, `src/Core/Expressions/SddCompiled.cs` +
   `CompiledSddExpr.cs`)** — each `RefExpr` is resolved to an integer SLOT once, when `SddModel`
   compiles its equations in its own constructor (alongside where it already caches the parsed AST),
   not on every `Evaluate` call. A parameter's `Dual` (zero gradient, correct width) is built ONCE per
   model and reused — it never changes across calls, so building it fresh every time (as the
   dictionary path did) was pure waste. Evaluation touches no `Dictionary`, hashes no string,
   interpolates nothing. **Bit-identical by construction, verified by a corpus test**
   (`SddCompiledBitIdenticalTests`, 123 cases across the shipped default's own two equations, every
   equation in `testdata/`, and hand-written ones exercising `^`, conditionals, every function, and
   the `ExpCap`/`LogFloor` clamp paths — asserts exact `double` equality, not a tolerance) that must
   stay green; it is the gate against a "faster but slightly different" evaluator, which would move
   every SDD-based hero golden at once.
2. **`in T` parameters on `IAdScalar<T>`** (`Add`/`Sub`/`Mul`/`Div`/`Pow`/`Neg`/the function table) —
   `Dual` is a ~144-byte struct carrying a fixed 16-wide gradient regardless of the actual port+control
   count (2, here), so a by-value binary op was copying ~288 bytes of INPUT on every `Add`/`Mul`/etc.
   Read-only-reference parameters cut that; the RESULT is still returned by value (there is no
   caller-owned slot to write into without restructuring the whole evaluator around `Span<double>`
   buffers — out of this step's scope; see the open item below).

**Measured, shipped-default fixture, both steps together:** `dut.Evaluate` **13.4 → 9.5 µs (~29%
faster)**. Every hero golden (Engine.Tests, 1177 tests + the 6-project full-solution run) still
passes — nothing moved.

**A correction worth keeping so nobody re-derives a frame budget from the wrong number.** An earlier
draft of the brief this work came from quoted "~2 ms per solve" from `HarmonicaGridDragCostTests`.
That figure is real but belongs to a DIFFERENT fixture — K = 5 **with an Rd/Rs/Ls package**, a
materially bigger circuit. On the shipped default (K = 3, no package) a warm solve is **0.69–0.86 ms
before this work, 0.36–0.37 ms after** — nowhere near 2 ms either way. The solve COUNT in a grid was
never the bottleneck; the per-solve evaluator cost was.

**The surprising part, worth keeping so nobody re-derives it:** the compiled node-walk ITSELF,
isolated from the per-call setup it replaces, was measured to be *slower* than the dictionary-based
reference on the shipped default's 80-node drain equation (~10.5 µs compiled vs ~8.9 µs reference,
before the `in`-parameter step; the gap narrowed to ~13% after it, but did not close). The equation
has only two names to resolve ("_v1"/"_v2" — the shipped default's coefficients are literal, not
named parameters), so the dictionary it replaces was already tiny and cheap to query; nearly all of
the ~105 ns/node cost the brief measured is genuinely **per-node walk cost** (dispatch + the struct
traffic of a functional, expression-tree-shaped evaluator), not lookup cost — and killing the
dictionary does not touch it. This is exactly what the brief's own step 3 (compile to a flat
instruction array over `Span<double>`, i.e. leave the tree-walk-of-boxed-nodes shape entirely) is
for. **Reordering the compiled dispatch from a type-pattern switch (a chain of `isinst` checks) to an
explicit integer-discriminant switch was tried and measured to NOT close this gap** — the per-node
cost is structural to the tree-walk shape, not an artifact of how one particular walk dispatches.

**Step 3 — built after the above was reported and confirmed with the owner.**
`SddRegisterCompiler`/`RInstr` (`SddRegisterProgram.cs`) flatten the whole equation into a linear
three-address-code array at compile time — no boxed node objects, no recursion, one register per
instruction, walked by a single `for` loop with a `switch` on a byte opcode. Register space is one
flat `Dual[]`: indices `[0, totalSlots)` are the input slots (exactly as steps 1–2 already laid out),
index `totalSlots + i` is instruction `i`'s own output. A bare name/leaf reference costs NO
instruction at all (it is just a slot index), which is why the program is shorter than the
equivalent node tree. **This finally lands the win the per-node-cost finding above said step 3 would
need to reach**, because it genuinely leaves the "one struct-returning virtual call per node" shape
behind rather than reorganising it.

**Scope, deliberately not fully general — and why that is fine.** The compiler handles every
expression EXCEPT a conditional (`if(...)`/ternary); `SddRegisterCompiler.ContainsConditional` scans
the AST once at compile time and routes an equation containing one to step 1's node-tree walk instead
(still correct, still faster than the original dictionary path). A correct, jump-based bytecode VM
with short-circuit `&&`/`||` is a real undertaking with its own correctness surface, and **no SDD
equation in this repository — the shipped default, or anything in `testdata/` — contains a
conditional**; building branch-handling for a construct with zero measured real-world use was judged
not worth the risk. If a future SDD equation genuinely needs one, it still works correctly (via the
fallback), just without step 3's speedup.

**Measured, shipped-default fixture (steps 1–3 together, against the ORIGINAL pre-brief baseline):**

| quantity | before | after | factor |
|---|---|---|---|
| `dut.Evaluate` | 13.4 µs | 4.5 µs | **3.0×** |
| `EvalDual` big (drain eqn), reference dict path | 8.9–11.9 µs | — (superseded) | — |
| `CompiledSddExpr.EvalDual` big, register machine | — | 3.0–3.1 µs | **~2.9×** vs reference |
| warm `ctx.Solve` | 0.69–0.86 ms | 0.36–0.37 ms | **~2×** |
| cold `ctx.Solve` | 0.85–1.06 ms | 0.55–0.57 ms | **~1.7×** |
| `PinSearch.Sweep` (46 solves, tier-A ladder) | 35.7–43.0 ms | 18.3–18.8 ms | **~2×** |

Bit-identical corpus (123 cases, both the register path and the conditional fallback exercised) and
the full solution (Core/Engine/Harmonica/Ui/RfCore/WBond/Firewall) all still pass — nothing moved.
`SddEvaluator.EvalDual`/`EvalDouble` remain completely untouched as the reference implementation.

**What this means for the frame-rate target:** tier-A's 46-solve sweep is now ~18.5 ms — well short
of the brief's own "step 3 optional if the sweep lands near 2–3 ms" bar, but a real 2× cut from the
evaluator alone. Whether an L1-drag frame hits >60 fps depends on the REST of the frame (render,
readout-strip rebuild, pool/dispatcher overhead) — see the harmonicaRF-side write-up for that
breakdown; it is a separate cost this brief's §1.4 measures independently.

## `RFfreq = 2 GHz` in a schematic VAR produced no variable at all (2026-08-18)

> Reported together with the parametric-sweep unit bug, which lives in the engine — see
> `src/Engine/RESOLVED.md` §"A parametric sweep's unit". One schematic reached both.

The other half of that report. A `.cnl` has no unit column, so `CnlReader.SplitExprUnit` has always
lifted a trailing unit into `Variable.Unit`. A schematic VAR row *does* have a unit column, and
`NetExtractor` passed the expression through verbatim — so the identical text meant two different
things, and the schematic one meant **nothing at all**: `Parser.Parse("2 GHz")` is a parse error (the
grammar has no unit-suffix production), and `Elaborator` skips a global it cannot resolve inside a bare
`catch {}`. Nothing anywhere reported it. Downstream, `LoadpullPursuitEngine.Resolve` catches the
resulting `UnresolvedNameException` and substitutes **1 GHz**, and the sweep row had no unit to inherit.

**The rule now lives once, in `Units.SplitTrailingUnit`.** The schematic caller
(`NetExtractor.LiftInlineUnit`) **verifies the split against the parser** instead of trusting the unit
table: every bare SI prefix is a unit name, so a token-only rule tears `"2 * f"` into `"2 *"` + femto
and `"R * m"` into `"R *"` + milli. Split only when the unsplit text does not parse and the split text
does — which makes it reachable by exactly the rows it is for and by no row that already worked. A
netlist keeps the greedy rule; it has no alternative spelling to fall back on.

Related, and already recorded in `src/Core/CLAUDE.md`'s trap list: a cell-parameter declaration, a
top-level variable assignment and an instance-line param are three separate parse sites for the same
unit token, and fixing one has repeatedly left the others wrong. The schematic VAR row was the fourth.


## SP-P1 — an SnP fits its splines once, and a sweep parses each file once (2026-08-30)

`brief-sp-p1-snp-spline-cache.md`. `SnpModel.Stamp` called `RFNetwork.Interpolate(snp, [hz], …)`
once per frequency, and that call re-fits all 2·N² splines from scratch on every call. Three pieces
now: `SnpFit` (the frequency-independent half — domain conversion, component extraction, phase
unwrap, spline solve), `SnpInterpolator` (the public wrapper — out-of-range policy, warn-once flag,
`Evaluate(double)` / `Evaluate(double[])`), and `TouchstoneCache` (process-wide parse + fit cache).
`RFNetwork.Interpolate` is now `new SnpInterpolator(...).Evaluate(targets)`, so there is exactly one
fitting path.

### Measured

Release, single thread, scratch console harness against the pre-change tree in a `git worktree` —
NOT a `Category=Benchmark` test. 200-section RLC ladder, 401 frequency points; the SnP variant
replaces 20 of its inductors with 2001-point 2-port Touchstone files.

| | before | after | |
|---|---|---|---|
| ladder, no SnP | 211.5 µs/pt, 558 KB/pt | 215.4 µs/pt, 558 KB/pt | unchanged, as expected |
| ladder, 20 SnPs | **5,737.9 µs/pt, 33,284 KB/pt** | **204.5 µs/pt, 600 KB/pt** | **28.1× faster** |
| Hero 1 (one 84-pt .s2p) | 8.5 µs/pt, 25.0 KB/pt | 6.9 µs/pt, 13.9 KB/pt | 1.23×, allocation 1.8× |

The SnP ladder now costs what the plain ladder costs (204.5 vs 215.4 µs/pt) — the brief's target.
**Allocation: 55× overall, but that understates it and the honest number is the difference.** The
600 KB/pt that remains is the ladder's own MNA assembly (the no-SnP row measures 558 KB/pt of it);
the SnP-attributable part went 32,726 → 42 KB/pt, **779×**. Closing the remaining 558 KB is SP-P2's
job, not this one's.

**Bit-identical, proven end to end, not just by the goldens.** The harness prints an FNV-1a hash of
the whole `S` cube; all three fixtures hash the same in both trees
(`BC1057644B6D8669` / `C8FAAE3188D0CCC0` / `3CF16DEF32479870`). No tolerance was loosened anywhere.

### What did NOT get faster — and one small, deliberate regression

**The batch `Interpolate` path is ~1.2× SLOWER** (0.266 → 0.320 ms for one 401-target call on a
2001-point file, both warmed and averaged over 200 reps). That is the cost of routing it through a
`SnpFit` object instead of stack locals, and it is the price of the single fitting path. In absolute
terms it is 54 µs on a call the Data Display makes once per plot. Two things were tried and did not
recover it, so don't re-try them: reordering `EvaluateAll` to (row, col)-outermost, and hoisting the
`Spline1D` structs into locals — **both are kept because they ARE worth ~1.5× on their own**, but
the residual is object-allocation overhead, not loop shape. The first measurement of this looked
like 1.6× and was mostly tier-0 JIT: the pre-change tree had already executed that exact code 401
times before the batch call was timed, the post-change tree had not. **Warm both paths before
comparing them, or the new one is measured cold.**

### Traps

- **A pure series two-port cannot be an SnP fixture.** The first harness generated each .s2p as a
  bare series R+L, and every run threw `SingularMatrixException`. `SnpModel` stamps through Z, and a
  pure series element has no impedance matrix at all (this is the same fact that `Chain` exists for
  — see `src/Core/CLAUDE.md`). The fixture is a pi-network (series R+L, shunt C at each port).
- **The out-of-range warning had to be split away from the cached fit.** The brief has the cache
  hold the interpolator itself, keyed additionally by policy. Done that way the warn-once flag
  becomes process-wide, so a SECOND run of a design that extrapolates past the end of its file
  would say nothing at all. So the cache holds the immutable `SnpFit` and hands out a fresh
  `SnpInterpolator` wrapper each call — the fit is shared, the warning is per consumer (once per
  model per run, where it used to be once per frequency point and the engine's drain deduped it).
- **The policy is not part of the fit key.** `OutOfRangePolicy` only selects `Eval` vs `EvalExtrap`
  at evaluation time; it changes no coefficient. Keying the cache by it would have doubled the
  fits for nothing. The key is (path identity, method, format, interpolateIn).
- **`Interpolate`'s two `ArgumentException`s fire in the original order** — empty source before
  empty target grid — which is why `RFNetwork.Interpolate` still checks `source.IsEmpty` itself
  rather than letting the constructor raise it after the target check.
- **Nothing mutates a cached `SNP`.** `SnpModel` reads `Z0` and nothing else; `SnpFit` reads
  `Frequencies`/`Matrices`/`Format`/`Z0`. The instance is shared, and `SNP` does have public
  setters (`Type`, `Format`, `Z0`), so anything new that reaches `TouchstoneCache.Get` must treat
  the result as immutable or take a copy.
- **Two strings moved file and the firewall gate caught it.** `UserFacingTextGateTests` keys its
  allowlist on PATH plus text, so relocating an existing message into a new file reads as a new
  user-facing message. Both lines were re-added under `src/RfCore/SnpInterpolator.cs`.

### Call sites not converted

`RFNetwork.Interpolate` has exactly one production caller — `SnpModel.Stamp`, now converted. Every
other caller in the repo is a test. The Data Display's plotting path does not call it at all (the
brief expected it to, batched); nothing there needed changing.

### Gates

`SnpInterpolatorTests` (RfCore.Tests) compares per-frequency `Evaluate` against batch `Interpolate`
with `Assert.Equal` on `Complex` — **no tolerance** — over 2- and 5-port files × 3 methods ×
2 formats, at stored knots and between them, and out of range under both policies. That test is
also what gates the two evaluation loop orders against each other. `TouchstoneCacheTests` covers
parse-once, fit-once-per-settings-tuple, per-consumer warnings, and re-read after an mtime change.
`SnpCacheTests` (Engine.Tests) runs `SParameterEngine.Run` twice on one netlist and once on a fresh
elaboration and asserts the three `S` cubes are bit-identical — the shape `ParametricSweepEngine`
produces — plus a rewritten .s2p reaching the second run.

## HB-P4 — the SDD evaluates the whole time grid in one call (2026-08-30)

`docs/sonnet-briefs/brief-hb-p4-sdd-grid-evaluate.md`, Core side.
`src/Core/Expressions/SddGridEvaluator.cs` + `GridScratch.cs` + `GridDomainWarnings.cs`,
`CompiledSddExpr.EvalDualGrid`, `SddModel.EvaluateGrid`, `ComponentModel.EvaluateGrid`/`EvaluateInto`,
`GridResult.cs`, `NonlinearEvalDiagnostics.cs`.

The compiled register program is the same instruction sequence for every sample of an HB time grid.
It is now walked ONCE per grid with each register laid out as `value[S]` + `grad[k][S]`, vectorised
across samples, instead of once per sample through 136-byte `Dual` structs. The scalar path
(`EvalDual`, `Dual`, `SddEvaluator`) is untouched and is the oracle.

**Measured (Release, M4, 10 cores, a 2-port SDD carrying the hero gate + drain + a charge equation):**

| S | scalar ns/sample | grid serial | speedup | grid parallel | speedup |
|---|---|---|---|---|---|
| 16 | 4,983 | 543 | 9.2x | — | — |
| 32 | 4,135 | 389 | 10.6x | — | — |
| 128 | 3,966 | 280 | 14.2x | 368 | 10.8x |
| 256 | 3,929 | 265 | 14.8x | 199 | 19.7x |
| 1024 | 3,944 | 243 | 16.2x | 102 | 38.6x |
| 2048 | 3,941 | 245 | 16.1x | 86 | 46.1x |

### The vector helpers' FORM was worth 2.3x — spans are not free here

The obvious spelling — `new Vector<double>(a.Slice(i, w)) + new Vector<double>(b.Slice(i, w))` —
measured **2.3x slower** than `Vector.LoadUnsafe(ref a, i)` against a `ref double` from
`MemoryMarshal.GetReference`: 14.0 ns against 6.3 ns per multiply instruction per sample, and the
hero drain equation 545 ns/sample against 236. `Vector<double>(ReadOnlySpan<T>)` carries a length
check the JIT did not hoist out of the loop, so every element paid for a branch it could not need.
This is the single largest factor in the kernel and it is invisible in the source: both spellings
read as "a vectorised add".

### Blocking the walk into cache-sized chunks measured WORSE, at every size

The plausible theory — a 1,024-sample grid of the drain equation is a 1.3 MB register file, so walk
it in L1-sized blocks — was implemented, measured and REVERTED. Per sample, at S = 1,024: 530 ns at a
16-sample block, 390 at 32, 318 at 64, 284 at 128, 266 at 256, **250 at the whole grid**. The
per-instruction setup is paid once per block, so a small block multiplies it, and the streaming
access pattern never produced the cache pressure the blocking was meant to relieve. The serial path
walks the whole range in one go. (The parallel path chunks for load balance, not for cache: 2x the
core count, which measured better than one chunk per core.)

### The transcendentals are NOT the residue — the brief's ~30% estimate is off by an order of magnitude

Swapping `exp`/`ln`/`tanh` for `abs` in the hero drain equation — identical program shape, identical
register count, so the only difference is the function evaluated — moves the kernel by **0-6%**.
`Math.Exp`/`Log`/`Tanh` themselves are ~1-3% of the grid kernel; what an `exp` instruction actually
costs is its per-sample loop (8.5 ns/sample against a multiply's 6.3). **No vector transcendental was
ever used**, so the brief's contingency — "if a vector transcendental differs in the last bit, use
`Math.X`" — never arose: every transcendental is `Math.X` in a scalar loop from the start, which is
what makes bit identity free. Vectorising the transcendental instructions' GRADIENT lanes (the value
stays a scalar `Math.X` loop; the derivative factor is parked in a spare register and the lanes go
through the same `VMul`/`VDiv` as the arithmetic opcodes) was worth ~3.5% and is what shipped.
A vector transcendental library would be chasing the 1-3%.

### Bit identity needed the gradient WIDTH tracked, not just the arithmetic

`Dual` carries an `N` that a binary operator resolves as `max(a.N, b.N)`, and lanes at or above it
are never written — they stay +0.0. Computing every lane unconditionally is NOT equivalent: a lane
the scalar path leaves at +0.0 can come back as `-0.0` or `NaN` from `0*bv` or `0/0` when the value
is non-finite. N is structural (a literal is 0, a slot is n, everything else is the max of its
operands), so `BuildHasGrad` precomputes it once; a gradient-free register's lanes are neither
written nor read (reads come from a shared zero run). That is both faster and exact.

**The one residual inequivalence, recorded rather than fixed:** `min`/`max` copy the CHOSEN operand's
`N`, which is per-sample, so the grid uses `max(a, b)`. The two agree on every lane whose inputs are
finite; they can differ only where a `min`/`max` over operands of DIFFERENT structural width feeds a
non-finite intermediate. No SDD in this repository has that shape.

### `SddModel.PrefersGridEvaluate` is false for a CONTROL SDD, and that is a model-level decision

Found by the engine test, not by review. `HbNewton.RunDevicePass` gates the grid path on
`cRefTime is null`, which reads as "this device has no control seeds this pass" — but a device WITH
`C[n]` references reaches that state routinely (before its branch index resolves, and on any path
that carries no `ControlCurrentContext` at all, which is every `RunSinglePoint` caller by design).
The grid evaluator then got an empty control span for an equation compiled with `nC = 1` and threw
`ArgumentOutOfRange`. The engine's own test stays, but the door is closed by the model, which is the
one thing that knows it has controls. `EvalDualGrid` itself seeds controls per sample and is gated
bit-for-bit against the scalar path — it is only that no engine feeds it.

### A `Parallel.For` allocates its closure where the captured LOCALS are, not where the lambda is

The zero-allocation claim failed at 40 bytes per call — on the SERIAL path, at every grid size. The
`Parallel.For` in the untaken branch of `EvaluateGrid` captures locals declared at the top of the
method, so the compiler allocates the display class at the top, unconditionally. Moving the branch
into its own method (`EvalParallel`) is what makes "allocates nothing" true rather than nearly true.

### `GridResult` layout is chosen so the common case needs no copy

`EvalDualGrid` writes gradient lane `k` at `k*S + t` from a base; `GridResult.Dg` wants
`(p*P + q)*S + t`. Those are the same run of memory when the gradient width equals the port count, so
a device with no control references writes its Jacobian block in place. Only a control SDD (width
P+C) needs the intermediate buffer, because its last C lanes belong to a different block.


## `IdealSBlockModel`: one stamp for every ideal S-matrix (brief-sys-2, 2026-08-31)

`src/Core/Devices/System/` — the abstract base plus its first two users, `AttenuatorModel`
(`Atten`) and `SwitchModel` (`Switch`, serving both switch tiles). Nothing in `src/Engine` was
touched, and nothing needs to be for the rest of the SYS series.

### The stamp is the DEFINITION of S, and that is the whole reason it exists

One branch-current unknown per port, `v_p` across the port's own ± pair (the 2N-net convention
`ZPortModel` and `MixerModel` already use), and one constraint row per port:

```
(v_p − Z0_p·i_p)/√Z0_p  −  Σ_q S_pq·(v_q + Z0_q·i_q)/√Z0_q  =  0
```

Every existing N-port stamp in the repository is a *derived* form — `SnpModel` and `ZPortModel` are
Z(ω), `ChainModel` is ABCD — and each of them fails on a block a system diagram is actually made of.
The ideal circulator has `det(I−S) = 0` exactly and therefore no Z at all; the ideal through
(`S = [[0,1],[1,0]]` — a closed switch, a lowpass at DC) has no Y; the ideal open (`S = I`) has no Z.
The rows above have no singular case: the through reduces to `v1 = v2`, `i1 = −i2` and the open to
`i_p = 0`, both of which MNA represents routinely. `Atten Loss=0` and `Switch State=0` are the two
shipping components that sit exactly on those two matrices, and both solve — in S-parameters, in
DC and in HB, at ω = 0 and above it.

### The unequal-Z0 case is a lossless ideal transformer, and it is the only gate that finds a dropped √Z0

With every reference impedance equal, the `√Z0` factors cancel out of the answer, so a stamp missing
them still measures right on every uniform block. Two gates cover it:

- **Reference-impedance independence.** The same 50 Ω pad measured through 50 Ω ports and through
  75 Ω ports must renormalise into each other. Note the 0 dB case is *vacuous* here and deliberately
  left in the theory: an ideal through is a wire, and a wire is matched in every reference system, so
  it shows no mismatch to renormalise. The renormalisation used is
  `S' = (S − Γ)(I − Γ·S)⁻¹`, `Γ = (Z0' − Z0)/(Z0' + Z0)` — the uniform-real case, where the diagonal
  scaling matrix commutes through and cancels — and the test checks that formula against a one-port
  with a known load before relying on it.
- **`Z0₁ = 50`, `Z0₂ = 75` with `S = [[0,1],[1,0]]`.** Adding the two constraint rows gives
  `√Z0₁·i₁ = −√Z0₂·i₂` and subtracting them gives `v₂/√Z0₂ = v₁/√Z0₁`, i.e. `v₂ = n·v₁`,
  `i₁ = −n·i₂` with `n = √(Z0₂/Z0₁)`: a **lossless ideal transformer**. Measured in a uniform 50 Ω
  system it has the closed form `S11 = (1−n²)/(1+n²)`, `S21 = 2n/(1+n²)`, which the test computes
  itself. No SYS-2 component exposes per-port Z0, so the gate builds a two-line subclass and adds it
  to an elaborated netlist by hand — the point being that the `√Z0` lives in the BASE, and its two
  users happening not to need it proves nothing.

### `S(−ω) = conj(S(ω))` is inert on today's engine, and is implemented anyway

Checked rather than assumed: **the HB linear extractor never hands a model a negative ω.**
`HbEngine.ExtractMix` (HbEngine.cs:738 and :1015) extracts at `|ω|` and conjugates the whole `Y`
matrix and Norton vector itself, precisely so an explicit complex `Z_Port` stays consistent with the
L/C elements; `HbLinearExtractor` keys its caches on the ω it is given and has its own DC entry. So
the rule costs one line and currently changes nothing. It is in the base rather than in each
subclass because the moment it *does* matter — the quadrature coupler's `±j` in SYS-3/SYS-4 — a
subclass that forgot it would be wrong in a way no gate on a real-S block can see. `FillS` is
therefore only ever asked for `|ω|`, and the base conjugates.

### A loss is not a suppression, and they must not share a threshold

`MixerModel`'s "ideal means the entry is ABSENT" convention carries over — `SuppressedAmplitude`
snaps to exactly zero at ≥ 150 dB, and `Stamp` skips a zero S entry, so a default-placed block puts
no leakage term in the matrix rather than a 1e-10 one. But it applies **only to suppressions** (a
return loss, an isolation). A `Loss` or an `IL` is what the part is FOR, so `Loss=200` is a 200 dB
pad and is stamped as `1e-10`, not as an open. Two helpers, two names, one gate each.

### The SPDT's two throws are not symmetric, and the throw-to-throw term is a PRODUCT

Writing `ι = 10^(−IL/20)`, `σ = 10^(−Isolation/20)`, `ρ = 10^(−RL/20)`, each throw `p` gets its own
transmission to the common port — `t_p = ι` if it is the closed throw, `σ` otherwise — and then
`S[0,p] = t_p`, `S[p,q] = t_p·t_q` for two throws, `S[p,p] = ρ` on the closed path and `1`
(reflective) or `0` (absorptive) elsewhere. The throw-to-throw entry being the *product* is what
makes it vanish exactly when the isolation is off: a signal reaches the far throw only by leaking to
the common node and being carried on from there, so with nothing leaking there is nothing for it to
be a product with. The same table covers the SPST (one throw) and `State = 0` (nothing closed), and
a `State` naming a throw that does not exist closes nothing **by the same rule rather than by a
special case** — which is what makes a parametric sweep over `State` safe at every value.

### `State` had to become a number, and that renumbered a UI enum

SYS-1 shipped the SPST tile with `State = On` because the glyph reads it. That cannot survive
contact with the engine: an enum NAME is a bare identifier the expression evaluator either fails on
or, worse, resolves against a global that happens to share its spelling — and a swept string is not
a thing, while sweeping `State` is the feature. So `State` is a plain evaluated number naming which
throw is closed, and `SwitchState` was renumbered `{ Off = 0, On = 1 }` so `Enum.TryParse` resolves
the numeral against the underlying value — exactly the reasoning `SwitchThrow { T1 = 1, T2 = 2 }`
already carried. Both spellings still parse. Two consequences worth knowing:

- `default(SwitchState)` is now **Off**, so `DocSymbolGlyph.SwitchPosProperty` states its default
  explicitly. An Avalonia `StyledProperty` registered without one silently takes `default(T)`.
- `OffState` is still an enum name and *does* need the Match/`Response` treatment — a dedicated
  `ResolveSwitchParameters` in the `Elaborator` that stores it verbatim rather than evaluating it.

### One default changed: the attenuator tile places a 10 dB pad, not a 3 dB one

SYS-1 seeded `Atten.Loss = 3` as a placeholder for the label the bowtie is drawn around, before
there was a model to disagree with; brief-sys-2's parameter table states 10 dB, which is what the
factory falls back to when the parameter is absent. Two different "defaults" for one parameter means
a placed tile and a hand-written netlist line with no `Loss` are different pads, so they were
aligned on 10. The glyph is untouched — only the number printed beside it.

### The net-count refusal is now one check for the whole 2N-net family

The `Mixer`'s was the first; SYS-2 adds two more and the series adds seven. It moved to
`Elaborator.ValidatePortPairNetCount`, driven by `ExpectedPortPairNets`, and runs **after** the
overrides are resolved rather than before — because the `Switch`'s expected count depends on
`Throws`, a parameter. The mixer's own sentence is unchanged and is gated by a test, since it is the
one a user has already seen. One allow-list line replaced one allow-list line.

### `src/Core/Devices/System/` is a FOLDER, not a namespace

The files live where the brief put them; the namespace stays the flat `CircuitRF.Core.Devices`. A
namespace segment literally spelled `System` shadows the BCL root from every file inside it —
`System.Numerics.Complex` resolves as `CircuitRF.Core.Devices.System.Numerics.Complex` and fails to
compile — and the cures are a `global::` prefix on every BCL reference or a file-scoped alias.
Neither is worth a directory name. (`Devices/Fet` and `Devices/External` do match their folders;
this one cannot.)

### `Kind` is virtual from the start, on purpose

SYS-4's passive-intermod overlay makes a block `Nonlinear` when PIM is on and `Linear` when it is
off, and `ModelKind` is read off the model INSTANCE rather than the type name
(`SParameterEngine`, `NonlinearDcEngine`, `ElaboratedComponent.IsNonlinear`). Writing
`public override ModelKind Kind => ModelKind.Linear` on the base rather than sealing it means that
change is a subclass property later instead of an edit to the shared stamp.

### Gates

`tests/Core.Tests/Devices/IdealSBlockModelTests.cs` (the S each parameter set produces, the three
rules, and what actually reaches the matrix — via `CapturingMnaContext`),
`tests/Core.Tests/Elaboration/PortPairNetCountTests.cs`,
`tests/Engine.Tests/Devices/IdealSBlockSParamTests.cs` (S in / S out to 1e-12, renormalisation, the
transformer, the cascades, the DC degeneracies),
`tests/Engine.Tests/HarmonicBalance/IdealSBlockHbTests.cs` (two tones down 10 dB and **nothing
created** — the absence assertion is the half a "two tones came out" check cannot make; note a
wholly linear netlist does run under HB, checked rather than assumed),
`tests/Ui.Tests/SystemBlockElaborationTests.cs` (a freshly placed tile elaborates into the model its
glyph promises — the only thing that exercises registry defaults, ground-return extraction and
parameter resolution together).


## Balun, circulator, directional coupler and 90° hybrid (brief-sys-3, 2026-08-31)

`src/Core/Devices/System/` — three more `IdealSBlockModel` subclasses (`CirculatorModel`,
`CouplerModel`, `BalunModel`) and their factory, elaborator and registry wiring. **No machinery was
added**: SYS-2's wave-constraint stamp took all three unchanged, and `src/Engine` was not touched.

### The circulator is the component the whole family was built for

`S = [[0,0,1],[1,0,0],[0,1,0]]` is a permutation matrix, so 1 is one of its eigenvalues and
`det(I − S) = 0` **exactly** — no tolerance, no near-singularity, no conditioning argument. `Z` does
not exist. Its `Y` does (`det(I + S) = 2`) and is `(1/Z₀)·[[0,1,−1],[−1,0,1],[1,−1,0]]`:
antisymmetric, zero diagonal, and itself singular because every row and column sums to zero, as a
floating network's must. All three facts are asserted **from the simulated S**, not from the model's
own buffer, in `SystemBlockSParamTests`.

It is also the only component in the repository with `S ≠ Sᵀ`, and that is measured rather than
assumed: the simulated `|S21|/|S12|` equals the stated isolation in dB on all three port pairs, and
reversing `Direction` transposes the matrix and moves nothing else. At the default isolation the
reverse entry is not stamped at all, so the ratio is infinite rather than 200 dB — which is what
makes an isolator (a circulator with one port terminated) behave as one.

CW and CCW are one table, not two: CW carries port `p` to port `(p+1) mod 3`, and CCW is the
transpose, written as one so there is nothing to keep in step.

### `Phase` and `PhaseImb` arrive in RADIANS, and this cost a test to find

**The Elaborator applies a parameter's own angle unit before the factory ever sees it.** An authored
`Phase=90 deg` reaches the model as π/2. `TLineModel`'s `E` established that convention and
documents it; the coupler's `Phase` and the balun's `PhaseImb` now follow it, and their factory
fallback is `Math.PI/2`, not `90`.

This was NOT visible from a hand-written netlist. A `.cnl` line saying a bare `Phase=90` carries no
unit, so the value passes through untouched and every S-parameter gate passed — the failure appeared
only in the UI test, where the tile's registry row declares `"deg"` / `UnitDimension.Angle` and a
90° coupler measured 1.5708°. **Any new angle-valued parameter has this shape**: gate it through a
placed tile, not only through a netlist line, or the unit scale is untested.

*Found in passing here, and fixed straight afterwards on the owner's instruction — see "Every
source's Phase" below:* all four source models took their `Phase` as **degrees** while their
registry rows declared `"deg"`/`UnitDimension.Angle`, so a placed tone source with `Phase = 45 deg`
drove the circuit at 0.785°.

### The brief's balun formula double-counts the 180°, and the gate says which half is right

brief-sys-3 states `S31 = −(1/√2)/k·10^(−IL/20)·exp(−j·(180 + PhaseImb)·π/180)` — a leading minus
**and** a 180° in the exponent, which multiply to `+1` and give outputs that are IN PHASE. Its own
gate says the opposite ("`AmpImb`/`PhaseImb` at zero give exactly antiphase outputs"). The gate is
right and the formula has one negation too many, so what shipped is
`S31 = −(1/√2)/k·ℓ·e^(−j·PhaseImb)` — the same number, with the 180° in the **sign** rather than in
the exponent. That placement is not cosmetic: `e^(−jπ)` in floating point carries a 1.2e−16
imaginary residue, and "exactly antiphase at zero imbalance" is a property the gate checks and a
user reads off a plot.

### The balun's `1/2` block, explained by its modal form

`S22 = S33 = S23 = S32 = 1/2` looks like a mistake and is not. In the modal basis
(`d = (2 − 3)/√2`, `c = (2 + 3)/√2`) the ideal matrix is

```
S(unb, d, c) = [[0, 1, 0],
                [1, 0, 0],
                [0, 0, 1]]
```

— an **ideal through** from the unbalanced port to the differential mode and a **total reflection**
for the common mode. A lossless reciprocal three-port cannot have all three ports matched (a
theorem), and a real balun does not isolate its balanced ports from each other either; what a user
reads as a mismatch at ports 2 and 3 individually is the common-mode open, seen one port at a time.
The differential mode's reference is `2·Zbal` and the unbalanced port's is `Zunb`, so the block is
an ideal transformer of ratio `n = √(2·Zbal/Zunb)` and a differential load `R` is seen as
`R·Zunb/(2·Zbal)`. Gated at five `(R, Zunb, Zbal)` combinations against that closed form.

### A floating differential load across an ideal balun is a genuine floating node

Worth knowing before someone writes the obvious netlist. The ideal balun's common mode is an OPEN
(`S_cc = +1`, i.e. `i₂ + i₃ = 0`), and a resistor floating between BAL+ and BAL− says exactly the
same thing — two identical rows, a **numerically exact rank deficiency**, and an undetermined
common-mode potential. `SParameterEngine` diagnoses it correctly (its own "matrix singular —
regularization (gmin) applied … likely floating node(s)" warning) and its gmin fallback still lands
within ~5e−11 of the right answer instead of on it, against the 1e−15 the rest of the file holds.
The fix in a netlist is to give the common mode somewhere to go: **two R/2 halves with the tap
grounded** is the identical differential load, pins the common mode, and changes the answer not at
all because the unbalanced port does not couple to the common mode (`S_1c = 0`). Both forms are in
the gate — the working one as the measurement, the floating one as a named test that records why it
reads 5e−11.

### Only the quadrature coupler is unitary, and that is a theorem

`Coupling` alone sets the split and it is lossless: `t = √(1 − c²)`, so a 20 dB coupler's 0.0436 dB
of main-arm loss comes out of the arithmetic rather than out of a parameter. `IL` is a loss **added**
on top, and it scales all three transmission paths — through, coupled AND isolated — because that is
what keeps `Directivity` meaning what it says; scaling only the first two would quietly turn a 25 dB
directivity into a 23 dB one.

At `Phase = 90` the matrix is unitary. At 0 or 180 each ROW is still of unit norm (energy-consistent
under any single-port excitation) but rows 1 and 4 stop being orthogonal, so it is not
simultaneously realisable — **a lossless, matched, reciprocal four-port with directivity must have
its coupled arm in quadrature with its through arm.** That is a theorem about four-ports, not a
defect in the parametrisation, and it is stamped anyway: a user is allowed to type numbers a
physical part could not have. The same rule covers a coupling above 0 dB, where `t = √(1 − c²)` is
taken as the honest imaginary `j·√(c² − 1)` via `Complex.Sqrt` rather than as a NaN that would
surface as a non-convergence with nothing attached to it.

**Open, for the owner (SYS-1's D1 left it open):** the `Hybrid180` tile ships from SYS-1 and is
seeded here at 3.0103 dB / 180°, which gives antiphase outputs from port 1 as advertised. If it is
meant to be a *realisable* 180° hybrid the antiphase belongs on the `S42` partner instead of on
`S31` (the rat-race form, `S = (1/√2)[[0,1,1,0],[1,0,0,−1],[1,0,0,1],[0,−1,1,0]]`, which IS unitary)
— but that is a different component from the one brief-sys-3 specifies, and the brief names only
`Coupler` and `Hybrid90`.

### `3.0103 dB` is not an exactly equal split, and the back-to-back gate says so out loud

Two hybrids cascaded thru-to-thru and coupled-to-coupled put everything on the second hybrid's ISO
port at −90° and cancel at its IN port — `S(iso) = 2·c·t·e^(−j90°)`, `S(in) = t² − c²`. The
cancellation is a *difference of two equal terms*, which is what makes this the one gate that
catches a sign error no single-block measurement can. At the tile's own 3.0103 dB the residue is
`t² − c² ≈ 1e−8` rather than zero, because 3.0103 dB is 4e−8 away from `20·log10(1/√2)`; the test
computes `t² − c²` itself and asserts the residue **equals** it at both spellings rather than hiding
it behind a tolerance. `|S21| = 1` and `arg = −90°` hold to 1e−12 either way.

### Registry and elaborator wiring

- `Coupler` is ONE engine component for **three** tiles (`Coupler`, `Hybrid90`, `Hybrid180`),
  separated by two seeded numbers — the `Mixer`/`MixerD` and `Switch`/`SwitchD` arrangement. The
  hybrids deliberately keep their **own** instance prefix (`HYB`) rather than sharing `CPL`: a user
  does not swap a hybrid for a directional coupler mid-design, and `HYB1` is the name they expect.
- `Circulator`'s `Direction` is an enum NAME and needs the Switch's `OffState` treatment for the
  same reason (a bare identifier either fails to parse or resolves against a global that shares its
  spelling). `ResolveSwitchParameters` became `ResolveEnumNamedParameters(inst, scope, params
  string[])` rather than gaining a second copy.
- Three more entries in `ExpectedPortPairNets` — 6, 6 and 8 nets. No new allow-list line: the
  generalised message from SYS-2 already covers them.

### Gates

`tests/Core.Tests/Devices/SystemBlockSMatrixTests.cs` (every S entry from the dB and degree values,
at defaults and three non-ideal settings each; `det(I−S) = 0`; the modal form; the unitarity
theorem; the conjugate rule at a negative ω, stamped directly because HB does not supply one),
`tests/Core.Tests/Elaboration/PortPairNetCountTests.cs` (the three net counts and `Direction`'s
enum-name rule), `tests/Engine.Tests/Devices/SystemBlockSParamTests.cs` (S in / S out to 1e-12,
measured non-reciprocity, the simulated Y, energy balance and quadrature across a sweep including
DC, the back-to-back hybrid identity, the balun's impedance transformation and the floating-node
finding), `tests/Engine.Tests/HarmonicBalance/SystemBlockHbTests.cs` (two tones through each block
at the stated level, creating nothing — asserted RELATIVE to the carrier, because with no entry
stamped what remains is the HB solve's own ~2.5e−11 floor and a stamped 200 dB term would sit five
orders above it), `tests/Ui.Tests/SystemBlockElaborationTests.cs` (a freshly placed tile elaborates
into the model its glyph promises — the only thing that exercises registry defaults, the angle unit,
ground-return extraction and parameter resolution together).


## Every source's `Phase` was converted twice, and its sweep path was worse (2026-08-31)

Owner instruction, immediately after brief-sys-3 reported the symptom on `P1Tone`: fix it, and check
`VTone` and `ITone` too. It turned out to be **four models and three distinct defects**, all in the
same handful of lines, and none of them visible from any existing test.

### Defect 1 — the double conversion, in all four source models

**The Elaborator applies a parameter's own unit before the factory ever sees the value.**
`Units.Scale("deg") = π/180`, so an authored `Phase=45 deg` resolves to 0.7853981633974483. That is
the convention `TLineModel`'s `E` established and documents ("do NOT re-apply π/180"), and the one
brief-sys-3's `Coupler.Phase` and `Balun.PhaseImb` now follow. But `P1ToneModel`, `PnToneModel` and
`ToneSourceModelBase` (which serves `V_1Tone`/`V_nTone` **and** `I_1Tone`/`I_nTone`) each multiplied
by π/180 **again**, so a placed tone source asking for 45° drove the circuit at **0.785°**.

Every one of them now takes RADIANS and says so in its doc comment. Nothing else changed: the
registry rows already declared `"deg"`/`UnitDimension.Angle` and were right all along, as was
`UserParamTemplate`'s `Phase[{0}]` group for the added tones of a multi-tone `VTone`/`ITone`.

**Why nothing caught it, and the lesson that generalises.** `Phase` defaults to `0` on every tile and
in every one of the ~40 netlists in the test suite — grepped, not assumed: *no* netlist anywhere in
the repository used a non-zero tone-source phase. **A gate on a default parameter set cannot see a
unit-conversion bug**, because zero scales to zero. Any test of an angle-, prefix- or dB-scaled
parameter has to use a value the conversion can move, and it has to go through a placed tile or an
authored unit — a bare `.cnl` number carries no unit and passes through untouched, which is exactly
why the S-parameter gates in brief-sys-3 all passed while the UI gate failed.

### Defect 2 — a swept phase silently became zero

`ResolveToneSourceParameters` stores `_expr_{name}` for any tone parameter that references a
variable, so the model can re-resolve it at each sweep point. `BuildToneEntry` read `_expr_V` — and
never read `_expr_Phase`. `ToneEntry.PhaseExpr` was therefore only ever non-null in the one case
where `Eval` had *thrown*, so `ReevaluateFromGlobals` fell through to its `0.0` fallback: **a phase
that referenced a global was zero at every sweep point after the first.**

### Defect 3 — a variable-ref amplitude dropped the phase entirely

`BuildToneEntry` applied the phase to the initial phasor only under `if (vExpr is null)`. So
`V=vamp Phase=30 deg` — an ordinary swept-amplitude drive — stamped at **0°**, and defect 2 then
ensured the 30° never arrived on re-evaluation either.

Both are fixed by carrying amplitude and phase **separately** through `ToneEntry`
(`VResolved`/`PhaseRad`, plus `VExpr`/`PhaseExpr`) and forming the phasor in exactly one place,
`ToneSourceModelBase.Phasor`. A literal half keeps its resolved value instead of falling back to a
constant; an expression half is re-evaluated.

### The unit has to travel with the expression, and `_scale_{name}` is how

The stored `_expr_{name}` is **only the expression text** — the unit is not part of it. So
re-evaluating `Phase=phi deg` at a sweep point produces degrees where the first resolution produced
radians, and `I=iamp mA` produces amps where the first produced milliamps: a value that changes by
π/180 or by 1000 the moment the sweep moves off its first point. The Elaborator now records the
multiplier it actually applied as `_scale_{name}` beside each `_expr_{name}`, and
`ReevaluateFromGlobals` applies it.

**It is the multiplier that was applied, not `Units.Scale(unit)`,** and the difference is real:
`Evaluator.Eval` implements a **var-unit-wins** rule — if the expression references a variable that
declares its own unit, the site unit is deliberately *not* applied, because the variable's value
already carries it. `ToneParamUnitScale` reproduces that decision (via
`Evaluator.ReferencesUnitBearingVariable`) and records `1.0` in that case. A test pins it: with
`phi = 45 deg` and `Phase=phi deg`, a sweep must not scale twice.

### Scope, and what was deliberately NOT changed

- **The amplitude's unit scale was fixed alongside the phase's**, because it is the same statement in
  the same method and the mechanism is shared — leaving `V`/`I` broken while fixing `Phase` would
  have been a strange place to stop. It is called out here because it is wider than the instruction.
- **The `VTone` and `ITone` tiles now seed a hidden `Phase = 0 deg`** — raised as a recommendation
  and approved by the owner the same day. It is a product change rather than part of the fix, and
  it is the right one: an angle parameter reaches its model in RADIANS, so a `Phase` row a user
  added BY HAND and left unitless would have silently meant radians. Seeding it with the unit
  already attached takes that off the list of things anyone has to know, and matches what `P1Tone`,
  `PnTone` and `UserParamTemplate`'s added tones already do. Three tests pinned the old lists
  deliberately and were updated with it.

### The seeded `Phase` had to migrate with the rest, or a second tone would have eaten it

`MigrateToneSourceToIndexed` turns the scalar `V`/`Freq` into `V[1]`/`Freq[1]` when the "+" button
adds a second tone. It did not know about `Phase`, and the factory's multi-tone branch reads
`Phase[i]` **and nothing else** — so a scalar `Phase` left behind by the migration would have been
silently dropped, and adding a second tone would have zeroed the FIRST tone's angle. Seeding the row
without fixing the migration would have created that trap rather than closing one. It renames
`Phase` → `Phase[1]` now, unit and all, and a test drives the whole "+"-button sequence and asserts
tone 1 still stamps its 45°.

### Gates

`tests/Core.Tests/Devices/ToneSourcePhaseUnitTests.cs` — every source at a NON-ZERO phase, in both
spellings (`45 deg` and a bare `45`, which are different numbers and must stay so), plus the three
sweep-path cases: a variable-ref phase, a variable-ref amplitude with a literal phase, and a
variable that carries its own unit. `CapturingMnaContext` gained `SourceValues` and
`CurrentInjections`, without which a source model cannot be gated at all without a solve — every
existing use of it tests an admittance or a constraint row, and both RHS methods were no-ops.

`tests/Ui.Tests/ToneSourcePhaseTileTests.cs` — the half that only a PLACED TILE can gate, and the
reason it exists in that project: the row's declared unit is part of the arithmetic, and a `.cnl`
line cannot exercise it, because a bare number in a netlist carries no unit and passes through
untouched. That is exactly how the double conversion survived — the netlist gates were all
vacuous on it.


## Passive intermod on the ideal blocks (brief-sys-4, 2026-08-31)

`src/Core/Devices/System/PimOverlay.cs` plus the overlay half of `IdealSBlockModel`, wired into
`AttenuatorModel`, `CirculatorModel` and `CouplerModel` (which is also both hybrid tiles). Default
off, `ModelKind.Linear`, zero cost, byte-for-byte the SYS-3 behaviour. Nothing in `src/Engine` was
touched.

### The brief's stated mechanism does not work, and the arithmetic says so in one solve

brief-sys-4 specifies the limiter on the PORT VOLTAGES followed by the linear map,
`i = Y·φ(v)`. Under matched terminations that form's third-order escape is

```
   δb = −(1/(3·Vsat²))·(I − S)·v⁽³⁾
```

and for the **ideal circulator driven at port 1**, `v = √Z0·a·(e₁ + e₂)` — port 1 and port 2 carry
the SAME voltage, because a lossless circulator hands the whole wave from one to the other. `(I − S)`
annihilates that vector at port 2 exactly. So the block's headline PIM host produces **zero product
at its forward port**, and what it does produce comes out at port 3, the ISOLATED one. Solving the
brief's own three equations gives `b = [8.33, 0, −8.33]` — the two gates it asks for, "the specified
level comes out" and "PIM routes like the signal", both fail on the mechanism it specifies.

The same cancellation is what makes an attenuator's product vanish as its loss goes to zero, which
is the `Loss = 0` standalone generator the brief holds up as the reason to put PIM on the attenuator
at all.

### What ships instead: the limiter on the wave INCIDENT at each port

The datasheet statement is `b = S·φ(a)` — distortion generated where the signal arrives, then routed
by the block's own S. Written as the memoryless `i = f(v)` this repository requires, with
`T = (I + S)⁻¹`, `G = diag(1/√Z0)` and `ψ(x) = Vsat·tanh(x/Vsat) − x`:

```
   Y = G·T·(I − S)·G        the linear half, unchanged
   R = Re(T·G)              port voltages → the wave incident on each port
   N = −2·G·T·S             the distortion → port currents
   i(v) = Y·v + N·ψ(R·v)
```

Its closed form has no matrix inverse left in it, which is what makes the routing a theorem rather
than a tuning:

```
   δb = −(1/(3·Vsat²))·S·x⁽³⁾ ,   x = R·v
```

**Routing is carried by `N` alone and is exact for every block whatever `R` is** — a product
generated by carriers into port 1 leaves port 2 through `S21` and port 3 through `S31`. Measured:
the circulator's isolated port sits at the linear path's own isolation to six decimals at 20 and
35 dB, and at 179 dB down (double-precision noise on a 44.6 V carrier) when the isolation is ideal.
The coupler's isolated port holds 5e-16 V.

`R` is the exact incident wave whenever S is REAL — the attenuator, the circulator, the in-phase and
180° couplers. For the quadrature coupler `T` is complex and the true incident wave is a Hilbert
transform of the port voltages, which no memoryless function can compute; the real part is its
memoryless projection, and the level calibration below is done against whatever `R` actually is, so
nothing observable is left approximate by it.

### brief-sys-4's Vsat one-liner is right only for a unity-transmission block

The brief gives `IIP3 = (3·PIMPc − PIM)/2`, `Vsat = ½·√(2·10^(IIP3/10)·1e-3·Z0)`. Doing the block's
own third-order arithmetic instead — carriers into `in`, product read at `out`, every port matched,
`ρ = R·G⁻¹·(I + S)·e_in` — gives

```
   Vsat² = Pc^(3/2)·|Λ| / (2·√P_im3) ,    Λ = Σ_q S[out,q]·|ρ_q|²·ρ_q
```

which **reduces to the brief's line exactly when |Λ| = 1**, i.e. a unity-gain box with `R` exact.
`|Λ|` is what the brief's version is missing: a block that attenuates, splits or projects must
distort correspondingly harder to put the stated ABSOLUTE level on its output, and working out by
how much is not the user's job. Gated over 0.01 → 30 dB of pad loss, where the stated −110 dBm comes
back at −110.0000 at every one; the brief's own line would be 30 dB out at the top of that range.

`Vsat` is in incident-wave units (√W), not volts. Converting to volts at a `Z0` port multiplies by
`√Z0`, which is exactly why the brief's volt-based line looks different and is the same statement.

### `tanh(u) − u` must not be computed as written

It IS the whole nonlinearity, and it is a difference of two nearly equal numbers at every drive a
PIM specification describes: a part quoted at −110 dBm against +43 dBm carriers runs at `u ≈ 3e−4`,
so the answer is ~1e−8 of each term and eight of the sixteen digits go. `PimOverlay` uses the series
`−u³/3 + 2u⁵/15 − 17u⁷/315 + 62u⁹/2835` below |u| = 0.1, where its next term is ~1e−12 of the result
and there is no cancellation in it. ψ′ needs no such care: `sech²(u) − 1 = −tanh²(u)` exactly.

### ψ′(0) = 0, so an S-parameter run with PIM on is EXACT, not merely close

The brief asks for agreement with the linear path at 1e−12 with PIM set 60 dB below where it could
matter. It is exact at **every** level, and for a reason worth having rather than a tolerance:
`ψ = φ − x` has `ψ′(0) = 0`, so linearising at the zero-bias operating point gives `Y` with nothing
added to it whatever `Vsat` is. Measured across eight block variants × five frequencies: worst
|ΔS| < 1e−12 between a −170 dBm and a −40 dBm specification.

That equivalence is also the sharpest available check on the `Y` derivation, because it compares an
admittance stamp against the wave constraint the same S was written into. A dropped `√Z0`, a
transposed inverse or an `(I−S)/(I+S)` the wrong way round survives every amplitude test and dies
there.

### The quadrature bucket's sign is fixed by which matrix it carries

`H[2](ω) = +j·sign(ω)`, because the bucket holds `Im(Y)` and `Im(N)`: for ω > 0 the halves recombine
as `Re(Y) + j·Im(Y) = Y` and for ω < 0 as `conj(Y)`, which is the family's own
`S(−ω) = conj(S(ω))`. brief-sys-4 writes `+j·sign(ω)` in its mechanism and brief-sys-series writes
`−j·sign(ω)` in its overview; the two disagree, and the sign is not a convention to pick — the wrong
one passes every amplitude test and fails only `arg(S31) − arg(S21) = −90°`, which it does at nine
decimals at every swept frequency.

### THE OPEN ITEM: a complex-S block's PIM is wrong in a MULTI-TONE HB, and it is an engine gap

**Closed 2026-11-13 (HB-TERMS):** every multi-tone solver and both envelope engines now carry weighting buckets, and
the gap test below became `PassiveIntermodHbTests.AQuadratureHybridsProduct_ComesOutAtTheStatedLevel_InQuadratureLikeTheSignal`
(the product at −110.0000 dBm through, split and in quadrature like the carrier). `src/Engine/RESOLVED.md` has the record;
what follows is the gap as it was.

**`HbNewton2D` and `HbNewtonNd` read `NonlinearResult.Terms` nowhere at all.** Only the single-tone
`HbNewton` honours weighting buckets (HbNewton.cs:349, :783, :811, :980). So in a two-tone run — the
analysis passive intermod exists for — a 90° hybrid with PIM on loses its `Im(Y)`, and what is left
is `Re(Y)`, which for the ideal quadrature hybrid is **exactly zero**: the block becomes four open
circuits. Measured, not argued: +43 dBm of drive delivers −276 dBm to the through port, and the
source node reads +49 dBm (the open-circuit voltage, 6 dB up) instead of +46.

The failure is loud rather than plausible, and it is gated as a known gap by
`PassiveIntermodHbTests.The90DegreeHybridsQuadratureHalfIsLostInAMultiToneRun`, which FAILS with
instructions the day the gap closes. Every block with a real S — the attenuator, the circulator,
the in-phase and 180° couplers — is unaffected and fully gated.

This is not a defect in the formulation, so brief-sys-series' "stop and report" applies rather than
its "if a block appears to need an engine change the formulation is wrong". The fix is to mirror
`HbNewton`'s bucket handling into the two multi-tone loops; **it would also repair the SDD's own
user-defined `H[w]`, which has exactly the same gap today** and is the larger reason to do it.
`src/Engine` is out of scope for this series, so it is reported and not done here.

### The `Loss = 0` standalone PIM generator cannot exist, and the nearest thing is 0.01 dB

A perfectly matched 0 dB attenuator is a wire; a wire has no Y; a component with no Y cannot be
written as the memoryless `i = f(v)` that every nonlinearity here is. `det(I + S) = 0` **exactly** —
a theorem about the object, not a limit of the implementation. Refused at construction by name, with
the remedy in the message: give it a small loss (0.01 dB is 0.1% of amplitude and invisible on any
plot) or a finite return loss, either of which lifts the degeneracy. A 0 dB coupler is a swap of port
pairs and is refused for the same reason.

**The remedy has a measured cost worth knowing.** `T = (I + S)⁻¹` diverges as the pad approaches an
ideal through (|T| ≈ 435 at 0.01 dB), and what `T` amplifies is the block's own product fed back into
its own argument, so the level error scales as `|T| × (product/carrier amplitude ratio)`:

| pad loss | −153 dBc (a datasheet part) | −100 dBc | −90 dBc |
|---|---|---|---|
| 0.01 dB | +0.0014 dB | +0.66 dB | +2.40 dB |
| 0.1 dB  | +0.0001 dB | +0.063 dB | +0.20 dB |
| 1 dB    | 0.0000 dB  | +0.0056 dB | +0.018 dB |
| 3 dB    | 0.0000 dB  | +0.0012 dB | +0.0039 dB |

At any level a passive part is actually specified at it is invisible, and one decibel of loss — still
an electrically negligible pad — removes it everywhere. Held by
`PassiveIntermodHbTests.ANearlyLosslessPadStopsBeingExact_WhenTheProductStopsBeingPassive`, which
gates the numbers in both directions so the effect cannot quietly grow. The underlying statement is
structural and worth keeping: **for a near-lossless two-port a memoryless model cannot separate the
incident wave from the reflected one**, because the port voltage alone does not distinguish them —
the same degeneracy, seen from the other side.

### `-190 dBm` is the off threshold, and borrowing the family's 150 dB would have been a bug

The rest of this family switches a non-ideality off at 150 dB, but that number is a SUPPRESSION — a
ratio, and 150 dB of it is beyond any part. A PIM figure is an ABSOLUTE level, and −150 dBm is an
ordinary claim for a good passive part; a −150 dBm threshold silently switches off a specification
the user meant. −190 sits 10 dB inside the −200 dBm default, exactly as `MixerModel`'s 90 dBm sits
inside its 100 dBm one.

**This was caught by a wrong answer, not by review.** A −150 dBm product read back as exactly zero
and was written up as a double-precision floor around −190 dBc — a plausible story, and false. With
the threshold moved, −160 dBm against two +43 dBm carriers (−203 dBc) comes back at −160.0000014.
There is no floor anywhere near there.

### Refusing PIM where it cannot live is one check at the factory's entry point

`Balun` and `Switch` are excluded by their own briefs' decisions; `Filter` and `Duplexer` will be,
because their S is frequency-dependent and a memoryless nonlinearity cannot be attached to a rational
transfer function inside one component. Those two do not exist yet, so a per-creator check would have
to be REMEMBERED when they land. `ComponentModelFactory.RefusePimWhereItCannotLive` runs once for
every type before dispatch and names whatever it caught, with the honest remedy: place an attenuator
with a small loss and the PIM specification in front of the block.

### Two smaller things that were easy to get wrong

- **`HasEvaluateInto` must be false when the block has a quadrature bucket.** The base
  `ComponentModel.EvaluateGrid`'s `EvaluateInto` shortcut fills I/Q/Dg/Dc and carries no `Terms` —
  correct for every model that took it before, silently lossy for one that has a bucket. The
  overlay opts into the fast path only when `HasQuadrature` is false.
- **The ideal 90° hybrid is an OPEN CIRCUIT at DC**, and that is recorded rather than papered over
  as the brief asks. `Z0·Y = j·(2t·Q − P)` is purely imaginary, so with `H[2](0) = 0` the block
  contributes nothing to the DC Jacobian. Every netlist that terminates its ports resistively solves
  normally; a hybrid port wired only to reactances floats, which is the ordinary floating-node case
  the DC engine's own gmin already covers and not a special case of this block. No conductance was
  added anywhere.

## The ideal power amplifier (brief-sys-5, 2026-08-31)

`AmplifierModel` (`Amp`), the one block in the system-level family with a nonlinearity of its own.
Two ports, four nets, no DC power consumption of any kind — no bias pin, no supply, no efficiency,
no thermal node, per the owner's specification.

### brief-sys-5's 9.6 dB compression figure is the CUBIC's number, not `tanh`'s

The brief states P1dB falls at `IIP3 − 9.6 dB`, calls that "the tanh limiter's own value", and gates
it "within 0.2 dB". **All three parts cannot hold together.** Computed from `tanh`'s own describing
function `(2/π)∫₀^π tanh(u·cos θ)·cos θ dθ / u = 10^(−1/20)`:

| limiter | 1 dB backoff from the intercept | at the OTHER's backoff |
|---|---|---|
| `tanh` (what this family uses) | **−8.9625 dB** (u = 0.712697) | — |
| `a₁x − a₃x³` (the textbook cubic) | −9.6357 dB (u = 0.659542) | `tanh` is only **0.868 dB** down there |

The two differ by 0.673 dB, more than three times the brief's own tolerance, so the gate as written
would fail on a correct model. The gate that shipped computes both numbers itself, by bisection on
that integral, and asserts the value `tanh` actually has —
`AmplifierHbTests.TheOneDbBackoffIsTanhsOwn_NotTheCubicsThatTheBriefQuotes`. Measured through the
real solver at three gain/intercept combinations, the compression at `IIP3 − 8.9625 dB` is
**1.0000 dB to four decimal places.**

The same fifth-order term shifts IM3 below the two-tone extrapolation, which decides how far down a
gate has to drive: **−0.058 dB at 30 dB below the intercept, −0.18 at 25, −0.56 at 20, −4.7 at 10.**
30 dB is what the 0.1 dB gates use.

### The brief's two closed forms are the MATCHED special case, and using them literally would have
### made return loss silently change the gain

brief-sys-5 gives `i_in = v_in/Zin`, `i_out = (v_out − G·ψ(v_in))/Zout` with
`G = 2·√(10^(Gain/10)·Zout/Zin)`, and separately lists `RLin`/`RLout`/`S12` as parameters. Those are
not compatible as written. A Thevenin source of `G·ψ(v_in)` behind a resistance chosen to produce a
stated `S11` and `S22` delivers

```
   |S21| = √(10^(Gain/10)) · (1 + S11) · (1 − S22)
```

so a 20 dB amplifier given a 10 dB INPUT return loss becomes a **22.4 dB** amplifier and one given a
10 dB output return loss becomes **17.3 dB** — neither of which the user typed, and a datasheet
states gain and return loss as independent measurements. A finite `S12` breaks it further: with a
reverse path the port resistances no longer produce the stated `S11`/`S22` at all.

What shipped instead: the block's S-matrix is the four numbers the parameters name, and its
admittance is derived from it in closed form for the 2×2 case,
`ỹ = (I + S)⁻¹(I − S)`, `Y[p,q] = ỹ[p,q]/√(Z0_p·Z0_q)`. **It reduces to the brief's four terms
exactly** when `S11 = S22 = S12 = 0` — `Y11 = 1/Zin`, `Y22 = 1/Zout`, `Y21 = −G/Zout` with the
brief's own `G` — and every entry is the typed number at every combination.
`AmplifierSParamTests.AStatedReturnLossAndIsolationComeBackAsThemselves` gates the gain across the
mismatched rows, which is the assertion that would fail on the literal form.

`Vsat` carries the same correction, `× (1 + S11)`: an intercept is referred to AVAILABLE input
power, and the port voltage at a given available power is `(1 + S11)` times its matched value. The
factor is exactly 1 at the default return loss, where the expression is the brief's bit for bit.
It is exact for a unilateral amplifier at any `RLin`; with a reverse path the input voltage also
depends on what the load reflects, and no memoryless coefficient can carry that.

### The amplifier is `Linear` on the INSTANCE at its default intercept — the brief says
### `ModelKind.Nonlinear`, and the brief's own gate cannot be met that way

"Ideal is exactly linear: at IP3 = 200 a single tone driven hard produces no harmonics at all —
**assert their absence, not their smallness**." Absence is only available if the block never enters
the nonlinear partition. So `Kind` is read off the instance, exactly as `IdealSBlockModel` already
does for PIM: with `IP3` at its default the amplifier takes the family's wave-constraint stamp,
costs nothing in HB, and `nl.NonlinearComponents` is EMPTY. +20 dBm into a 20 dB amplifier gives
40.000000 dBm at the fundamental and an exact double `0.0` at every harmonic 2 through 5.

`IdealSBlockModel.Kind` stayed `sealed` and grew one hook, `protected virtual bool
HasOwnNonlinearity`, so the rule the base owns is still "a block is Linear unless SOMETHING in it is
not" and all the routing hangs off that one answer rather than off which mechanism supplied it.
`Stamp`'s early-out is now `if (Kind is ModelKind.Nonlinear) return;` rather than a `_pim` test.

**The "off" test reads the number the user TYPED, before `IP3Ref` is applied.** 200 dBm
output-referred on a 20 dB amplifier converts to 180 dBm input-referred, which is BELOW the 190 dBm
threshold — a threshold applied after the conversion would leave a freshly placed amplifier
nonlinear, carrying a limiter nobody asked for, on the default document.

### The one refusal belongs to the NONLINEAR form only

`det(I + S) = (1+S11)(1+S22) − S12·S21` vanishes when the reverse loop gain reaches unity. A
component with no Y cannot be written as the memoryless `i = f(v)` every nonlinearity here is, so
that is refused by name at construction — but **only when an intercept was also asked for.** The
LINEAR amplifier stamps the definition of S and has no such degeneracy, and refusing it too would
refuse a configuration that stamps and solves perfectly well. That is the honest split: an
oscillator has a small-signal S-matrix and does not have a memoryless large-signal one.

### The limiter and the intercept arithmetic are now one implementation

`ThirdOrderLimiter` (internal, `src/Core/Devices/`) holds `SaturationVolts(iip3Dbm, zRef)` and the
`tanh` limiter with its slope; `MixerModel` and `AmplifierModel` both call it. The expressions were
moved verbatim, so the mixer is **bit-identical** — held both by its own unchanged suite and by
`AmplifierModelTests.TheMixerAndTheAmplifierLimitAtExactlyTheSameScale`, which compares the two
models' scales with an EXACT `Assert.Equal(double, double)` rather than a tolerance. Only the "off"
threshold stayed per-component, because the sentinel differs: the mixer's `IIP3` default is 100 dBm
(threshold 90), the amplifier's `IP3` is 200 (threshold 190).

### `Assert.Equal(expected, actual, 1)` is not "within 0.1 dB"

xUnit's decimal-places overload ROUNDS both sides, so it refused a measured −60.0578 dBm against a
predicted −60.0000 — an error of 0.058 dB, comfortably inside the brief's 0.1 dB, and not noise but
`tanh`'s fifth-order term at the chosen backoff. Every dB comparison in `AmplifierHbTests` goes
through a `NearDb(expected, actual, tolDb, what)` helper that compares a difference against a
tolerance stated in dB, and prints the signed error either way.

### Gates

`tests/Core.Tests/Devices/AmplifierModelTests.cs` (S-matrix from the typed dB, the brief's own
voltage-gain algebra done in the test, the limiter law, both intercept references, the refusal, the
mixer bit-identity), `tests/Engine.Tests/Devices/AmplifierSParamTests.cs` (S21 at three gains × three
`Zin`/`Zout` combinations to 1e−9 through a real solve; unilateral and matched with nothing stamped;
the linear and linearized stamps agreeing to 1e−12; flat from 1 Hz to 100 GHz),
`tests/Engine.Tests/HarmonicBalance/AmplifierHbTests.cs` (the intercept both ways and agreeing, the
3:1 slope over 15 dB, the compression point, absence of harmonics at the default, and a
pad/amplifier/pad cascade against the standard cascade formula computed in the test), and
`tests/Ui.Tests/SystemBlockElaborationTests.cs` (a freshly placed tile, including that `IP3Ref`
survives as an enum NAME through extraction and elaboration).

## The ideal filter and the duplexer (2026-08-31)

`FilterModel` (`Filter`) and `DuplexerModel` (`Duplexer`), with the polynomial core in a new
**`src/Core/Systems/`** folder — namespace `CircuitRF.Core.Systems`, three files:
`FilterPrototype` (the response families), `FilterNetwork` (the transformations and the flat
insertion loss), `EllipticPrototype` (the one family needing new mathematics). The models stay in
`src/Core/Devices/System/` with the rest of brief-sys-2's family.

### The prototype is evaluated at a transformed Ω, never as a transformed polynomial

The response is `S11 = α·F(jΩ)/E(jΩ)`, `S21 = β·P(jΩ)/E(jΩ)`, `S22 = −α·F(−jΩ)/E(jΩ)`, with the
lowpass/highpass/bandpass map supplying Ω from ω. **The bandpass transformation doubles the degree
and nothing in the code doubles**: the degree lives in the map, so an `Order = 3` bandpass evaluates
the same four-coefficient `E` a lowpass does. That is also what keeps every prototype-level relation
valid after the transformation — Ω is real for real ω under all three maps.

**`S22` is derived rather than asserted.** Losslessness plus reciprocity gives
`S22 = −conj(S11)·S21/conj(S21)`; with real coefficients `conj(X(jΩ)) = X(−jΩ)`, and with `P` even
(true of all five families) the `P` factors cancel and what is left is the line above. Writing
`S22 = ±S11` from the parity of `F` gives the same answer for the all-pole families and is a parity
assumption that holds until it does not. The gate that catches a wrong `S22` PHASE is column
orthogonality, `S11·conj(S21) + S21·conj(S22) = 0`; every magnitude comparison in the file is blind
to it.

**One `SpectralScale` computed from leading coefficients replaces five per-family normalisations.**
`λ` in `Q(s) = λ·E(s)E(−s)` is `Q[0] / (E·E(−s))[0]`, and `β = 1/√λ`, `α = ε·β`. Getting it wrong
scales the whole response rather than distorting it, which is exactly the error a family-by-family
derivation makes and a closed-form magnitude gate then catches at every frequency at once.

**`F`'s sign is a free choice and is pinned.** Negating `F` gives the dual network — equally
lossless, equally reciprocal, the same magnitudes. It is normalised to a positive leading
coefficient so a highpass at DC is an OPEN at port 1 (the series-first ladder), and `P` is
normalised on its LOWEST-order term so a lowpass at DC is `S21 = +1` rather than `−1`. The two ends
of `P` can disagree in sign, so which end is chosen matters.

### Four of brief-sys-6's gates are not true as written

Each is now gated on what IS true, with the reason in the test's own remarks.

1. **"Every family reaches 20·n dB per decade far into the stopband" — three of five.** Inverse
   Chebyshev and elliptic put their transmission zeros on the jω axis, which is what buys the sharp
   transition; the price is that the far stopband LEVELS OFF at the stated floor. At even order the
   ultimate slope is 0 dB/decade; at odd order it is 20 dB/decade for **every** n, because only the
   one zero that went to infinity is left. Gated on the floor instead, and the odd/even split is its
   own test.
2. **"Highpass at ω = 0 is an exact open" — not at even order for those same two families.** An
   even-order inverse Chebyshev highpass at DC is a `−Astop` pad, not an open, and its bandpass
   likewise. It is still exactly lossless there, which is what the replacement gate asserts.
3. **"The passband has exactly n ripple extrema" — the honest count is two numbers.** Over the whole
   prototype passband `[−1, 1]` there are exactly `n` touches of 0 dB (the reflection zeros, the
   "n ripples") and exactly `n + 1` of `−Ripple`, two of which are the band edges; the interior
   turning points number `2n − 1`. All three are asserted, so the arithmetic is visible rather than
   folded into one number that could be right for the wrong reason.
4. **"Each duplexer arm reproduces the standalone filter's S21 to 1e-9 in its own passband" — the
   measured disagreement is up to 0.144 in amplitude.** See below.

Also: **`Fc` means a different thing for inverse Chebyshev.** It is the STOPBAND edge (where `Astop`
is first met), not the passband edge — the standard convention for the family, and the reason it is
excluded from the "elliptic reaches the floor soonest" comparison: at Ω = 1 it is there by
definition, and the two families are not being asked the same question.

### The duplexer's arms are loaded by the far arm's REACTANCE, not by an ideal open

brief-sys-6 says "the rational reflections here do carry the right phase, so the ideal junction
behaves". Measured: an out-of-band ideal bandpass arm has `|S11| = 0.999999967` — nothing is
dissipated, which is what "ideal" buys — but its ANGLE is **−23.0°** at the neighbouring band's
centre, and a unit-magnitude reflection at a non-zero angle is a reactance. It loads the junction, so
the near arm's transmission is not the standalone one: worst `|ΔS21|` **0.144** for adjacent bands
(0.90–1.00 against 1.10–1.20 GHz, order 5), **0.040** when the bands are widely separated
(0.80–0.90 against 1.30–1.40 GHz), where the angle has walked in to −7.7°. That is the same
statement as "a real duplexer needs a phasing line", and it is why placing a `TLIN` in the arm is the
right answer rather than a hidden length inside the component. It also shows in the ANT match:
**−12.0 dB** worst across the TX band, **−11.5 dB** across the RX band.

**The exact gate replacing it: the duplexer equals two `Filter` instances wired onto the same net,
bit for bit, at every frequency.** That is the executable form of "no new mathematics at all", and
unlike the brief's version it is exact. `IdealSBlockModel.Stamp`'s body was lifted into a public
static `StampWaveConstraints(mna, nodes, s, z0, branchOut, nodeOffset, portNodes)` so the duplexer
calls the family's own stamp twice with `portNodes` `{0,1}` and `{0,2}` — four branch currents, no
internal node. `DuplexerModel` derives from `ComponentModel`, not from `IdealSBlockModel`: that class
is "one component, one S-matrix" and this component is two.

Measured TX→RX isolation at order 5 with the default band plan: **−88.7 dB** at the TX band's lower
edge falling to **−63.1 dB** at its upper edge, and −57.2 dB at the RX band's lower edge — worst
**−57.2 dB** across both bands. There is deliberately no `Isolation` parameter; the only thing
derivable is that the leakage cannot beat the far arm's own rejection at the same frequency (it
tracks it about 6 dB better, the junction having divided the drive), and that is what the test
asserts.

### Elliptic shipped (D6): the degree equation is solved through the NOME, not by iteration

`EllipticPrototype`, ~170 lines, and it did not need the pole/zero formulas at all — only the ZEROS
of the elliptic rational function, handed to the same `FromCharacteristic` road the other families
take. With `k1 = ε_p/ε_s` and `k = 1/ξ`, the degree equation `n·K(k')/K(k) = K(k1')/K(k1)` becomes
`q = q1^(1/n)` in the nome `q = exp(−π K'/K)` — one exponential, written as
`exp(−π·K1'/(n·K1))` rather than `Pow(q1, 1.0/n)` so a demanding specification cannot underflow `q1`
to zero and return an infinitely selective filter in silence. `k` comes back through the
theta-function series `k = (θ₂/θ₃)²`. What was needed: `K(m)` by AGM, Jacobi `cd` by the DESCENDING
Landen transformation (the ascending series loses accuracy exactly as `k → 1`, which is the
selective end every elliptic design lives at), and the zeros `ζ_m = cd((2m−1)K/n, k)` with the poles
at `ξ/ζ_m` from the inversion relation. Roughly a third of a day, well inside the brief's stop-and-
report threshold.

Verified against the two properties that DEFINE the family and nothing else shares: passband
equiripple in exactly `[−Ripple, 0]` dB and stopband equiripple at exactly `−Astop`, both to 6
decimal places, at n = 2…7 and four ripple/floor combinations. Measured transition edges (which are
`ξ`, so finding them also checks the degree equation was solved): 0.1/40 dB gives ξ = 12.82 at n = 2,
3.52 at n = 3, 1.66 at n = 7 for 0.1/80 dB. At n = 5 and 0.1/60 dB it reaches −60 dB at ω = 2.04
against Chebyshev's 3.41, Butterworth's 3.98 and Bessel's 15.57.

**n = 1 elliptic has no finite transmission zero** and is the first-order Chebyshev; its stopband
edge is at ξ = ε_s/ε_p, which is 655 for 0.1/40 dB. Not a defect — there is nowhere to put a zero.

### Bessel needed a spectral factorisation of its own, and the double zero is divided out exactly

There is no `N(Ω)` to rewrite, so `F` comes from Feldtkeller directly:
`F(s)F(−s) ∝ E(s)E(−s) − β²`. That polynomial is even and vanishes to SECOND order at `s = 0` —
`|S11|` is zero at DC and the zero is double, as a spectral density's axis zero must be. The two
factors of `s` are divided out by dropping two coefficients (the constant term is zero by
construction, the `s¹` term by evenness) rather than left for a root finder to discover
approximately; what remains has no imaginary-axis roots, which is the case `MatchPrototypes.Hurwitz`
handles cleanly. Measured `τ(0) = 1.000000000000` at every order 1…7.

**Bessel's gate is group delay and a fixed tolerance is the wrong shape for it.** The delay error
goes as `ω^2n`, so any single number is slack at high order and impossible at n = 1, where
"maximally flat" buys exactly one vanishing derivative and `τ = 1/(1+ω²)` is already 2% down at a
sixth of the corner. It is gated instead as a measurement across orders — the band over which the
delay stays within 1% of DC must GROW with every order, and does: **0.101, 0.564, 1.205, 1.934,
2.713, 3.525, 4.362** for n = 1…7.

### Reuse, and what moved

`MatchPrototypes.Hurwitz` is now `public` — the filter's `E(s)` is the Hurwitz factor of `|E(jω)|²`
in precisely the sense the match synthesis already meant, so a second root-find that could disagree
with it was not written. `ChebyshevT` and `ReverseBessel` MOVED from `MatchPrototypes`'s privates
into `MatchPoly` (both were needed twice over); two copies of a three-term recurrence would never
disagree noisily, they would disagree in the last digits of one family's stopband.

### `Zin ≠ Zout` is free, and that is the whole reason this is not a ladder

A doubly-terminated LC ladder cannot take an arbitrary source/load impedance ratio — the termination
ratio is fixed by the family and the order — so a synthesised filter would have had `Zin`/`Zout` as a
constrained pair with refusals attached, which is `MatchModel`'s territory and already lives there.
Stamped as its S-matrix, the reference impedances are simply what S is defined against: any pair
works, there is no feasibility question, and the block is a lossless impedance transformer in the
bargain. Gated by measuring a `Zin = 50`, `Zout = 25` filter in a UNIFORM 50 Ω system and
renormalising it back onto (50, 25) with arithmetic written in the test.

### `IL` dissipates rather than redistributing

It multiplies `S21` and leaves `S11` and `S22` alone, so `|S11|² + |S21|² < 1` — which is what a real
filter's loss does. A lossless run is exactly unitary, to 1e-12, across every form and family.

### Two smaller things worth not rediscovering

- **A leading `+` continuation line in a `.cnl` is silently DROPPED.** The continuation marker is a
  TRAILING BACKSLASH; a line starting `+` has no `Type:Name` colon, so `ParseInstanceLine` returns
  without a word. Cost an hour here: every parameter on the continuation defaulted, and because the
  tile defaults and the factory fallbacks agree on purpose, the first several gates PASSED on the
  wrong netlist. Not fixed — it is `CnlReader`'s business, not this brief's — but it is the same
  shape as the trailing-`;`-comment trap already recorded above.
- **`Assert.Equal(double, double, int)` rounds both sides**, so two doubles differing in the last bit
  can fail at 12 places when they straddle a rounding boundary. Unitarity is asserted with an
  explicit `Math.Abs(power - 1.0) < 1e-12` instead.

### Gates

`tests/Core.Tests/Devices/FilterPrototypeTests.cs` (every family against its textbook formula in
TRIGONOMETRIC form — `cos(n·acos x)` / `cosh(n·acosh x)`, a different route from the recurrence the
production code builds from; the structural counts; the transformations; the limits; the refusals),
`tests/Core.Tests/Devices/FilterModelTests.cs` (which entries reach the matrix and where, the
duplexer's four branches on a shared node, the conjugate-symmetry rule),
`tests/Engine.Tests/Devices/FilterSParamTests.cs` (the measured S against the stated S at 11
family/form pairs; unitarity; the three DC limits SOLVING; the renormalisation; the duplexer as two
filters, bit for bit),
`tests/Engine.Tests/HarmonicBalance/FilterHbTests.cs` (a two-tone signal through bandpass, highpass
and the duplexer, each tone at the level the response states AT THAT FREQUENCY, and nothing created
anywhere), and `tests/Ui.Tests/SystemBlockElaborationTests.cs` (a freshly placed tile, including that
`Response` and `Form` survive as enum NAMES through extraction and elaboration, four times over on
the duplexer).

---

## Complex port impedances on the ideal system blocks, and the Circulator's per-port detune (2026-08-31)

Owner report: a `Filter` with `Zin = 5+j100` "does not seem to respect a complex Zin", and a
suspicion that `Zout` and other components were the same. Both true, plus a design question about
detuning a circulator's match that turned into a component parameter.

### The bug is not "the imaginary part was dropped" — the whole value was

Every creator in `ComponentModelFactory` reads its numbers through a local helper of the shape

```csharp
double P(string name, double fallback) =>
    parameters.TryGetValue(name, out var v) && v.Kind == ValueKind.Real ? v.AsReal() : fallback;
```

`5+j100` parses (the tokenizer has an implicit-`j` rule, `Parser.cs:95`), evaluates, and arrives as a
perfectly good `ValueKind.Complex` — which **misses the `Real` test and takes the fallback**. The
filter was therefore built at **50 Ω**, not at 5 Ω, not at |Z|, not at anything the user could
recognise as a rounding of what they typed. Nothing was reported. The only symptom available is a
response that does not look like the one asked for, which is the hardest kind of bug to attribute:
the number is on screen, in the netlist, in the `.cws`, and gone by the time the model exists.

**The general lesson, which outlives this component family: a "read it if the kind matches, else use
the default" helper turns a TYPE error into a SILENT VALUE substitution.** `RefuseComplexWhereOnlyRealFits`
now refuses a complex value on a parameter that can only be read as a real number, naming both — for
a positive list of audited types, deliberately not blanket, because `Z_Port`, `Chain` and the tone
sources forward every unrecognised numeric parameter into the expression scope and legitimately
consume complex ones there.

### Reference impedance vs presented impedance: the parameter NAME decides

Kurokawa power waves — which `SParameterEngine` already extracts S with (`SParameterEngine:450`) —
have `S_pp = 0` ⟺ `Z_seen = conj(Z0_p)`. So the reference impedance and the impedance a port
PRESENTS differ by a conjugate, and one of them has to be the number a user types. The rule is:

- **`Z0`** (Atten, Switch, Circulator, Coupler; Balun's `Zunb`/`Zbal`) **is the reference.**
- **`Zin`/`Zout`** (Filter, Amp) **and the Duplexer's `Zant`/`TxZ`/`RxZ` are what the port
  PRESENTS.** Those three classes conjugate on the way into `base(...)`, and that is the only place
  a conjugate appears in the family; the stamp is the textbook form either way.

So `Zin = 5+j100` presents 5+j100 and is conjugate-matched by a `Term` at `5-j100`. **This was
shipped the other way round for a few hours and the owner caught it** — worth recording because the
argument for the other convention is genuinely attractive (a `Term` at the same value as `Zin` then
reads the prototype's own S11, block and measuring port agreeing by construction) and it is wrong
anyway: a parameter called `Zin` names an input impedance, and a designer knows what their part
presents, not what reference someone defined its S against.

**Measured, with a real 50 Ω probe, so the answer depends on no convention:** `Zin = 5+j100` →
port 1 presents 5.013 − j99.772 under the first spelling and 5.013 + j100.228 under the shipped one.
That measurement is now `ZinIsTheImpedanceThePortPresents`, and it is the assertion that decides
which way the family goes — a comparison of the model with its own definition cannot.

### The stamp generalises with one conjugate, and must not move a real block by an ulp

`(v_p − conj(Z0_p)·i_p)/√Re(Z0_p) = Σ_q S_pq·(v_q + Z0_q·i_q)/√Re(Z0_q)`. Rule 2 becomes
`Re(Z0) > 0`. Rule 1 (`S(−ω) = conj(S(ω))`) extends to the reference impedance too, since a physical
reference is conjugate-symmetric; `Z0At(ω)` is that, and is as inert on today's engine paths as rule
1 already was.

**The trap:** `-conj(Z0)/√Re(Z0)` and `-Z0/√Re(Z0)` are algebraically `-√Z0` for a real reference and
are NOT bit-identical to it. Written the general way, two existing gates went red on the last digit
(`-7.375355307487728` vs `...27`). The coefficients are now precomputed per port with an explicit
`Imaginary == 0` branch that keeps `√Z0` for a real reference, so every block that existed before
stamps the bits it always did.

### The nonlinear half refuses, and the Amp's own default puts it on that side

`PimOverlay` and `AmplifierModel`'s compression are a real `i = f(v)` built from a real admittance
matrix; a complex reference makes that admittance complex, which is a second quadrature bucket and a
second calibration rather than a wider type. `RefuseComplexZ0` refuses at CONSTRUCTION, naming the
instance and the port — and quoting the value in the spelling the USER typed
(`PortParameterIsPresentedImpedance` decides which of the conjugate pair to print, or the message
shows a sign of reactance that contradicts the screen).

**Consequence worth stating plainly: the `Amp` tile's default `IP3` is 40 dBm, not 200**, so a
freshly placed amplifier is nonlinear and a complex `Zin`/`Zout` on one is refused until `IP3=200`.
That is the scope line, and it is a test rather than a sentence.

### `IL` is unaffected by any of this, and it was checked rather than assumed

With `Zin = 5+j100` / `Zout = 20-j35`, conjugate-matched at both ends, `IL` is an exact 1:1 loss on
`|S21|`: measured −10.000000, −3.000000, −1.000000, −0.500000 dB at five passband frequencies, with
`S11` bit-identical to the lossless run. It multiplies S21 in the block's own frame, and a
conjugate-matched measurement is that frame.

### The Circulator's per-port VSWR/Ang, and why `Z0` cannot do that job

`VSWR1..3` with `Ang1..3` set that port's own `S_pp = ((VSWR−1)/(VSWR+1))∠Ang`. `VSWR = 1` means
"not stated" and the port falls back to the isotropic `RL`, so nothing changes for a design that
never touches them. Frequency-flat, which keeps the block memoryless so PIM still works over it.

**Reusing `Z0` was the obvious answer and it is wrong, for a reason that is a property of the NETWORK
and not of the matrix.** With the ideal permutation S and all three ports in `Z_L`, a wave entering
port 1 leaves at port 2, reflects, circulates to port 3, reflects again, and only then returns — so

```
Γ₁ = conj(ρ²)      with   ρ = (Z_L − conj(Z0)) / (Z_L + Z0)
```

in the block's own frame, plus a further reference change before a 50 Ω system measures it. Verified
against an independent 6×6 solve at five values of `Z0` before it was written down; the first
statement of it in these notes ("magnitude squared, phase doubled") was right about the mechanism and
wrong about the frame, and the numbers caught that.

### Gates

`tests/Engine.Tests/Devices/ComplexReferenceImpedanceTests.cs` (the presented impedance, measured;
the conjugate-vs-equal termination pair; unitarity with a complex reference; `Zout` read separately;
`IL` as a 1:1 loss; the refusals, and the parameters that are NOT refused so the check cannot be
satisfied by refusing everything), `tests/Core.Tests/Devices/CirculatorDetuneTests.cs`,
`tests/Engine.Tests/Devices/CirculatorDetuneSParamTests.cs` (what a PA on port 1 sees, and the
`conj(ρ²)` closed form for the rejected design).

## Behavioural sources: what a real library file actually needed (2026-09-01)

`docs/sonnet-briefs/brief-spice-behavioural-sources.md`, measured against four supplied library
files. **45 subcircuits, 1 importable before, 33 after.** The brief predicted 22, and 37 once
`time`-in-a-condition was read as steady state; the difference is entirely accounted for below, and
in both directions.

### The two cheapest fixes were not in the brief at all, and one of them was worth 28 subcircuits

**This dialect writes the logical connectives with ONE character.** `V(a) > 0.5 & V(b) < 0.5` is an
AND; circuitRF spells it `&&`. The parser stopped at the character with *"Expected '&&'"*, the value
was unreadable, the element was refused, and one refused element refuses the whole subcircuit —
**28 of one gate driver's 34 subcircuits**, every logic block in it. It is a pure spelling change
(circuitRF has no bitwise operators at all, so neither character can mean anything else), and it was
invisible in the brief's own measurement because that measurement stopped at "the element is of a
kind this reader does not read".

**The dialect is case-insensitive and circuitRF is not.** `IF(…)`, `MAX(…)`, `TANH(…)` parse cleanly
as calls to unknown functions and then fail at SIMULATE time with "unknown function" — long after the
file was read, in a message naming neither the file nor the element.
`SpiceExpression.CanonicaliseFunctionNames` re-spells a name **only when a bracket follows it** and
only when it is one of circuitRF's own (`KnownFunctions`), so a parameter or a net called `MAX` is
left exactly as written. `arctan`/`arcsin`/`arccos` join `sgn` in the alias table, which carries pure
spelling changes and nothing else.

### `time` in a condition: the COMPARISON is what is read, not the conditional around it

The brief says `if(time > 0, a, b)` → `a`. That rule is wrong on real files, and wrong in the
direction that converges. A gate driver writes

```
E_Q Q 0 VALUE={IF( V(S) > 0.5 & V(R) < 0.5, 1, IF( (V(R) > 0.5) | TIME < 1NS, 0, …))}
```

where `TIME < 1n` is **false** in steady state, not true — taking the then-branch sticks that output
at 0 forever, which is a different circuit that solves. `SpiceExpression.RewriteTimeConditions` works
at the AST level and replaces only the comparison (`>`/`>=` → true, `<`/`<=` → false, `==` → false,
`!=` → true, mirrored when `time` is on the right), leaving the rest of the condition to decide. Each
one is noted individually.

Two ordering traps in that pass, both silent:
- **Literals must be normalised BEFORE it**, because it parses the expression and circuitRF's parser
  cannot read `1n`. Left in the old order, `time < 1n` failed to parse, was returned unchanged, and
  was then refused for naming `time` outside a comparison — which is not what the file says.
- **It only re-prints when something changed.** Every other expression keeps its exact text, so
  nothing is re-spelled merely for passing through a printer.

### A refusal is worth more than an import when the alternative is a solver exception

With the file's own `.func`s substituted, **any call left in an expression is one circuitRF does not
have**, and the translator refuses it there by name. That took the importable count from 36 to 33 —
and the number that reach a DC operating point from 2 to 22, because every one it removed was a
subcircuit that imported and then threw from inside the solver.

### Measured after-counts

| File | `.subckt` | importable before | after | reader notes before → after |
|---|---|---|---|---|
| A — power switch | 2 | 0 | **2** | 14 → 0 |
| B — switch + diode library | 6 | 0 | **6** | 56 → 4 |
| C — gate driver | 34 | 1 | **22** | 171 → 9 |
| D — power switch + core | 3 | 0 | **3** | 17 → 0 |

**33 of 45.** The 12 that remain trace to exactly three causes, all deliberate: a `TABLE(…)` transfer
(7 subcircuits, refused as a table), two voltage-controlled switches, and one source that reads
`V(TIME)` as a delay ramp — which has no steady-state value at all and is refused by name.

**22 of the 33 reach a DC operating point**, measured in a scratch harness that flattens each
definition and grounds every port through 1 MΩ. Two logic-macromodel blocks do not converge, which is
`spice-models.md` §13's own open question 2 answered: a device built from ~100 `if()` sources is
discontinuous by construction. The remaining failures are the harness's own — flattening loses the
per-cell parameter scoping a real import keeps.

## Four reader/translator defects found by reviewing the above (2026-09-01)

**The 33-of-45 figure above was measured BEFORE these, and two of them refuse strictly more.** The
`time`-taint refusal and the narrowed device-equation function set both turn a definition that
imported-and-then-failed-at-simulate into one that is refused at the file, which is the trade this
whole exercise keeps making deliberately — but it means the after-count needs re-measuring against
the owner's own files before it is quoted again. Nothing here can raise it.

All four are the same shape — something read correctly and then answered for by the wrong rule — and
three of the four are silent.

**A stated DC value lost to a waveform on the same line.** `V1 a b AC 1 DC 5` read as **0 V**.
`TryReadIndependentSource` stopped at the first thing that looked like an answer (`dc is null` in the
loop condition), and the AC branch's own `dc ??= "0"` was that thing — so the result depended on
which of the two was written first, and a bias supply silently became a short. The whole word run is
read now, with what the line STATES (a `DC` keyword, a `DC=` binding, or the positional value)
beating what a waveform merely CONTRIBUTES.

**`,IC=` splitting reached a comma that was not one.** The rule exists for `CQB b 0 1u,IC=0`, where
the tokeniser leaves the value and the initial condition in one word. It was written as "split at any
top-level comma", which also splits `TC=0.1,0.2` — one assignment — leaving a bare `0.2` that the
element rule then reported as an unexpected extra word. The tail now has to say what it is; the `=`
may be a separate token, because this dialect allows spaces around one.

**`time` one hop away from the element was not refused.** The reader refuses `time` written on an
element line. Through a `.param` the element's own text names no time at all — `.param tr = time*2`
then `R1 a b {tr}` — so nothing on the line could see it, and `CarryGlobals` then put the unevaluable
variable on **every cell in the file**, including every cell that never mentions it.
`SubcircuitTranslator.RefuseTransientTime` follows the taint to a fixed point through the definition's
own parameters and variables and refuses only an element that actually READS one; a global that is
tainted is not carried at all. A default no call site uses is still a default.

**One function list served two evaluators that do not implement the same set.** `KnownFunctions`
carried the rounding family (`floor`, `ceil`, `round`, `int`), which `Evaluator` has and
`SddEvaluator` and its two compiled counterparts do not — they carry a DERIVATIVE alongside every
value, and a step function has none. So `UnknownCall`, whose whole purpose is to move an "unknown
function" from inside the solver forward to the file, waved `INT(V(a,b))` through import and let it
throw at simulate time. `SpiceExpression.DeviceEquationFunctions` is the subset a device equation may
call, and the check asks which evaluator will actually run the value.

## A capacitance that varies with its own voltage (2026-09-01)

`spice-models.md` §9.5's third charge spelling, and the one whose failure mode is silent: **`C = f(v)`
declares the small-signal CAPACITANCE, so the stored charge is `∫₀ᵛ f(u) du` and NOT `f(v)·v`.** The
two agree only for constant `f`, and the wrong one converges and produces plausible numbers.

A polynomial has that integral exactly and `NonlinearCModel` already performs it, so
`SpiceChargeSpelling.CapacitorCapacitance` reads the value as a polynomial in the device's own port
voltage — on the AST, so `C0+C1*v`, `v*C1+C0`, `C1*v^2/2` and `-(C1*v)` are all read for what they
are, and a coefficient may itself be any expression that senses no voltage. Anything else is
**refused by name**, with the spelling that has no conversion to get wrong (`Q={…}`) — including a
capacitance that reads somewhere else in the circuit, which is a different device entirely rather
than a harder integral.

`.model` cards with `VC1`/`VC2` are the same physics through the card path and were **not** built:
`ModelCardCellBuilder.SymbolFor` maps a card type to a symbol without seeing its parameters, so
routing a `CAP` card to `NonlinearC` conditionally is a change to that mapping's shape rather than an
addition to it. No measured file uses the spelling.

## `false || true` was FALSE (2026-09-01)

Found while chasing the above, and it has nothing to do with the SPICE reader.
`Evaluator.EvalLogic` short-circuited correctly and then combined the two operands with
`Value.And(l, r)` under a comment saying that "works for both since we already short-circuited". It
does not: `&&` reaches that line only with a true left (so the answer is the right operand), and
`||` only with a FALSE left — where `And(false, r)` is always false.

So **every `||` whose first alternative did not hold answered false**, in every expression circuitRF
evaluates: cell parameters, variables, measurements, SDD equations. Nothing threw and nothing was
reported; a conditional simply took its else-branch. Four of the eight rows of the truth table had
never been exercised anywhere in the suite.

The fix is `return r;` — after the short-circuit has not fired, the result IS the right operand, for
both operators and for the same reason. Gated by `LogicalOperatorTruthTableTests`, which asserts all
eight rows rather than the two that used to be tested.

## `.func` is inlined at TRANSLATION time, not at model construction (2026-09-01)

`UserFunctionInliner` substitutes a `UserFunction`'s body at its call site with the arguments bound.
The brief placed this at `CompiledSddExpr` construction; that is too late for the gesture that
matters. **An imported subcircuit becomes a cell FOLDER on disk, and there is nowhere in it for a
function definition to live** — `UserFunction` exists only on a `TestBench`, one flat namespace for a
whole design. A written cell whose equations still called `ni(T)` would resolve only in a design that
happened to declare `ni`, and would collide with any other file that declared one.

So `SubcircuitTranslator` inlines into everything it emits, and the cell is self-contained. The
SDD-side inlining exists as well (`ComponentModelFactory.CreateSddModel`, which already received the
function list and ignored it) so a hand-written `.cnl` can call a `.func` too; it is a no-op once
translation has run.

**Two things that make inlining safe rather than merely convenient:** substitution DUPLICATES an
argument once per occurrence, so it is exponential in nesting depth — the expanded node count is
budgeted and refused **by name and by number** rather than truncated, because a truncated equation is
a different device that still evaluates. And a function defined in terms of itself is refused with
the chain that got there, because there is no depth at which it terminates.

## A file's global `.param`s become the CELL's variables (2026-09-01)

`SubcircuitTranslator.TranslateAll` read `Library.Cells`, `ModelCards` and `IncompleteCells` and
nothing else, so every `.param` written outside a `.subckt` was parsed correctly and then discarded
by both consumers. They are now carried into the definition's own `Cell.Variables` rather than pushed
into the design's globals: a design has ONE global namespace, and two library files that each declare
`Rd` would meet in it silently. A name the definition already declares is skipped — a variable
binding over a cell parameter would seal that parameter shut, which is the whole point of the
parameter gone.

## `TEMP` resolves because the elaborator always binds the ambient (2026-09-01)

`Temperature.AmbientGlobalName` is `"temp"`, and `ResolveAmbient` reads it from
`TestBench.GlobalVariables` — so a design that does not state one has the ambient as a NUMBER and no
name for it. `Elaborator` now binds `temp` into the global scope when nothing else does, so an
expression naming it resolves everywhere. A design that states its own `temp` is untouched.

**`temper` lands there too (2026-11-08).** It is the dialect's other name for the circuit temperature
in °C, and a kit's model cards write it inside a temperature law (`tf = '…*((temper+273)/300)**0.7'`).
Unbound, the whole value reached a compiled model as text and the run stopped at "expects a number".
It is in the alias table onto `temp` now. A file DECLARING `temper` is not normalised: the dialect
reserves the name. Gate: `SpiceReaderHygieneTests.H10b_TemperIsTheSameVariable`.

The reader's half is a spelling change (`TEMP` → `temp`, via the alias table) plus the same
normalisation applied to a `.param`/`.subckt` DECLARATION of that name — circuitRF's scopes are
ordinal, so a file writing `.PARAM TEMP=40` and `{TEMP}` would otherwise declare one name and
reference another.

## An `ExtDevice` ran at its worker's 300 K whatever the design's `temp` (2026-11-08)

`CreateVerilogAModel` sends the device temperature to a worker, in kelvin, under
`DeviceWorkerProvider.ReservedTemperatureKey`. `CreateExternalDeviceModel` sent none, and the factory did not even pass
it the ambient, so the OSDI worker set every kit device up at its own default of 300 K: a kit resistor read the same at
any `temp`. The ambient now goes the same way when the provider is a `DeviceWorkerProvider`, which lifts the key out
at `create`. An in-process provider is not sent it, by the `__` rule beside it, and `Temp`/`Dtemp` are not read on this
path, where they are the provider's own names. The default ambient, 26.85 °C, is exactly 300 K, so a design that states
no `temp` gets the numbers it got before. On a kit's compiled resistor R(T)/R(27 °C) now follows the model's own
`tc1`/`tc2` and matches an independent SPICE simulator to 1e-6 at -40, 26.85 and 85 °C. Gate: `ExtDeviceTemperatureTests`,
the fake OSDI model's `crf_rc`, whose conductance doubles from 300 K to 400 K.

## An OSDI model's nodes were all electrical, and every terminal always connected (2026-09-03)

Two defects in the OSDI worker, both of which present as silence rather than as an error, found while
establishing whether circuitRF can run openly published physics-based GaN HEMT compact models
(brief PM1). Both are fixed; the fixes are in `tools/osdi-worker/osdi_worker.c`,
`DeviceWorkerProvider` and `ComponentModelFactory`'s VerilogA path.

**The worker never reported a node's quantity kind, so every thermal path in the repository was
unreachable code.** `DeviceWorkerProvider` reads `quantityKind` and classifies `"thermal"`; the
worker's node emission wrote `index`, `external` and `label` and nothing else. Every OSDI node was
therefore `NodeQuantityKind.Electrical`, and with it `Elaborator.PinUnreferencedThermalNodes`,
`NonlinearDcEngine.ReportThermalNodes` and the thermal exclusion in `DeriveMasters`' candidate list
never ran on a compiled model. Nothing failed: an unconnected thermal terminal was simply a floating
node with no DC solution, which spends the whole continuation budget and reports a residual against a
supply branch.

The information was already in the descriptor and needed no new ABI: `OsdiNode` carries `units` and
`residual_units`, and Verilog-AMS's `thermal` discipline is `"K"` against `"W"` where `electrical` is
`"V"` against `"A"`. **The classification is read at `describe`, not at `probe`** — a discipline is a
property of the TYPE and needs nothing instantiated, while a probe measures per-instance ROLES
(collapsed, degenerate). The raw strings go out beside it (`units`, `residualUnits`, now on
`ExternalNodeDescriptor`) so a discipline nobody anticipated is visible rather than silently
electrical. `ProbeNodes` was also repealing what describe said: it read `quantityKind` with a bare
`""` fallback, so a worker that declared a thermal node and probed without mentioning it had that
node turned back into an electrical one. It now falls back to the declared kind — a probe refines, it
does not repeal, which is the rule the collapse report beside it already followed.

**`setup_instance` was always told every terminal is connected**, because `cmd_create` passed
`d->num_terminals` unconditionally. That argument is what `$port_connected` reads. A compact model
that branches on it to decide whether to ground its own thermal node then takes the wrong branch:
with self-heating off AND the terminal claimed connected, it writes **no equation at all** for that
node — the grounding contribution sits in an unreachable branch — and the node arrives as an all-zero
row. `create` now accepts an optional `connectedTerminals`, defaulting to the declared count (absent
means "all of them", so every existing caller is unchanged) and refusing a value above the declared
count or below two rather than clamping.

**The number is `Pins`, and it had to reach three places, not one.** `ComponentModelFactory`'s
VerilogA path forwards it under `DeviceWorkerProvider.ReservedConnectedTerminalsKey` (never as a
model parameter — a model asked to accept a name it never declared refuses). But
`Elaborator.BuildExternalDeviceNodes` also refused a net count below the type's external pin count,
and refused an external pin reported as collapsed to ground — so a five-terminal model placed as a
four-pin part could not be built even once the model had agreed to ground its own node. Both rules
now key on the STATED count instead of the declared one: terminals beyond it carry no user net, are
minted like internal nodes (or take node 0 when the model grounded them), and cannot be the member a
collapse group settles on. The count must still match the nets exactly — a net count quietly
differing from a terminal count is the one outcome nothing downstream can notice.

**`minr` was added to the `$simparam` table** (1 mΩ). Both surveyed families ask for it and both carry
their own 1 mΩ fallback, so this is exactness rather than a fix, recorded so it is not re-discovered
as a mystery.

The gate needs no proprietary artefact: `tools/fake-osdi-model` gained a fourth device, `crf_therm`,
whose node 2 is declared in K/W and whose `setup_instance` is the only one in that library that reads
its terminal count. `OsdiWorkerTests` O10-O12, `verify.py`, and
`Engine.Tests/External/VerilogAConnectedTerminalsTests` (the whole chain: component → worker →
collapse report → elaboration → DC solve) hold it.

## circuitRF accepts Verilog-A source and runs the user's own compiler (2026-09-03)

Brief PM2 P1, built after an explicit yes from the owner. The half of the owner's original question
that PM1 did not answer was *"is it as simple as pointing a Verilog-A component at a `.va` file?"* —
and until now the answer was no: the component took a *compiled* `.osdi`, so a user who had just
downloaded a model family had source, a manual and a parameter file, and no artefact. The first
"click" was leaving the application.

**The compile lives behind `VerilogAFileResolver.Resolve` and nowhere else.** That is the one seam
every consumer already passes through — the parameter dialog reading a model's terminals,
elaboration, `Cli hb`, harmonicaRF's Set DUT — because all of them compose a provider name and land
there. Putting it in the parameter dialog would have produced a `.va` that works in the GUI and fails
headless, which is exactly the failure `docs/design/cli.md` exists to prevent.

**The cache key is the source's CONTENT, and it has to include the includes.** Keyed on
`SHA256(compiler identity ‖ every file's name and bytes)`, so:

- an unedited model compiles **nothing** on the second and every later run — the owner's own question,
  and the property the whole cache exists for;
- re-saving a file without changing a character costs nothing, because the key is not the timestamp;
- editing a `` `include ``d parameter or macro file **does** rebuild. Both surveyed families keep their
  fitted sets and macros in files beside the source, so hashing only the top file would serve a stale
  artefact after a parameter edit — one that runs, converges and looks healthy. Over-hashing costs a
  needless recompile; under-hashing costs a wrong answer, and the scanner deliberately errs the first
  way (a conditional include it cannot evaluate is followed anyway).
- upgrading the compiler rebuilds, which is why the compiler's `--version` banner is in the key.

**A cache HIT still probes the compiler**, because its identity is half the key. That is one
`--version` per provider resolve — not per simulation — and it is not a rebuild. It is called out
because the obvious test ("delete the compiler and prove the cache answers") fails for this reason and
would otherwise read as a bug; `VerilogACompileTests` uses a compiler that identifies itself and
refuses to *compile* instead, which measures the right thing.

**An explicitly named compiler outranks PATH — the brief said the reverse and the reverse is wrong.**
PM2 P1 specifies "PATH first, then a user-set preference". A preference that loses to PATH is inert on
exactly the machine that needs it: one that already has a compiler on PATH which is the wrong version
or the wrong build. The zero-configuration case is preserved either way (a blank preference means "use
PATH"), so nothing is lost by the correction. Order is preference → `CRF_VERILOGA_COMPILER` → PATH,
and a NAMED compiler that does not work is reported rather than silently fallen back from — the
artefact the user gets must be the one they asked for.

**`VerilogACompilerDiscovery.CandidateCommands` is the only place in circuitRF that names a compiler**
(owner's call, 2026-09-03; `docs/PRD.md` already named it twice). It is a settable list so an unusual
toolchain needs no code change and a test can point the whole mechanism at a stub. Every user-facing
string — dialog, refusal, doc page — says "a Verilog-A compiler" and names no product.

**Compiler diagnostics pass through verbatim.** The line and column are the whole value of a compiler
error; circuitRF says only which source and which compiler and then gets out of the way. A failed
compile also deletes any partial artefact, or the cache would adopt it as a successful build of that
source and never rebuild.

**Artefacts go to a per-user cache, never beside the source** — a model family is routinely installed
read-only, and writing build output into someone else's delivery is wrong even where it succeeds. The
path is reported on every compile and every cache hit, because a user who recompiles and sees no
change needs to know where the artefact went.

**The licence position is unchanged, and `tools/osdi-worker/README.md` was corrected rather than left
contradicting the code.** It had stated twice — including in the licence table — that circuitRF
"never invokes" a Verilog-A compiler. Starting a separately-installed program, handing it the user's
own file and reading what it writes is use, not derivation: nothing GPL is compiled in, linked
against or distributed, and removing the compiler leaves circuitRF working (it refuses to build
source and still loads any `.osdi`). `THIRD-PARTY-NOTICES.md` gains no entry.

**Two seams into `src/Ui`, both filled by a module initializer** (`VerilogACompilerInstaller`, the
`LayoutTextOutline.TypefaceSource` pattern): the preference is `AppPreferences.VerilogACompiler` and
the cache directory follows `AppDataRoot`, so a tool that redirects per-user state — the docs factory,
a test — moves the compiled models with it instead of writing into the real user's cache. Unset, Core
falls back to the environment variable, PATH and the platform's own `LocalApplicationData`, which is
what `circuitrf hb` runs on.

## A fitted parameter set is a file, and there was no way to load one (2026-09-03)

Brief PM2 P2. Both surveyed model families ship their fitted sets as **Verilog-A parameter
declarations** (`parameter real vxo = 1.3e7;  // comment`), not as SPICE `.model` cards. Without a
reader, one set was 50-200 individual picker gestures per placed device.

`VerilogAParameterSetReader` is deliberately **not** part of `SpiceModelCardTranslation`: that reads a
different dialect for a different purpose, and teaching one reader both grammars plus a mode flag
gives two things that drift.

**Unknown names are reported, never dropped.** A set written for a different version of the same
family is the common case, and a silent drop is a wrong answer that *converges* — the device runs on
the model's own defaults for everything that went missing and looks perfectly healthy.

**Only names the set actually assigns are written.** A parameter absent from the component is not
forwarded, which already means "use the model's own default"; materialising the whole declared list
would freeze today's defaults into the design and stop a recompile from changing one.

Traps the gate holds: a comment containing a semicolon must not truncate the declaration (comments are
blanked before matching, not scanned around); `from [...]`/`exclude` ranges are stripped from the
value rather than read as part of it; values are carried as TEXT, never parsed to a double and
re-rendered, so `1.3e7` and `2.4p` both survive as written; case is aligned through
`OsdiModelDiscovery.AlignParameterCase`, which respells only on a case-insensitive match — so a
genuine typo is refused by name rather than quietly becoming something the model accepts.

## PM3 — reading a compact model's operating-point variables back (2026-09-03)

`project-brief-physics-model-opvar-readback.md`. The design-layer and provider-seam half; the result
model is in `src/Engine/RESOLVED.md`, the switch's control in `src/Ui/RESOLVED.md`.

### The brief's own "skip inverted" is a different RANGE, not a flipped flag

`emit_describe` and `cmd_defaults` both carried `if ((p->flags & KIND_MASK) == KIND_OPVAR) continue;`
inside a `for (i = 0; i < d->num_params; i++)` loop — and **that skip had never fired.** This ABI lays
`param_opvar[]` out as `num_params` entries followed by `num_opvars` entries, so the parameter loop
never reaches an op-var at all; the guard is belt-and-braces. Building the op-var list by "inverting
the skip" therefore yields an empty list. It is a second loop over `[num_params, num_params +
num_opvars)`. The kind is still checked there, because the entry's own flags are the statement and the
ordering is only a convention — the test model's own `rc_access` comment makes the same point.

### Two read paths, and neither can do the other's job

- **`{"cmd":"opvars","handle":n}`** reads the instance's storage as it stands. No evaluation, no
  allocation: it touches a handle the host already owns, so `MAX_INSTANCES` is untouched and there is
  no slot to leak. This is what a DC operating point wants.
- **`eval` with `"opvars":true`** appends a per-point block to the reply payload. This is the only
  shape harmonic balance can use: HB hands over a whole time grid in one call, and after the batch the
  instance holds nothing but the last sample. Recovering the rest through the first command would be
  one round trip per sample — precisely the cost the batched transport exists to avoid.

Both go through one C helper (`opvar_walk`), used three ways: to count, to name, to read.

### The reply NAMES what it carries, rather than one slot per declared op-var

Two kinds of quantity drop out of a read-back, and each has to be visible as an absence rather than as
a hole in a positional array:

- A **string** op-var has nowhere to land — a `DataCube` is single-kind Real or Complex. It is
  declared in `describe` **with its type** and omitted from every read. Declared-and-unreadable is a
  different thing from absent, and the descriptor still says so.
- An op-var `access` returns NULL for is an **omission, not a zero** — the rule `cmd_defaults` already
  follows, for the reason a zero the model never computed reads exactly like one it did.

`access` is a pure address computation on the instance struct, so the emitted set is fixed for the
life of an instance. That is what lets `eval` announce the names once and use a fixed per-point
stride.

### `ExternalDeviceDescriptor.OpVars` is a property over a nullable positional parameter

`IReadOnlyList<ExternalOpVarDescriptor>? OpVars = null` in the primary constructor, with
`public IReadOnlyList<ExternalOpVarDescriptor> OpVars { get; init; } = OpVars ?? [];` shadowing it.
Additive: every existing construction site and every other provider compiles unchanged and reports
none. There is deliberately **no third state** — "declares none" and "does not speak this protocol"
are the same thing to every caller, and inventing a distinction would put a question in front of code
that has no use for the answer.

### The per-instance switch defaults ON, and only an explicit "no" clears it

`ComponentModelFactory.VerilogAOpVarsParam` (`"OpVars"`), never forwarded to the model —
circuitRF's own, like `File`/`Model`/`Pins`. Absent, blank or unreadable is ON: a read-back that has
to be switched on is one nobody discovers, and silently dropping a result on the strength of a typo is
worse than publishing one nobody asked for. `ExternalDeviceModel.ReportsOperatingPoint` folds the
switch together with "the model declares any", so no caller can check one and forget the other — and
an instance switched off is never asked, which removes the round trip and not only the cube.

**The `ExtDevice` (kit) path deliberately has no such switch.** Not an oversight and not symmetry
waiting to be restored: that path forwards every non-`__` parameter verbatim, so claiming the bare
name `OpVars` there would silently shadow a kit model that happens to declare one. A `__`-prefixed
key would be available, and would need somewhere in the kit palette to set it — a different question.
A kit part therefore always reports what its model computes.

## Node-collapse CHAINS are ordinary, and refusing them stopped a real model dead (2026-09-03)

`Elaborator` refused any descriptor in which a slaved node's master was itself slaved:

> ExtDevice 'X1' (type '<gan-hemt>'): node 0 is slaved to node 13, which is itself slaved — chains are
> not supported.

A published GaN HEMT model reports exactly that shape — its drain TERMINAL follows an internal node
which itself follows another — so the model could not be elaborated at all.

**A chain is not a malformed descriptor.** A model reports its collapses PAIRWISE and nothing obliges
it to name the same end of the group each time; "A follows B" and "B follows C" in one descriptor is
three nodes and one unknown. Reading only the first link is what makes it look impossible: it would
give A the index of B, which is itself not the index the group settles on.

Each slaved node is now resolved to the END of its chain and the whole chain becomes one group, so the
existing **external-pin-always-wins** rule is unchanged — it simply sees the complete membership. That
rule is what matters here: the chain in this model contains the drain terminal, and settling the group
on an internal index would leave the device solving happily while disconnected from the user's net,
with nothing on screen saying so.

**A CYCLE is still refused**, and had to be distinguished explicitly: with every member following
another member there is no node to settle on and the walk never terminates. The walk is bounded by the
node count — a chain can visit each node at most once, so one extra step means it has re-entered a
node it already left. Link bounds are checked inside the walk as well as at the head, since an
intermediate link is otherwise validated only when the loop happens to reach that node.

**Verified against the reported model, not only synthetically.** The user's own `netlist.cnl`
elaborates and runs: a six-node chain resolves onto the drain net, one genuine internal unknown is
minted, and `Cli sparam` writes its `.s2p`.

*A separate, unrelated observation from that same run:* the test schematic leaves the model's BULK
terminal on a net of its own that nothing else touches, so the S-parameter assembly reports it as an
all-zero row and gmin regularizes it. That is a floating pin in the design, not a defect here.

Gate: the four chain cases in `tests/Engine.Tests/External/SlavedNodeAllocationTests.cs`.

## A dead worker was cached forever, and reported as a plumbing failure (2026-09-03)

The owner placed a VerilogA component, worked for ten minutes, placed a second one pointing at a
different `.va`, and got:

> The device worker … the connection failed (Pipe is broken.) The worker process has exited.

**`ExternalDeviceRegistry.Find` returned any cached provider without checking it still worked**
(`if (_providers.TryGetValue(name, out var existing)) return existing;`). A provider backed by a
separate PROCESS outlives none of that process's failures — once the worker exits its pipes are gone
— so the registry handed the same corpse out on every later call, for the rest of the session. There
is no recovering a worker: the fix is to start another, which nothing did.

`IExternalDeviceProvider.IsUsable` is the signal, defaulted to `true` so no existing implementor
changes; `DeviceWorkerProvider` answers it from the transport's liveness. `Find` now replaces a dead
provider and resolves a fresh one, so a run that would have failed simply starts a new worker.

**Only a provider the registry PRODUCED is replaced.** One the host registered is left exactly where
it is and returned as before, dead or not: the registry knows no resolver that could rebuild it, so
dropping it would turn "unusable" into "not registered at all" — a worse report, and one the host
cannot act on. `_owned` is what distinguishes them, and it already existed.

The dead provider is removed from every map BEFORE it is disposed, so a caller racing this one cannot
pick it back out while it is being torn down.

**What did NOT reproduce, and is worth recording so it is not re-investigated:** two components
pointing at two different `.va` files in one session. Provider names are `VerilogA|<absolute path>`,
so a second file gets its own provider and its own worker; driven headlessly through `Cli elab`, both
elaborate cleanly. The failure is a worker that DIED, not one that was wrongly shared.

**Still open, deliberately: a worker for a file nothing references any more stays alive.** Re-pointing
a component's `File` from A to B leaves A's worker running until the workspace closes or the
application exits (`ResolvedWorkerTeardownTests` covers those two). Ending it needs to know that no
open design in ANY window still refers to it — which is why `_ownedBy` exists — so it is a lifetime
design change rather than part of this fix. After this change a leftover worker is no longer harmful,
only idle: a dead one is replaced automatically instead of blocking the run.

Gate: `tests/Core.Tests/Devices/External/DeadProviderRestartTests.cs`.


## AUT-8 — the netlist contract: refuse what the reader does not understand (2026-09-07)

`brief-automation-8-netlist-contract.md`. Every requirement converted a silent acceptance into a
refusal or a misleading report into an accurate one. What is worth keeping:

### `PortCount` is not a net count, and it is not one number's worth of wrong

The generated catalogue described `Tuner` as a one-net part because it read `PortCount`. Writing that
line produced a circuit whose bias tee delivered nothing, `status: ok`, and Pout at the engine's floor
sentinel at all 56 drive points — and the client reported the component model as defective.

**"Port" means three different things across `src/Core` and none of them is "net":**

| Family | `PortCount` | Nets the instance line binds |
|---|---|---|
| R, C, L, SRLC, PRLC, Bead, Short, Port, Term, TLIN, M\* | terminals | the same |
| Vdc, IProbe, Tuner, V_1Tone/V_nTone/I_1Tone/I_nTone, P1Tone, PnTone, NonlinearC, Diode | 1 | **2** — the reference terminal is implicit on the glyph |
| VCCS, VCVS | 2 (an output pair and a control pair) | **4** |
| Ideal S-blocks (Atten, Balun, Circulator, Coupler, Switch, Amp, Filter), Duplexer, Mixer | RF ports | **2 × PortCount** |
| SDD, Z_Port | ports | **2 × PortCount** (differential) |
| FET / BJT / IGBT / VDMOS / JFET | intrinsic ports + internal nodes | **3** (what the user draws) |
| MOS | as above | **4** |
| Chain | 2 | **4** |

The table lives once, in `src/Core/Netlist/InstanceNetContract.cs`, asked of the CONSTRUCTED model so
a parameterised part answers from its own resolved parameters.

**Where the check runs is load-bearing, not incidental.** It is in `Elaborator`, after
`ComponentModelFactory.TryCreate` and *before* the node minting and the family expansions. Those
expansions are each guarded by an exact length — `resolvedNodes.Length == 3` and friends — so **a
short line never failed there; it skipped the expansion in silence** and built a wired-wrong circuit
that simulated to completion. Moving the check after them would restore exactly the defect it exists
to remove.

`SnP` and `ExtDevice` deliberately state no count, and both have a better statement of their own rule
already: N-or-N+1 for `SnP` (`CnlReader.ValidateSnpNets`), and for `ExtDevice` the provider's external
pin count, which is neither `PortCount` (that includes the internal nodes) nor fixed per type (a
component may state a smaller `ConnectedPinCount` to place a five-terminal model as four pins).
`BuildExternalDeviceNodes` names the type id and which of the two rules the count was measured
against. Trying `ext.PortCount` here was the first attempt and it refused seven working tests — the
count it produced was plausible, specific and wrong, which is the failure mode this whole area is
about.

### Two fixtures in the repo had been silently mis-simulating

Both surfaced the moment the reader started refusing, which is what the brief predicted would happen
and the reason it said to report rather than edit:

- `tests/Core.Tests/Elaboration/P1ToneLintTests.cs` wrote `analysis HB type=hb fund=1 GHz
  harmonics=5`. **Neither `fund` nor `harmonics` is a key**, so both were discarded and the analysis
  ran at `Tone=0` with the default `MaxHarm=7`. The test asserts a lint warning and so never noticed.
  Now `Tone=1 GHz MaxHarm=5`.
- `tests/Core.Tests/Netlist/CnlReaderTests.cs` wrote `analysis SP type=sparam start=1 GHz` with no
  `stop`, taking the reader's invented 10 GHz default. `stop` is required now and the fixture states
  the band it means.

Nothing under `testdata/` needed changing — the committed `.cnl` fixtures were all well formed.

### The alias rule is derived, and that is what makes it safe to extend

The schematic's key names are the `.cnl` ones with an `Lp`/`Lpp`/`Psa` prefix and an
`Expr`/`Name`/`Path` suffix. `AnalysisDirectiveSchema.Canonicalise` strips those plus underscores and
case. Two traps:

- **Longest prefix first.** `Lpp` must be tried before `Lp`, or `LppEffType` canonicalises to `peff`.
- **The rule is applied to the legal names too**, so the comparison is canonical-to-canonical. On a
  legal name it must be a no-op beyond case and underscores — a key ending in `Name` would silently
  shadow the one it canonicalises onto. `NetlistContractTests.NoDeclaredKeyIsItselfChangedByCanonicalisation`
  is what stops that being discovered by a user.

### The type token has to be rewritten, not just recognised

Resolving `type=lpp` for validation and then handing the parsers the alias leaves every
`TryParse*Directive` declining it, and the directive falls through to a `RawDirective` — R-aut8-2's
silence, moved one step later. `PrepareAnalysisDirective` rewrites the value as well as the key. This
was caught by the gate test, not by review.

### `Unit=` on `sparam`: the shorthand must not reach a fallback

`Unit=` sets `startUnit`/`stopUnit`/`stepUnit` when they are not given individually. Two ways to get
it wrong, both found while writing it:

- **A value already scaled by an INLINE unit must not be scaled again.** `start=1 GHz … Unit=GHz`
  reaching 1e18 Hz is R-aut8-3's own defect from the other direction. `NormalizeFreqExpr` returning
  something different from what it was given is the tell.
- **The shorthand must apply only to a key the directive actually stated.** `step`'s own fallback is
  the bare literal `1e8`; reading that as 1e8 GHz turns a 100 MHz step into 1e17 Hz.

### One boolean rule, and both halves have to ship together

There were three readings of a yes/no parameter and each was silent about what it did not recognise.
Two disagreed outright: `BiasTee` accepted the literal `on`, `IsTrue` accepted the literal `true`. The
Verilog-A op-vars flag was the mirror image — it recognised four spellings of FALSE and read
everything else, a typo included, as true. `BooleanParameter` is the one reading.

**Widening without refusing would only move the silent boundary**, so the refusal is not optional
polish: it is what makes the wider table safe. A `Real` is accepted only as exactly 0 or 1 — a
boolean parameter given 2.5 is a mistake about *which* parameter is being set, not a spelling of true.


## AUT-8 R-aut8-6 — one rule for a unit written inline in an assignment (2026-09-07)

`Units.LiftInlineUnit` is now the single implementation. The `.cnl` reader called
`SplitTrailingUnit(includeIdentityUnits: false)` and the schematic's VAR path called
`NetExtractor.LiftInlineUnit`, which passed `true` — so `RFfreq = 2 GHz` worked in both and
`VDS = 48 V` was `Parse error at position 6: Unexpected token 'V'` in a netlist and a working variable
in a schematic, while the reference page documented one rule without qualification.

**The parse verification is what makes the wide unit table safe, and it is not optional.** Every bare
SI prefix is a unit name here, so a purely token-based rule tears `2 * f` into `2 *` + femto and
`R * m` into `R *` + milli. The rule: leave anything that already parses completely alone, and accept
a split only when it turns text the parser rejects into text it accepts.

That makes the wider table a strict improvement rather than a trade. A unit suffix always produces a
parse error in this grammar (juxtaposition is not an operator), so the lift is reachable by exactly
the assignments it is for — and `x = 2 * n`, which the old token-only rule tore into `2 *` + nano and
then failed to evaluate, now survives.

### Two more parts that state no net count, both found by the suite rather than by review

The first attempt gave `wBond` and `ExtDevice` numbers off their own `PortCount`. Both were wrong,
and both were wrong in the direction that matters — a plausible, specific number that refuses working
designs:

- **`ExtDevice`** — `PortCount` is `Descriptor.NodeCount`, which INCLUDES the internal nodes the model
  asked for. The count an instance line states is the provider's *external* pin count, and it is not
  even fixed per type: a component may state a smaller `ConnectedPinCount` to place a five-terminal
  model as a four-pin part. Seven working tests were refused.
- **`wBond`** — an N-or-N+1 part, like `SnP`. `2M` nets for an M-wire array, with an optional trailing
  reference net the model reads when `RefPin` says so and ignores otherwise. `PortCount` counts that
  pin only when the parameter turned it on, while the netlist may supply the net either way — so the
  model reported one fewer than the netlist legitimately wrote, every time.

Both now return null with the reason written down, and both already had a better refusal of their own
(`BuildExternalDeviceNodes` names the type id and which rule the count was measured against; wBond's
own ground-plane refusal names the array and the missing return).

**The lesson is the one the table's own doc comment states, arriving twice more:** `PortCount` is not
a net count, and it is not off by a constant either. There is no formula — only a per-model statement.

## WSP-6 — the NDF passivation contract on `ComponentModel` (2026-09-08)

`docs/design/stability-wsprobe.md` §11.3 carries the contract and the per-model table; `data-model.md`
§5 states the rule for anyone adding a device. What follows is what the shape of the API cost.

### `Activity` is a TYPE-level property, and three models needed more than that

The brief specifies `public virtual Activity Activity => Activity.Passive;` — a property, and the
reflection gate reads it as one. Three cases do not fit a property:

- **`R` and `Z_Port`.** Whether a resistor is active depends on its VALUE, which lives on the
  `ElaboratedComponent`. Both are declared `ActiveExact` unconditionally and passivate by
  `Re → |Re|`, which is the identity for anything already passive: the two stamps then agree entry
  for entry and the instance contributes no column to the determinant ratio at all. The type-level
  answer is unconditional; the effect is not, and it costs nothing.
- **`SnP` and `Chain`.** Whether they are active depends on their DATA. They answer `BlackBox` at the
  type level and refine it in a second hook, `ActivityFor(c, freqsHz)`, which measures `σ_max`.
  **Default-deny is the point**: a model that never looks is refused, not assumed harmless.

`PassivationNote` rides beside it so a refusal can quote the measurement (`σ_max = 5.097 > 1 at
2.7 GHz`) rather than only the enum value; `explain --analysis` prints the same line.

### Nobody overrides `StampLinearized`, which is what made the nonlinear half cheap

Every nonlinear model in the repository (except the SDD, whose override is about its branch rows)
goes through the base implementation, which builds `Y` from `Evaluate`'s `Dg`/`Dc`. So passivating a
nonlinear device needed no per-model stamping code at all — only a list of the `(p, q)` entries of
`Dg` that ARE the controlled source. `StampLinearized` was split into an evaluate half and a
`StampAdmittanceBlock` half so the passive path writes its masked Jacobian through the same six lines
rather than a second copy of them.

**Both orientations' port indices are listed** for the MOSFET, VDMOS and JFET families, because which
port carries the effective gate voltage depends on `forward` and therefore on the bias; the other
entry is already zero, so zeroing it costs nothing and takes the bias-dependence out of a static
list.

### The transcapacitance rule, and why it is a symmetrisation

A two-terminal `C(V)` between two port pairs contributes `dc[p,q] = dc[q,p]`: reciprocal, and exactly
the "capacitances evaluated at bias" the reference document says to keep. A charge at `p` that
responds to `V_q` WITHOUT a matching response of `Q_q` to `V_p` is not a capacitor — it is a
controlled source, and it is precisely the half of `dc` that survives `dc − dcᵀ`. So "the
transcapacitance is zeroed" is the antisymmetric part being dropped, i.e. `dc ← ½(dc + dcᵀ)`.

That is not merely a reading of the words: the Hermitian part of `Dg + jω·Dc` is
`(Dg + Dgᵀ) + jω(Dc − Dcᵀ)`, whose imaginary half grows without bound with ω. Leaving an unmatched
transcapacitance in `Δ0` makes `Y + Yᴴ ⪰ 0` unattainable at high frequency, so the passivity guard
would fire on every charge-based device. The built-in FET family's `dc` is already symmetric, so for
it the rule is the identity; the MOSFET's Meyer charge and the BJT's Early effect are where it bites.

### `BuildPassiveNetlist` mutates the TestBench and restores it

`PassiveVars` is applied exactly as `--set` is, which means writing `tb.GlobalVariables` — the
elaborator reads the TestBench's own lists and there is no other door. The call is made serially,
before any frequency-parallel worker starts, for the same reason SP-P3 already elaborates its copies
there. `PassiveParams` overrides an instance parameter, which means replacing the `Instance` in
`tb.Instances`; **a dotted path into a sub-cell is a refusal**, because adding an override there would
mean editing a shared `Cell` and would change every other instance of it in the same run.

## A positive resistor is not "carrying activity to passivate" (2026-09-08)

`ResistorModel.Activity` is `ActiveExact` at the TYPE level and stays there: a resistor with `R < 0`
is exactly the "negative resistance … rendered passive" of the reference document's §8 (p. 111), and
the class cannot know its own value from a static property. What was missing is the other half —
`ActivityFor`, the hook whose whole stated purpose is to "upgrade its conservative type-level answer
to `Passive` once it has measured itself". The placed instance HAS its resolved `R`, and for `R ≥ 0`
`StampPassive` and `Stamp` are the same stamp, so there is nothing there to passivate.

The symptom was in the report, not the numbers: `explain --analysis` lists only the instances that are
not plainly passive — "a hundred resistors saying passive is noise" — and its
`N instance(s), M carrying activity to passivate` count is meant to be the active-device count. With
every resistor answering `ActiveExact`, `M` was the resistor count plus the active devices and the
listing printed a content-free line per resistor. On `testdata/wsprobe/three_probe.cnl` that was 10 of
18; it is 3 now, the three VCCSs.

**Nothing numerical moves, and that is worth knowing rather than assuming.** The passive assembly is
built from `StampPassive` whatever the survey said. The engine has exactly two other consumers of
`ActivityFor`: `NdfGuarded`, the per-frequency passivity guard, which has nothing to check on a
positive resistor; and `NdfColumnOrder`, which is a column PREFERENCE for the matrix determinant
lemma whose own comment says it is "a superset … `DeltaColumns` drops the ones that do not differ and
appends any that differ and are not listed" — a positive resistor's columns do not differ, so they
were being dropped anyway. The `R < 0` fixtures (`testdata/ndf/series_resonator_negr.cnl`) still
report the same `NDF_poles` and still raise `ndf.constant-asymptote`, which only fires when the
negative-resistance passivation actually happened.

The sign test multiplies by `_temperatureFactor` because `StampConductance` branches on that same
product, not on the stated resistance. Gate:
`NdfTests.H2_APositiveResistorIsPassiveAtTheInstance_ANegativeOneIsNot`.

## A bundled application cannot find a compiler the user installed (2026-09-14)

**Reported from the installed macOS build**: Settings ▸ Security & Permissions ▸ Verilog-A Compiler
▸ **Test** answered "No Verilog-A compiler was found" on a machine with a working compiler in
`~/.local/bin` that the same build found instantly when started from a terminal.

**Measured, not inferred.** `ps eww` on the running `/Applications/circuitRF.app` process:

```
PATH=/usr/bin:/bin:/usr/sbin:/sbin
```

That is launchd's default, and `launchctl getenv PATH` is unset, so there is nothing of the user's
login shell in it. `VerilogACompilerDiscovery.Find` searched only `PATH`, so on a bundled
application it could only ever have found a compiler installed into one of those four system
directories — which is not where anybody installs one. The zero-configuration case the discovery
exists for was therefore dead on exactly the build a user runs, and alive only in a development
build started from a shell. The same premise is already documented for the PCell interpreter in
`PythonInterpreterDiscovery` (a Finder-launched app resolves `python3` to Apple's 3.9 stub); this is
the same root cause reaching a second subsystem.

**Fix**: after `PATH` fails, the candidate names are looked for in `SearchDirectories` —
`~/.local/bin`, `/opt/homebrew/bin`, `/usr/local/bin`, and nothing on Windows, where a GUI process
does inherit the user's own `PATH`. Ordering is unchanged: preference, environment variable, `PATH`,
then these. `HowFound` reports `found at <path>` rather than `found on PATH`, because on this
machine the latter is false and the difference is the whole content of the answer.

**The directory list is derived from `CandidateCommands`, deliberately.** It names no compiler of
its own, and emptying that list still disables every unprompted route — which is what it is
documented to do, and what the whole `VerilogACompileTests` fixture relies on to stay independent of
the machine it runs on. A directory search with its own hard-coded names would have made every other
test in that file pass or fail according to what was installed on the box.

**A second candidate name was added**, for the fork that installs under a suffixed binary name: a
user who did not also create the shorter symlink had no zero-configuration path at all. It goes in
`CandidateCommands` beside the first, which stays the only place in circuitRF that names a compiler.

Gates: `VerilogACompileTests.ACompilerInstalledWhereTheFinderCannotSeeItIsStillFound` (which uses a
stub named something `PATH` cannot resolve, so it tests the directory tier even on a machine that
really does have a compiler on `PATH` — the first draft did not, and was won by the real one) and
`NoCandidateNameMeansNoUnpromptedSearchAtAll`.


## A "passive" System block is only passive if the user's numbers are (2026-09-17)

Found while reviewing the System Design example: `CascadeBudget`'s antenna-port match plot read
**+1.17 dB out of band** — 15 % more power reflected than arrived, from a T/R switch and a
preselector with no gain between them. It reproduces in four lines and is worth writing down,
because the symptom appears two components away from the cause.

**The family's S is REAL and IN-PHASE.** `IdealSBlockModel`'s subclasses convert `IL`, `RL`,
`Isolation`, `Directivity` straight from dB with `10^(−dB/20)` and no phase. In a real part those
terms arrive at arbitrary phases and do not add; here they do. So a 0.5 dB switch with 18 dB of
return loss has `S11 = S22 = 0.1259` and `S21 = S12 = 0.9441`, all real and positive:

- **Per port it is passive**: `|S11|² + |S21|² = 0.907`, and every existing test of the family
  measures exactly that.
- **As a matrix it is not**: a symmetric reciprocal two-port's singular values are `|S11 ± S21|`, and
  `0.1259 + 0.9441 = 1.070`. Put a stopband behind it (`Γ_L ≈ 1`) and
  `Γ_in = S11 + S21·S12/(1 − S22) = 1.145` — the +1.17 dB read off the plot.

`SwitchModel`'s own header already said an open reflective throw "is not passive-by-construction …
this model refuses only what cannot be stamped", which is the right policy; what was missing was any
way for a user to find out.

**The check is `σ_max(S) ≤ 1`**, through `RFNetwork.Passivity` — the same routine `SnpModel` applies
to a Touchstone file and `ChainModel` to its evaluated ABCD. One passivity routine, not three.
`SystemBlockPassivity` adds only the cheap accept in front of it: `σ_max ≤ √(‖S‖₁·‖S‖∞)` is one pass
over N² entries against an O(N³) factorization, and it settles a filter in its passband, an
attenuator and a matched through outright.

**Complex and per-port reference impedances are fine**, despite `RFNetwork.Passivity`'s own warning.
That caution is about Touchstone data, whose normalization is not guaranteed to be power waves; this
family's S is defined against Kurokawa power waves by `StampWaveConstraints`, for which
`P = |a|² − |b|²` holds per port at any complex reference.

**Two routings had to be covered, and missing either one is silent.**

- **Frequency-flat blocks are checked at ELABORATION** (`PlacedPassivityWarning`, called beside the
  zero-Hz tone warning in `Elaborator`). The stamp is not enough on its own: a block carrying a
  `PIM` level is `ModelKind.Nonlinear`, and the engines route a nonlinear component away from the
  linear stamp — `NonlinearDcEngine` skips it outright because `BranchEquationCount` is 0, and
  `HbLinearExtractor` takes only the linear partition. The circulator in every transmitter of the
  System Design example is exactly that block: in an HB run it was stamped by nobody.
- **`FilterModel` is the one block whose S moves with ω**, so it declares `SDependsOnFrequency` and
  is checked at every frequency a run visits, from `Stamp`/`StampLinearized`. `CheckPassivity` runs
  BEFORE `Stamp`'s `Kind is Nonlinear` early return, so the one call site every engine's linear loop
  shares is the one that does the work.

Reported once per instance; the model then stands down, and a repeated stamp at the same ω does
nothing. Queued through `IReportsWarnings`, which is what carries it to the Messages panel.

**What it found in the shipped example**, and the shape of each fix:

| Block | σ_max | Why |
|---|---|---|
| 0.5 dB switch, 18 dB RL | 1.100 | `|S11| + |S21| > 1`; needs `RL ≥ −20·log₁₀(1 − 10^(−IL/20))` = 25.1 dB |
| 0.4 dB circulator, 22 dB isolation, 20 dB RL | 1.134 | S is circulant, so σ_max is exactly `10^(−IL/20) + 10^(−Iso/20) + 10^(−RL/20)`; the first two already exceed 1, and **no return loss fixes it** |
| in-phase 3 dB coupler | 1.382 | a matched lossless reciprocal four-port MUST put 90° between its outputs — an in-phase split is only realizable resistively, at 3.01 dB |

The third is a theorem rather than a modelling artifact, and it is worth knowing that
`Coupler … Phase=0` therefore cannot represent a Wilkinson: that part is a three-port with a
resistor in it, and this family has no three-port divider.

**A reflective off-state is its own trap.** With `OffState=Reflective` an open throw has `S_pp = 1`
exactly, and then ANY leakage into it puts the matrix over unity regardless of the other numbers: a
0.5 dB SPDT with 28 dB of isolation reads σ_max = 1.033 even at infinite return loss. Absorptive is
the only off-state that can be passive with finite isolation.

Gates: `tests/Core.Tests/Devices/SystemBlockPassivityTests.cs` (the instance is named, a passive
block and the tile defaults are silent, a PIM-enabled block is still reached, the amplifier is out of
scope), and `ExampleWorkspacesTests.NoExampleShipsASystemBlockThatIsNotPassive`.

## brief-em3d-51 R-em3d51-0 — a cell VAR with a parameter's name (2026-09-26)

**The code is right and a comment was loose.** With a cell parameter `w` (default 10) and a cell VAR
`w` (12), instanced twice — once with no override, once overriding `w = 20` — the elaborated values
are **12 and 20**. `Elaborator.BuildCellScope` binds defaults, then VARs, then overrides, each
`Scope.Bind` replacing the last, so a same-name VAR replaces the parameter's DEFAULT and an instance
override still reaches the name. `SubcircuitTranslation.CarryGlobals`' "would bind over it and seal it
shut" describes a VAR that is itself given the parameter's value, which is not what happens: an
override binds after the VAR and wins. The cost of the circuit side's order is that one name has two
defaults — the `.ccell`'s, used where no VAR exists, and the VAR's — with nothing reporting it.

Nothing on the circuit side changed. The 3D view (`.c3d`) deliberately does NOT follow this order: a
same-name VAR there is LINKED by default and a linked VAR takes the parameter's value, default
included, so a cell keeps one default per name (the reference page's `3d-view` topic says how and
why). Gate: `tests/Core.Tests/Elaboration/SameNameVarAndParameterTests.cs`.

## A variable's own unit re-scaled the unit-bearing names it referenced (2026-09-27)

Reported on a `.c3d`: a VAR declared with a unit scaled the names it referenced a second time. The
cause was in the ONE expression engine, not in the 3D view, so a schematic VAR had it too:
`Evaluator.Eval` applied var-unit-wins (skip the site unit when the expression names a unit-bearing
variable), but `Evaluator.Resolve` — which evaluates a NAMED binding — applied the binding's own unit
unconditionally. With `a = 10 [mil]` and `b = 2*a [mil]`, `a` resolved to metres and `b` then
multiplied those metres by 2.54e-5 again. `FreqDeferral.InlineRef` copied the same rule when inlining a
frequency-dependent binding, so it changed with it: a deferred expression must agree with `Resolve`.

The `.c3d` resolver had already met half of this: `C3dResolver.MarkDerivedUnits` marks a UNIT-LESS VAR
that references a unit-bearing name with the scale-1 `metre`, so that a field typed in mil does not
re-scale it. It could not help a VAR that stated its own unit, which is the case reported.

No shipped document changes value: every VAR in `examples/` and `testdata/` was scanned, and the only
unit-bearing expressions that reference unit-bearing names are instance PARAMETERS — use sites, which
already went through `Eval`. The rule's cost is unchanged and still documented as the "unit trap": a
bare literal beside a unit-bearing name is in base SI (`w + 5` in mil is w plus five metres).

Gates: `tests/Core.Tests/Expressions/EvaluatorVarUnitWinsTests.cs` (T6 `Resolve`, T7 `FreqDeferral`)
and `tests/Ui.Tests/ThreeD/ExpressionsGateTests.Gate6b_AVarWithItsOwnUnit_DoesNotRescaleTheNamesItReferences`.

## Units inside expressions — unit literals (2026-09-27, brief-units-in-expressions)

**The token rule.** A number followed with no whitespace by an identifier run is ONE `Quantity` token
(`Tokenizer.ReadQuantity`) whose suffix is the whole run: `10mils` is the unknown suffix `mils`, never
`10mil` + a name `s`. The suffix is normalised (`Ω`→`Ohm`, `µ`/`μ`→`u`) and must pass
`Units.IsSuffixUnit` — every linear-scale `_scales` entry plus V, A, W. Unknown suffixes and the
logarithmic ones (`Units.IsLogarithmic`: dB/dBm/dBc/dBW) are parse errors with their own messages. `10j`
is checked first and unchanged. An exponent is now taken only when digits follow it: `2e` used to reach
`double.Parse` and throw a `FormatException` no caller catches as an expression error; it is now a
`ParseException` naming the suffix. `NumberExpr` gained `Unit`; its `Value` is already base SI, so no
consumer that reads only the number changed (Evaluator, the SDD compilers, the SPICE printers, SDD
differentiation all verified by build + an SDD-with-`1pF` gate).

**Q1 — owner chose (b):** a bare operand beside a unit-bearing one takes the site unit. Implemented as an
AST transform (`Evaluator.ScaleBareOperands`, `Evaluator.SiteUnit.cs`), not a rewrite of text, on `+`,
`-`, comparisons, conditional branches and `min`/`max`. Powers are TRACKED, not refused: refusing a
bare literal beside any non-unit power would have refused the ordinary `w/h + 1`, which power tracking
gets right (power 0, so the 1 stays 1). An unknowable power (a unit-bearing argument of any other
function, `w^n` with non-constant `n`) leaves the bare operand in base SI — its old meaning.
**Q2 — yes, bare SI prefixes are suffixes**, with `m` still milli. The owner flagged the m/metre
confusion, so the 3D view refuses a WHOLE typed `2m` in a length (naming `2mm`/`2metre`) and
`C3dResolver` warns about an `m` literal in any length field or VAR. **Q3 — V, A and W all allowed**;
`2W` is two watts, and `2*W` must be written with the `*`.

**Unit-bearing** (`Evaluator.IsUnitBearing`, which replaces `ReferencesUnitBearingVar(iable)`): a unit
literal, or a name that states a unit, or a unit-LESS name whose own text holds a literal (followed
through unit-less names). A unit-less name that merely references a unit-bearing one is still NOT
followed — following it would fix the old `.cnl` double-scale case but change existing documents'
values, which G1 forbids; the `.c3d` side already covers it with `MarkDerivedUnits`.

**Every consumer that changed:** `Evaluator.Resolve`/`Eval` (one `EvalAtSite`); `FreqDeferral.InlineRef`
(scale bare operands on the PARSED text before inlining folds unit-bearing names into plain numbers) and
`InlineForCellBoundary` (new `bareOperandUnit`, passed by `Elaborator`'s freq-dependent override path);
`FreqDeferral.Render` writes a literal back as a literal, picking among the doubles next to value/scale
the one whose product re-parses bit-exact; `Elaborator.ResolveToneSourceParameters` stores the
TRANSFORMED text in `_expr_` so the tone model's plain-number re-evaluation lands where `Eval` did;
`Elaborator.ToneParamUnitScale`; `FreqUnit.ResolveHz` (literals + the transform, with the globals-with-unit
set as the unit-bearing names); `C3dResolver` (field, `MarkDerivedUnits`, `SkipsSiteUnit`).
**Splitters:** `CnlReader.TrySplitGluedUnit` and `SchematicViewModel.TrySplitTrailingUnit` now share
`Units.TrySplitGluedNumber` (a WHOLE `<number><suffix>` only); the schematic one tore `10um + 1mil` into
`10um + 1` + `mil`. The `.cnl` reader keeps its ASCII-letters-only rule so `50%` stays an error there.
`LiftInlineUnit`, `C3dEditorViewModel.SplitUnit` and `LayoutUnits.TryParse` are unchanged by design.
`C3dDimension.Parse` needed a reorder: its "digit, then only letters/digits/+/-/space" guard classified
`10um + 1mil` as a length with an unknown unit before the parser was ever asked.

**G1 scan** (scratch harness over every `.cnl` line value/VAR and every JSON Expression/Expr/Value/Default
string in `examples/` and `testdata/`: 8,464 expressions, 8,221 parse): exactly ONE holds a literal —
`C=1m` in `testdata/PhantomNodes`, which the `.cnl` reader splits into `1` + `m` before the parser sees
it (same value either way). Twelve were Q1 candidates when every name is ASSUMED unit-bearing; none is in
fact: the SDD equations are evaluated with no site unit, the Hero `Pavl_w = 10^((Pavl_dbm - 30)/10)`
VARs have no unit, and TxDirectConversion's `Phase = 90+IQphase [deg]` references a unit-LESS
`IQphase`, so the whole result still takes deg. **No shipped document changes value.**

**Not the same rule, left alone:** RfCore's `read --at` narrowing (`DataSetNarrowing`) reads `5m` as
five METRES on a metre axis. It is a separate parser for a different question (an axis value, not an
expression), but a reader who learns "m is milli" here will be surprised there.

Gates: `tests/Core.Tests/Expressions/UnitLiteralTests.cs`, `ExpressionCultureInvarianceTests` (the old
"a suffix is not grammar" theory is now "a literal reads the same in every locale"),
`tests/Ui.Tests/ThreeD/ExpressionsGateTests.cs` Gate6 (rewritten: `2*w + 5` in mil is 25 mil), 6c, 6d,
9b, and `tests/Ui.Tests/UnitLiteralEntryPointTests.cs` (schematic editor, 3D field and `.cnl` agree).

## `OsdiWorkerArchitectureTests` failed under a whole `Core.Tests` run (2026-09-27)

`DeviceWorkerManifest.ToolsDirectory` is process-wide static state, and four Core test classes each point
it at a scratch folder of their own (`OsdiWorkerArchitectureTests`, `OsdiWorkerTests`,
`VerilogACompileTests`, `ShippedToolResolutionTests`) with nothing serialising them. Under load another
class's folder is swapped in between writing a fake worker and asking the resolver, so the expected
refusal never comes; alone it passes in 7 ms. They now share `DeviceWorkerToolsDirectoryCollection`
(`DisableParallelization = true`), the same remedy `ExternalProviderRegistryCollection` applies to the
registry. Engine.Tests' two such classes were already grouped.

## VIA and VIAGND: a via's L, R and C in closed form (brief-via-component, 2026-09-30)

`ViaModel` (VIA, 2 nets over the implicit reference, as MLIN) and `ViaGroundModel` (VIAGND, one pin, 2 nets
like `Term`: the extractor appends `0`), both `ModelKind.Linear`, stamped as an exact 2×2 / 1×1 nodal
admittance each frequency — no internal node, so a T with no capacitance is still finite. Every formula is
in `Devices/ViaFormulas.cs` with its source.

- **Goldfarb–Pucel does NOT tend to Grover's surface form.** The brief expected `h·[ln(2h/r) − 1]` for
  `h ≫ r`; the paper's `1.5·(r − √(r²+h²))` tends to `h·[ln(2h/r) − 3/2]`, half a barrel length of µ₀/2π
  below it. The exact tube form (`GroverTubeInductance`) differs from Goldfarb–Pucel by exactly
  `½(√(r²+h²) − r)`, which is what `ViaFormulasTests` holds instead. railRF's `PdnInductance` is untouched.
- **A solid barrel's skin onset uses `t = r/2`.** That is the one choice for which `R_dc·√(1+f/f_δ)` has
  both the rod's DC value and its surface resistance `h/(σ·2πr·δ)` as limits.
- **Johnson–Graham per plane.** Their `T` is a barrel length (C ∝ T). Each plane gets the barrel it owns:
  half the dielectric to the neighbouring conductor on each side. Against the committed Palace solve of
  `testdata/em3d/f0/B-via` that puts ∠S21 within 0.2° and |S21| within 0.03 dB to 6 GHz; the whole
  neighbouring dielectric (400 µm) was 4° out. The individual values are NOT right: de-embedding the
  lines leaves 34 fF of shunt C (both pads) where the term gives 81 fF, and ~220 pH (port sheets
  included) where Goldfarb–Pucel gives 72 pH. They cancel in S21 and add in S11 (−25 dB vs −44 dB).
- **One validity warning per instance**, keyed by instance path, the first time a stamp frequency exceeds
  `c/(20·ℓ·√εr_max)` over the whole drill. The preliminary topology pass stamps at a swept frequency
  (TLIN's fix), so it cannot burn the latch.
- **Plane lists ride as indexed parameters** (`Planes`, `Tp1`, `Erp1`…; the stubs' as `Hstub`/`StubPlanes`
  and `HstubA`/`StubAPlanes`) because a `.cnl` parameter is one value. A plane with no stated thickness
  takes `H/2`; an absent antipad is the pad + 0.3 mm (no technology states one).

Gates: `tests/Core.Tests/Devices/ViaFormulasTests.cs`, `tests/Engine.Tests/Devices/ViaSParamTests.cs`
(hand-built RLC T to 1e-9, the Palace comparison, the one warning).

## `max_over` / `min_over`: the worst value over a band (2026-10-06)

A spec line asks for a worst case over a band, and measurements had no way to say it: `min`/`max`
take two values, so an agent read the worst case off a cube by eye. `max_over(x, lo, hi [, "axis"])`
and `min_over(…)` reduce ONE axis (`freq` by default, or a rank-1 cube's only axis) over the points
whose values lie in `[lo, hi]`, and keep every other axis.

- **Inclusive with a 1e-9 relative tolerance.** A band edge that is a grid point (3 GHz on a 0.1 GHz
  step) must be inside the band however the grid's doubles came out. An exclusive or exact compare
  silently drops the edge point, which is very often the worst one.
- **Real values only, refused otherwise.** Complex numbers have no order, and reducing over one part
  of them would answer a different question without saying so.
- **An empty band is a refusal naming the axis extent**, not an empty result. In a spec check, an
  empty band almost always means a mistyped limit.
- **Trap: the firewall gate's allowlist reads only the FIRST literal of a concatenated message**, and a
  first literal ending in a space needs a trailing space in the allowlist line too. Such a line does
  not survive an editor that trims whitespace. The messages here are written as single interpolated
  literals, with joined lists computed into a local first, so no allowlist line ends in whitespace.

Gate: `tests/Core.Tests/Expressions/BandReductionTests.cs`.

## Tuning directives in the `.cnl` reader (TO-1, 2026-10-07)

- **`tune`, `preset`, `goal`, `optimize` are recognised only as the line's first word with no `=` after
  it**, so `tune = 3` is still an assignment to a variable called `tune`. The four are refused inside a
  `define` block, as `analysis` and `measure` are.
- **Unknown keys on these lines are a WARNING and are KEPT** (`Extra` maps, written back), unlike an
  `analysis` line's, which are refused. A later version's key — a yield tolerance — must survive a round
  trip through this one; the overview's §5 asks for exactly that.
- **`timelimit` takes `s`, `ms`, `min`, `h`, local to `TuningDirectiveText`.** `Units` has no time units,
  and adding a bare `s` to its table would make a bare `s` after an instance-line value a unit instead of
  a net name — the class of bug the root notes list under "a bare word after a key=value param".
- **A goal line's own words are never units**: after `hi=2`, a following `in` is the goal type, not
  inches. The reference page says so (spell inches `inch` there).

## Distributions kept live in the expression engine (YA-3, 2026-10-08)

The SPICE reader used to reduce `agauss`/`gauss`/`aunif`/`unif`/two-argument `limit` to their first argument;
they are now circuitRF built-ins, nominal outside a Monte Carlo trial and a draw inside one
(`docs/design/yield.md` §7). Four things cost time to find and would again:

- **A real kit ships a malformed spread, and the old reduction hid it.** One statistical library writes
  `gauss(x_norm, 0.0235  num_sigmas)` — a comma missing. Reduced, the spread was discarded and the line parsed;
  kept live it is `0.0235num_sigmas`, a parse error at Simulate in a generated file. `SpiceExpression.Rewrite`
  now falls back to the nominal (with a note on the kit's line) when the live form does not parse and the
  nominal does. It was caught only by comparing every expression of every section of a real kit, live against
  reduced — `KitStatisticsNominalIdentityTests`' fixture half. Keep that comparison when touching the reader.
- **A unit rule must read the NOMINAL view.** `IsUnitBearing` asks whether any reference in an expression is
  unit-bearing; a spread naming a unit-bearing variable would flip a nominal's site unit off, silently changing
  a value that used to be just the nominal. `Evaluator.NominalView` replaces each distribution by its first
  argument before the unit rules look, and the bare-operand scaler treats a distribution as its nominal (an
  absolute spread takes the site unit beside a unit-bearing nominal).
- **`SpiceCellImport.Scan` was two doors.** The import gestures (files a user keeps) and `SpiceModelPeek` (a
  model placed straight on a schematic, run from its file at every extraction) both read through it. Giving
  the import its nominal form froze every placed model's distributions until the form became a parameter:
  `Scan` defaults to nominal, the peek asks for live.
- **A seeded parameter row is an OVERRIDE, evaluated in the parent scope.** The kit importer and the Parameter
  dialog seed a placed part's rows from the subcircuit's defaults. A distribution there, nominal or live, would
  replace the subcircuit's per-instance (mismatch) draw — with a constant, or with a draw in the wrong scope —
  so such a row is seeded blank, which the extraction already reads as "the file's own default stands".

## brief-artsch-1 — CPWG and SLIN: what the field solve decided (2026-10-08)

Every number here is against `testdata/planar-lines/physics-references.txt` (a scikit-fem solve, outside circuitRF).

- **The CPW effective-width thickness form over-corrects two-fold.** Gupta et al.'s W + Δ, G − Δ with
  Δ = (1.25t/π)(1 + ln(4πW/t)) — the form the brief named — read Z₀ 2–7 % LOW on 18–35 µm copper; Ghione-Naldi at zero
  thickness was within 0.3 % on the same rows, so the error was all thickness. Their slot-wall term alone (the 0.7·t/G of
  the same correction's ε_eff half), added to both capacitances, is within 0.6 %. `GroundedCoplanar` uses that.
- **Ghione-Naldi has no microstrip limit.** As G → ∞ it keeps only the strip's lower-side capacitance — 86.1 Ω where the
  microstrip is 71.0 Ω (W/H 1, εr 4.4) — because the strip's upper field reaches the backing plane around the slots and
  the map drops it. The model takes the branch with the larger C_air (adding grounded conductors cannot lower it), which
  is MLIN exactly in the limit. Taking max(C) and max(C_air) independently was tried first and pairs branches near the
  crossover: ε_eff 5.8 % off at G/H = 2, εr 10.2.
- **The textbooks' 30π and 60π are η₀/4 and η₀/2 with η₀ ≈ 120π** — a 0.07 % offset the field solve's exact-case check
  showed before anything else; the new models use µ₀c.
- **Frankel's dispersion cannot serve a far coplanar ground**: G_f = exp(u·ln(W/G) + v) → 0 as W/G does, putting
  ε(f) at εr for every f > 0. The microstrip branch therefore takes MLIN's Kirschning-Jansen.
- **The offset stripline's parallel combination is +1.2 % at H₂/H₁ = 2 and +3.4 % at 4**; the reporter warns past 2.

## brief-artsch-2 — TLIN's physical form (2026-10-08)

- **`ComponentModelFactory` never knows which instance it is building**, so a refusal thrown there could only
  say "TLIN states …" with nothing to find it by. `ParameterRefusalException` is the seam: the factory throws
  it, `Elaborator` catches exactly that type and rethrows with `'<instance path>':` in front, so `check` and a
  run name the line as well as the keys. Other factory exceptions are untouched; a new parameter refusal
  should throw this type rather than a bare `InvalidOperationException`.
- **The angle form's arithmetic is kept literally as it was**, `E·(F ≠ 0 ? f/F : 0)`, not rewritten to
  `F ≠ 0 ? E·f/F : 0` — the latter gives −0.0 for a negative E at F = 0, which is not byte-identical.
- **Anything that reads a TLIN's `E` directly does not see a physical-form line.** The Smith paste recogniser
  is one: it reads `E` and returns "cannot read" for a line stated by `L`, which is a refusal rather than a
  wrong answer, so it was left.

## MCURVE — the radiused microstrip bend (2026-10-11)

Owner request: a curved (smooth) bend in the library; until now MBEND, a corner, was the only bend.
Physics, sources and validation status are in `docs/design/microstrip-models.md` §10.5. Three things
worth knowing that the code alone does not make obvious:

- **An angle reaches a model in RADIANS whenever the netlist states its unit.** `Units.Scale("deg")`
  is π/180, so `Angle=90 deg` arrives as π/2 — TLIN's `E` documents exactly this. MCURVE's factory
  first read it as degrees and stamped a 5 mm curve as ~0.1 mm of line; the end-to-end CLI comparison
  against an MLIN of the effective length caught it (|ΔS| 0.93 → 0.0 after the fix). **MBEND reads the
  same key unconverted** and is unaffected only because its L-C-L ignores the angle — anything that
  starts using MBEND's angle electrically inherits the trap. PCells are the deliberate exception: they
  receive degrees (`SchematicToLayoutGenerator.TryResolveSiValue`).
- **MBEND's reference planes are the edges of the W×W corner square, not the corner point.** An MLIN
  feeding it stops W/2 short of the corner. Drawing meander MLINs corner-to-corner double-counts each
  square: on a 3-pitch, 8-bend meander at W = 856 µm the schematic read 140° where EM read 92°, and the
  edge convention brought a short-legged meander to within 0.4° of EM. MCURVE's planes are the arc
  ends, so it abuts an MLIN with nothing to subtract.
- **MCURVE is an MLIN, not a copy of one.** It constructs `MicrostripLineModel` over `(R − 0.2W)·|θ|`;
  the stamps are gated bit for bit against an MLIN built at that length
  (`MicrostripCurveModelTests.Stamps_AreExactlyAnMlinOfTheEffectiveLength`).

## MMITER — the chamfered microstrip bend, any miter, any angle to 120° (2026-10-16)

Owner request: a mitred/chamfered bend for the library, checked against an independent EM reference.
Model and validity are in `docs/design/microstrip-models.md` §10.6. What the code alone does not show:

- **No published closed form covers an arbitrary miter or angle.** KJK's L-C-L (MBEND) has 0 % and
  50 % at 90° only; against the reference solver it read a sharp corner's series L as 22 pH where the
  reference gave 35 (C within 3 %). A 2-D planar-waveguide solve of the corner shape (Wolff/Menzel) was
  tried first and was worse (L 12.5 pH, C +6 %). The excess is therefore tabulated from circuitRF's own
  planar MoM: 1,207 corners over W/h 0.2-7, εr 2.2/4.5/13, θ 30-120° (15° steps from 60°), M 0-0.8,
  interpolated in between; 113 grid holes (W/h 0.2 rows, wide strips on εr 13 at oblique angles, deep
  miters on shallow bends) are continued and listed in the generated table's header.
- **The planar kernel does not see an oblique strip as the same line.** A 45° strip reads Z_c +10 % and β
  +5 % at 40 cells/λ against the same strip axis-aligned; conformal cut cells do not converge
  monotonically (56.4/52.4/55.1/51.9 Ω at 40/80/120/160 cells/λ), staircase does (53.1 → 52.4 Ω). Even at
  160/9 staircase oblique lines read Z_c +1-6 % and β +1-3.6 %. Anyone routing at 30-60° in planar EM
  inherits this; it is not fixed here. The table measures the oblique line with its own two-length
  standard instead of assuming the axis-aligned one — doing the latter flipped the sign of a 45° corner's ΔL.
- **The accelerated solve stalls just short of tolerance on fine staircase meshes** (relative residual
  1.8e-8 against 1e-8 after 400 iterations) and narrow strips on low εr push the de-embedding standard past
  the dense ceiling into the same stall; the database used the dense solve and the finest mesh that fits.
- **A dogleg turning more than 90° must have arms longer than its middle's backward reach**, or the
  middle sits behind the port face and the edge-port calibration refuses ("metal … behind the end face").
- **The Douville-James fraction is of the corner DIAGONAL, so 50 % cuts corner to corner** (a W leg at
  90°). The reference solver puts the D-J optimum at a near-perfect match with the cut placed that way.
  `MicrostripDiscontinuities.MiterCutLength` (MBEND's artwork) projects the fraction to an `M·W` leg —
  half of it. MBEND is unchanged; this is recorded, not fixed.
- **Validation.** Five structures on a 367 µm εr 3.0 laminate vs the reference solver (port-corrected),
  0.25-12 GHz, MLIN + MMITER + MLIN: max |ΔS| 0.013-0.031, S21 phase within 0.4° at 6 GHz on the 890.7 µm
  line (1.2° on the 300 µm line, mostly MLIN's own β). MBEND on the same 90° structures: 0.021-0.057.
  Hold-out (24 off-grid geometries, circuitRF EM, f·h ≤ 1.85 GHz·mm): max |ΔS| median 0.003, 22 of 24
  ≤ 0.033; the two others are wide strips on εr > 10, where the EM extraction itself becomes non-passive.
- **The excess is a constant; the corner's LINE carries dispersion and loss.** That split is what keeps
  the excess within a few percent from 1 to 11 GHz. `MicrostripLineModel.Propagation` was factored out of
  MLIN's `Stamp` so the corner uses the same line physics; MLIN's stamps are unchanged.

## CLIN — the ideal coupled-line pair (2026-10-16)

Owner request: an ideal four-port coupled line beside TLIN, for coupler and coupled-filter work before
any geometry exists. `CLineModel` (linear, nodal-admittance stamp, no branch currents); placeable as
`SymbolKind.CLine` with no substrate, no PCell and no ground pour, exactly as TLIN.

- **Even/odd assembly.** Each mode is an ideal uniform line of its own impedance and length, stamped in
  `TLineModel.StampUniformLine`'s form (Y11 = coth(γl)/Z, Y12 = −1/(Z·sinh γl)). The 4×4 admittance is
  then the symmetric-pair recombination: same-line entries (Yᵉ + Yᵒ)/2, cross-line entries
  (Yᵉ − Yᵒ)/2. The θ = kπ (and DC) degeneracy is clamped with TLIN's own floor.
- **Port order** is 1/2 = line A near/far, 3/4 = line B near/far, 3 beside 1. Driving 1: 2 through,
  3 coupled, 4 isolated. The symbol draws 1/2 on the top line and 3/4 on the bottom one, so the pin
  ORDER and the picture agree.
- **Defaults** are a 50 Ω, 10 dB, quarter-wave pair at 1 GHz: Ze 69.37 Ω, Zo 36.04 Ω (Ze·Zo ≈ 50²,
  (Ze − Zo)/(Ze + Zo) ≈ 0.316), E 90°, F 1 GHz. E and Eo arrive in RADIANS, as TLIN's E does.
- **Eo is optional.** Absent, it equals E (homogeneous, ideal isolation). The schematic places it
  blank, and `NetExtractor` drops a blank Eo rather than emit `Eo=` — the empty-value trap, where the
  `.cnl` reader would swallow the next token.
- **Refusals** are coded: `clin.zo.not-positive`, `clin.ze.below-zo` (refused, not swapped — a
  swapped pair is a typo, and no pair of conductors over one ground has Ze < Zo),
  `clin.length.negative`, `clin.f.not-positive`.

## MCLIN, BCLIN, MBCLIN — the physical coupled pairs, and a 2D field solver (2026-10-16)

Owner request: an edge-coupled microstrip pair and a broadside stripline pair as full library parts, then
(added mid-task) a broadside microstrip pair. Physics and validation are in
`docs/design/microstrip-models.md` §10.7. What the code alone does not show:

- **One modal stamp.** `CLineModel.StampModalPair` (per-mode Z, per-mode γl) was factored out of CLIN and
  is what all four coupled parts stamp through; CLIN passes γl = jθ and its stamps are bit-identical
  (its own tests unchanged and green).
- **The Kirschning-Jansen coupled formulas reproduce the field solver to ~1 % at zero thickness, but its
  commonly quoted thickness split (Δu_o = Δu_e + Δt, each mode at its own width) did not**: against the
  solver it put the odd mode's Z 3-9 % high and εeff,o 5-12 % high at t/h 0.02-0.05. The adopted
  correction evaluates both modes at the even-mode width, lowers εeff by the single-line thickness term and
  adds the side walls' 2ε₀t/s to the odd mode in C and C₀ — within 2.5 % / 1.5 % up to t/h 0.1.
- **MLIN's conductor-loss form Rs/(Z·W) is roughly twice the field-integrated loss of a W/h = 2 line**
  (0.174 vs 0.085 Np/m at 1 GHz for a 1 mm strip on 0.5 mm εr 4.4; Pucel's closed form gives ~0.09). The
  parallel-plate form counts strip and ground currents over W only. MCLIN keeps MLIN's form for
  consistency between the two parts; the broadside pairs use the field integral. Not changed in MLIN —
  recorded, not fixed.
- **`src/Core` was built with optimisation off** (`<Optimize>false</Optimize>` in its project, for every
  configuration, including the Release CLI, until 2026-12-29), so the solver's banded Cholesky runs ~3.4× slower than the
  same loop optimised; `AggressiveOptimization` helps little and `Vector<double>` made it slower. Hence
  the moderate default grid (Z ~0.3 % from converged on thick strips), the process-wide geometry cache,
  and ~200 ms per open (MBCLIN) solve.
- **A zero-thickness strip converges slowly** (r^−½ edge field; ~O(h^0.7)) and non-nested graded grids
  make Richardson extrapolation unreliable (tried: it made the error worse), so thin strips are simply
  gridded 8× finer. The loss integral of a zero-thickness strip grows with refinement (log-divergent
  edge current) — give T.
- **The external 3D FEM reference for the 25/18 µm stack is 2-2.6 % above this solver on C11, C22 and
  C12 alike**, while the solver matches Cohn's exact stripline (thin) to ~1 % low and its own 4× finer
  grid to 0.5 %. A uniform offset on all three entries points at the reference's own box or mesh rather
  than the coupling; the test holds 3.5 %.
- **Shelton's 1966 offset-broadside closed form was not used as a check**: its implicit
  conformal-mapping parameters could not be reproduced reliably, and a remembered Cohn broadside
  formula disagreed wildly with the solver and was dropped. The exact checks (Cohn single strip, the
  parallel-plate increment of wide strips, the odd mode's mid-plane image, the uncoupled limits) stand in.
- **`InstanceNetContract` now states 4 nets for CLIN as well** as for the three new parts; CLIN had none,
  which `NetlistContractTests` reports as an unstated primitive.

## brief-modelcomposer-1 — the `.cmodel` format and `ComposedFet` (2026-10-19)

Design note: `docs/design/model-composer.md` §3–§4. Findings worth keeping:

- **A device that elaborates AS A CELL is intercepted before the primitive branch**, not built by the
  factory. `ComposedFet` is a registered token (so the reader, the catalogue and `IsPrimitive` know it)
  whose `TryCreate` refuses; `Elaborator.ComposedFetCell` synthesises a `Cell` and hands it to
  `FlattenCell`, which is what makes `X1.rg` and `V(X1.gi)` ordinary paths. The core it places,
  `ComposedCore`, IS a factory type, built from `File`/`N` through the load cache — so the synthesised
  cell is plain `.cnl`-shaped instances all the way down.
- **`m` cannot simply be stamped on every element of such a cell.** Inductors and `Mutual` allocate
  branch currents, which `MultipliedMnaContext` refuses by design. `m` parallel copies of the network
  is every admittance times `m`, so `L` and the mutual's `M` are DIVIDED by `m` and everything else
  (the core included) carries `m` as its multiplier. Watch the case: the mutual's coupling is `M`, the
  multiplier is `m`, and resolved parameters compare ordinally.
- **The synthesised values are literals, written with `ToString("R")`**, so the elaborator's re-parse
  returns the identical double. The DC equivalence against the SDD reference came out bit-identical
  (same register compiler on both sides), so the 1e-12 gate has real margin rather than sitting on
  the edge of rounding.
- **`CompiledSddExpr.EvalDual` allocates its gradient per call**; `EvalDualInto` writes into caller
  memory and is what `EvaluateInto` uses, so an HB grid evaluates a composed core with no allocation
  per sample. `CompileNamed` seeds physical names (`vgs`, `vds`, `T`) instead of `_v1…`.
- **The load counter is PER FILE** (`ComposedModelCache.LoadCountFor`). A process-wide count reset by
  one test class is disturbed by any other class loading a model in parallel — xUnit runs classes
  concurrently — so a "loaded once" assertion on a global counter is a load-dependent flake.
- **`.npy` entries inside a ZIP** go through RfCore's own codec via new stream overloads
  (`DataSetExporter.ExportNpy` / `DataSetImporter.ImportNpy`); the path forms now delegate to them, so
  there is still one writer and one reader.

## brief-modelcomposer-2 — tables, ANNs, guided extrapolation, symmetry (2026-10-19)

Design note: `docs/design/model-composer.md` §4.7–§4.11. Findings worth keeping:

- **The linear continuation's derivative is NOT the boundary gradient.** `f(p_b) + ∇f(p_b)·(p − p_b)`
  has `p_b` moving with `p`, so its exact gradient is `∇f(p_b) + Pᵀ H(p_b)(p − p_b)` with `P` the
  projection's Jacobian. Dropping the Hessian term leaves a Jacobian that disagrees with the value
  everywhere beyond an edge (not in a vertex cone, where `P = 0`) — Newton still converges, slowly, and
  the small-signal result is inconsistent with the large-signal one. Hence both evaluators return the
  Hessian along a direction; `GuidedExtrapolationTests` checks the Jacobian against finite differences
  beyond an oblique edge, where an axis-aligned shortcut would also be caught.
- **The training polygon must be convex, and the validator refuses one that is not.** For a
  non-convex polygon the nearest point jumps across the medial axis outside it, and the continued
  VALUE jumps with it — not merely the gradient.
- **Distances are measured in domain-normalised coordinates.** `d` mixes volts and degrees, and
  "5 % of the domain's extent" only means one thing per axis once each axis is scaled by its extent.
- **Not-a-knot, not natural, for the table spline.** A natural spline's zero-curvature end condition
  costs O(h²) at the grid edges, where a device's interesting region often sits; not-a-knot is O(h⁴)
  up to the ends and keeps one coefficient per site. Axes of two or three sites (a two-temperature
  model) are one cubic piece carrying the line or parabola exactly.
- **The base `ComponentModel.EvaluateGrid` allocates five scratch arrays per call** on its
  `EvaluateInto` path — per grid, not per sample, but HB calls it every Newton iteration. A model that
  must be allocation-free overrides `EvaluateGrid` and writes into the `GridResult` directly.
- **Two DC operating points reached by different Newton paths agree only to the solve's tolerance.**
  The default `NonlinearAbsTol` is 1e-6 A; behind 10 Ω that is ~1e-5 V, far looser than a 1e-9
  comparison. Gates that compare two different solves tighten it (1e-12) rather than the comparison.

## brief-modelcomposer-9 — the thermal node of a composed FET (2026-10-19)

Design note: `docs/design/model-composer.md` §4.1–§4.4 and §12. Findings worth keeping:

- **Pin 4 is the junction node, and what attaches there is in PARALLEL with the model's Rth.** The brief said pin 4
  "is the thermal node" and "exposes ΔT", and its gate asked for an external network to act "as a series thermal
  resistance should" — which cannot both hold with one pin and a ground. The owner asked for what the references
  and the industry do: [P1] Fig. 6.32 puts `Rth ∥ Cth` from `Tj` to the ambient, [R11] ch. 7 says the model needs a
  fourth terminal loaded by the thermal impedance, [T20] §4.3 connects a lumped network's top node to the model's
  exposed thermal node, and compact models keep their own Rth/Cth from that node to thermal ground. The gate
  (`ThermalPinTests`) checks `Rth ∥ Rext`.
- **The thermal node is a CELL net, not a minted state node.** The dispersion node `x` is minted by the elaborator
  (`__composed_<path>_x0`) because nothing outside the core touches it; the thermal node carries the cell's own
  `Rth`/`Cth` and, on a four-pin instance, the caller's net, so it is the core's fourth NET (`gi di si t`) and its
  last port. `InternalStateNodeCount` stays the count of minted nodes.
- **`InstanceNetContract` fixes a model's net count before any expansion**, so a model whose net count depends on
  its file must answer from the model (`core.HasThermalNode ? 4 : 3`). The elaborator's own length-guarded
  expansion never saw the fourth net: the contract refused the line first, naming 3.
- **The T lane maps through the drain–source image like a voltage lane** (the current negates, the gate branches
  swap, `Qd → −Qg − Qd`) and lands in the thermal port's column of `dg`/`dc`; the port's own row is `−∂P/∂v` with
  `P = i·v` from the already-scaled terminal currents, so the scaling and the image are both inherited for free.

## brief-modelcomposer-10 — trap states as nodes of a composed FET (2026-10-19)

Design note: `docs/design/model-composer.md` §3.1, §3.2 and §13. Findings worth keeping:

- **The trap node's normalising capacitance trades two floors, and 1 mF is where both clear.** A rate model's node
  carries `q = C·phi`, `i = −C·D`; Newton is invariant to a row's scaling, so `C` changes no solution — only two
  floors. The DC engine's `gmin` (applied to every node unless `ConductanceRegularization` is `Never`) moves a DC state
  by `gmin·phi·τ_emit/C`: 1e-12 of it at 1 mF and τ_emit = 1 ms, 1e-14 at 1 F. But in HB the round-off of the charge's
  large DC part (`C` times tens of volts), multiplied by `kω`, floors the residual — measured ~`6e-5·C` A at 2 GHz with
  eight harmonics, ~`1.6e-4·C` with sixteen. At 1 F HB stalled at 1.6e-7 A with hundreds of backtracks even at −20 dB
  drive; at 10 mF at 3e-9 A against a 1e-9 tolerance; at 1 mF it converges in six iterations, and at 2 GHz its floor is
  6e-8 A, 16× under the 1e-6 A default. The FD Jacobian oracle reads ~4e-3 on the trap block's small off-diagonal
  entries at every `C` — FD noise beside the `jkωC` diagonal, not a wrong derivative, since Newton converges
  quadratically at 1 mF. A GHz run at much tighter `Tol` with many harmonics will meet the floor first.
- **A comparison of S-parameters between two DC solutions must tighten the DC tolerance.** `NonlinearAbsTol` is 1e-6 A
  by default; two devices that reach the same bias by different Newton paths (a trapped model and its frozen-state
  twin) stopped 1e-6 V apart, which moved S21 by 3.8e-6 — a frequency-flat difference that looks like a modelling
  error. At 1e-14 A it is 1.2e-7, the trap node's own `1/(ωτ)` residual.
- **The capture exponential is continued by its tangent above e^20.** A DC Newton start has every state at 0 V, a full
  drain voltage from its solution: `e^((28 − 1)/0.05)` overflows. Above `u = 20` the capture rate is already ~5e8 times
  its reference, so no solution sits there, and the continuation is C¹ where the brief asks C∞ — only off every
  solution. A `Custom` model written to equal it must continue the same way (`if(u<20, exp(u), …)`), or it diverges
  from the same start.
- **`RuntimeEvaluator.MaxInputs` is 7** (vgs, vds, T and up to four trap states), and the core's seeds, gradient
  buffers and `MaxPorts` follow it; every caller outside the core that evaluates a constituent seeds through
  `ComposedCoreProgram.DcSeeds` (the trap states at their DC values), never a fixed `[vgs, vds, T]` span — which,
  sliced to a width-3 trapped program, silently feeds `T` in as `phi2`.

## A Tuner shorted both carriers of a two-tone run (brief-modelcomposer-16, 2026-10-20)

`TunerModel.GetZ` matched a frequency to a harmonic with `round(ω/ω₀)` and then took anything more than 1 rad/s off that
harmonic as its catch-all `Zdefault`. `HbEngine` hands a Tuner the two-tone band ruler `f_c = (f1 + f2)/2`, so under two
tones each carrier, 0.25 % off `f_c`, fell to the catch-all: a load declaring `Z[1] = 50 Ω` and `Zdefault = 1e-6`
presented 1 µΩ at both carriers, and the drain developed 1.6e-8 V for 15.7 mA. The run converged and its IM3 looked like
an IM3. Found through the Model Composer's two-tone validation, whose bench loads the device with a Tuner; every user
two-tone bench with a Tuner load had it too.

The Tuner now takes P1Tone's and PnTone's band rule, `n = roundHalfUp(|f|/f_c)`, with band 0 (DC and baseband) on the
catch-all. On a single-tone grid every frequency is an exact harmonic and the band is that harmonic, so single-tone HB,
loadpull and pursuit are unchanged (the Tuner, PnTone, two-tone and Hero 5 gates pass as before). Gate:
`TunerPerHarmonicZInPlainHbTests.UnderTwoTones_TheCarriersSeeZ1_NotTheCatchAll` — the carrier voltage at the load is
2.5× the gate's (0.05 S into 50 Ω) to 1e-6.

## brief-modelcomposer-22 — one intrinsic capacitance held at the bias point (2026-10-20)

`BranchLinearisation` holds `Cgs`, `Cdg`, `Cds` or `Cm` at its bias-point value through a residual integrated along the
line from the bias point (`docs/design/model-composer.md` §24). Things worth knowing:

- **An equation charge had no second derivative anywhere.** `Dual` carries a gradient only, and the register program is
  `Dual`-only. `SecondOrderDual` is an `IAdScalar` with a 2×2 Hessian, run through `SddCompiler`'s node tree for the same
  AST, so the separable cubic gate holds `dc` to 1e-12. A central difference of the gradients holds it only to ~1e-10:
  that is the rounding floor of a 1e-6 V step. The difference remains for drift charges and for a table or ANN outside
  its domain.
- **A held surface has no temperature column.** On a self-heating model whose charges read `T` (the shipped
  SyntheticGan), the bias-point S-parameters of `LinearC` and of every branch combination match one another exactly.
  They differ from the model's by |ΔS| 6.8e-10 at 0.5 GHz, the thermal node's slight reach into the charge. Isothermal,
  they match the model to 1e-12. MC-21's `LinearC` gates ran on a model without self-heating, so this had not shown.
- **Check (c) reads exactly 0 A on every charge-based device**, the model as fitted included. Harmonic balance writes
  the displacement current as `jkω·Q_k`, so its DC term is zero by construction. It confirms that a mode's charge is
  single-valued, but cannot rank modes.
- **The example's power sweep does not converge above 13 dBm, with no switch set.** On `GanPowerSweep` the fitted model
  stops at 100 iterations at Pin 14 and 16 to 21 dBm. `ExampleWorkspaceLoadsTests.TheGanBenches_Run` passes anyway,
  because it reads `AnalysisConvergence.Converged`, which a parametric sweep never sets to false. The per-rung truth is
  the sweep's `Converged` cube. The cause is the drain-lag trap node and the thermal node TOGETHER. At 18 dBm, cold, the
  fitted model takes 100 iterations and 596 backtracks and fails. `DrainLag=false` converges in 16 iterations,
  `SelfHeating=false` in 23, and both off in 14. The device Jacobian matches finite differences everywhere except the
  continuation's known kinks. So the stall is in the HB solve of the two coupled slow state nodes, not a wrong derivative.
  Not fixed here; the MC-22 sweep gate stops at 13 dBm and says why. Fixed by MC-25 (the HB line search's norm), and
  the gate is back at 22 dBm: `src/Engine/RESOLVED.md`.

## A `.cmodel` zipped by a tool refused its own `arrays/` folder entry (2026-10-20)

`CmodelFile.Read` refused every entry under `arrays/` that did not end in `.npy`, and the folder entry `arrays/` itself
is one. circuitRF's own writer never emits it, but MATLAB's `zip`, `zip -r` and an operating system's "compress" all do,
so every hand-built model with a Table or ANN was refused as `arrays/: an entry under arrays/ is not a .npy.` The reader
now skips an entry whose name ends in `/`. Gate: `CmodelFormatTests.AFolderEntryUnderArrays_IsSkipped`.

## A `.cmodel` array may be a plain `.npy` (2026-10-20)

`arrays/*.npy` entries were read only in circuitRF's own structured result layout (`__meta__` JSON, row-major), which a
script writing a model of its own had to reproduce by hand — the hardest step of writing one. `PlainNpy` now reads a
plain `np.save`-style array (`<f8` or `<f4`, either `fortran_order`, any shape, 0-d as a list of one) before falling back
to the structured reader. A plain array has no axis names or values, so a table may give each axis's sites as a list
`<name>.<input>`; without one the values axis must still be named after its input. ANN vectors accept a `1 × n` or
`n × 1` shape, since a MATLAB vector is two-dimensional. Gate: `PlainNpyTests`.

## A measure's last operand was read as its unit (2026-10-20)

`CnlReader.TryParseMeasurementLine` lifted any trailing word as the unit, so `measure Gt_dB = Pout_dBm - Pin` read as
`Pout_dBm -` with unit `Pin`, and failed to evaluate at every sweep point. The netlist→schematic drawing carried it into
the Model Composer example's `.csch`, where nothing re-read it. A word is now a unit only when the whole text does not
parse as an expression and the text before the word does — the rule `Units.LiftInlineUnit` already applies to
variables. Gate: `CnlReaderTests.Measure_TrailingOperandIsNotAUnit`.

## A `VerilogA` instance's `m` was sent to the model (brief-modelcomposer-26, 2026-10-21)

`CreateVerilogAModel` forwards every instance parameter except the host's own (`File`, `Model`, `Pins`, `OpVars`) and
temperature, and `m` was not in that list. The comment a few lines below it says circuitRF's own `m` multiplies the
component and `$mfactor` is not passed, so that it is never applied twice. The elaborator did apply `m`, but the model
was also handed `m=2` as a parameter. It declares no `m`, so every placement with a multiplier was refused
(`'<model>' has no parameter named 'm'`). `m` is now kept back, and the elaborator's multiplier scales the whole device,
its internal nodes' rows included. That is equivalent for an internal inductor branch: the row is scaled, and its
solution is unchanged. Gate: the `M2` case of `CompiledVerilogATests`, where the `.va` with `m=2` sits 2.8e-14 in S from
two parallel copies.

## An `ExtDevice`'s `m` was sent to its provider too (2026-11-08)

The same defect on the kit path. `CreateExternalDeviceModel` forwarded everything but `Provider` and `Type`, so a kit
cell passing its multiplier into its compiled device (`m=m`) was refused with `'<model>' has no parameter named 'm'`,
even at `m=1`, while the elaborator applied `m` as well. `m` is now kept back there too. `$mfactor` is still not
passed: the usual Verilog-A compiler gives every model one, but the ABI does not require it (the fake OSDI model has
none), and passing it on top of the elaborator's scaling would count the copies twice. Gate: `ExtDeviceMultiplierTests`,
the fake model's `crf_rc` at `m=1` and `m=3`.

## A `VerilogA`'s relative `File` resolved against the working directory (brief-modelcomposer-28, 2026-10-21)

An SnP's and a `ComposedFET`'s `File` resolve against the workspace root (`Elaborator.ResolveFileReference`); a
`VerilogA`'s went to `VerilogAFileResolver.ProviderNameFor` as written, which is `Path.GetFullPath` — the process's
working directory. A relative path therefore worked only when the run happened to start in the right folder, and no
shipped workspace could name a `.va` at all. `ResolveExtDeviceParameters` now resolves a `VerilogA`'s `File` selector
by the same rule, and the parameter editor describes the file by it too. An `ExtDevice`'s parameters are untouched:
they belong to its provider. Gate: the example's `GanVerilogA` bench (`File=synthetic-gan/gan_4x125.va`), run by
`ModelComposerVerilogABenchTests` and checked by `ExampleWorkspaceLoadsTests`.

## `SnpModel`: a Touchstone block with no Z is stamped as its S (brief-emdc-2, 2026-10-24)

`SnpModel.Stamp` converts S to Z and stamps the Z(ω) branch form. An ideal open (S = I) has no Z: a 3D EM result's 0 Hz
row through a DC block is exactly that, and a circuit's DC solve through it went NaN. When the converted Z is not
finite, the block is now stamped through `IdealSBlockModel.StampWaveConstraints` (each port's node against the block's
reference node), whose rows have no singular case. A block with a finite Z stamps exactly as before, so no existing
result moves. Gate: `Em3dDcRowTests.ACircuitsDcSolve_ThroughTheSolvedGapCapacitor_PutsTheLoadAtZero`, a 5 V source, the
gap capacitor's `.s2p` and a 50 Ω load: 0 V at the load.

## MTEE and MCROSS simulate the arms they draw (brief DFR26-5, 2026-10-24)

`L1`-`L3` (tee) and `L1`-`L4` (cross) were drawn by the PCells and ignored by the models, so a tee with 2.9 mm arms
simulated as a bare junction. Each arm is now an MLIN section from the pin to the junction's reference plane at the
crossing arm's edge — through arms `L − W3/2`, the tee's branch `L3 − max(W1, W2)/2`, the cross's arms `L − (the other
pair's wider width)/2` — with the Gupta-Garg-Chadha network between them (`Microstrip/JunctionArms.cs`). The sections
are `MicrostripLineModel.LineAt` stamped through `TLineModel.StampUniformLine`, exactly what an MLIN stamps.

- **Assembled locally, Kron-reduced, one P×P block stamped.** The junction's ports are internal nodes of a small
  dense block eliminated per frequency; nothing is allocated in the engine. That is exact for a linear block at one
  frequency, and it keeps the part usable under a device multiplier. The one exception is the tie below: a cross in
  its straight limit (or a straight tee with a zero-length arm) allocates a branch, which a multiplier refuses.
- **The straight-line limit drops the junction, deliberately.** With the branch reaching no further than the through
  line's edge (`L3 − max(W1, W2)/2 ≤ 1 nm`) the drawn copper IS a straight line with a pin on it, so the tee is two
  lines `L1` and `L2` meeting at pin 3 and no star network; with pin 3 open it equals an MLIN of `L1 + L2` to
  rounding (1e-9 in S is the gate). Any branch past that edge, however short, carries the full junction — the closed
  forms do not taper to zero with branch length, so the limit is a step, not a smooth approach. The cross does the
  same when BOTH arms of one pair stop at the other pair's edge (arms 2/4 tested first); one short arm alone is a
  tee-shaped cross and keeps the junction.
- **Known consequence of that limit:** the model sees only its own geometry. A tee with `L3` at its minimum and an
  MLIN wired onto pin 3 as the branch is simulated without junction parasitics, although the copper on the board is a
  tee. Drawing the branch length in `L3` rather than in a separate MLIN avoids it.
- **An exact tie, not 1e9 S.** The cross's straight limit puts its two short-pair pins on one point; tying them with
  the junctions' DC-style 1e9 S conductance left ~1e-7 S of rounding on the line once a floating pin was eliminated
  (1e9 cancelled against 1e9), which broke the 1e-9 gate. `JunctionArms.StampTie` is a zero-volt branch instead.
- **No `L` declared = the junction alone, as before, reported once per instance** (`MTee:Arms`/`MCross:Arms` through
  the instance's `IReportsWarnings` drain). The artwork-to-schematic recogniser writes widths only and runs its MLINs
  to the junction's reference planes, so its tees stay junction-only and correct; they now carry that report.
  A partly declared part models the declared arms and names the missing ones.

Gate: `tests/Core.Tests/Devices/Microstrip/JunctionArmTests.cs` against `testdata/microstrip-junction-arms/`
(straight tee = MLIN of `L1 + L2`, tee = hand-built MLIN + junction + MLIN, the same two for the cross, no-`L`
identity with the junction-only stamp).

## TESTPAD: a test-point pad's closed forms (brief DFR26-7, 2026-10-24)

- `TestPadFormulas` holds every form the component uses; `TestPadModel` and the layout's impedance tool both go
  through `TestPadGeometry`, so the two cannot compute different values from the same geometry.
- **Pad C is the designer's estimate**, `ε₀εᵣπr²/h + ε₀εᵣ·2πr·ln(1 + 2r/h)`, as asked. Its rim term is larger than
  Kirchhoff's asymptotic disc result (1.54 pF against 1.12 pF for a 1.5 mm pad 71 µm over εᵣ 4.4, 0.97 pF of it the
  plates); a 3D solve of that pad on the ten-layer board put the effective shunt susceptance at 0.6× the model's
  (`src/Design/RESOLVED.md`, brief-dfr26-7).
- A layered dielectric is one layer of the summed thickness with the series permittivity, `h/Σ(tᵢ/εᵣᵢ)`.
- The via inductance is split along the via in proportion to length at each plane's barrel capacitance. Goldfarb and
  Pucel's form is not additive in length (it has a log), so splitting the WHOLE-via value is what keeps the total equal
  to the via's own.
- Lossless: no barrel resistance, no dielectric loss. A side-fed pad (no via) is one node through the via model's
  micro-ohm floor (`ViaModel.SeriesFloor`).
- One note per instance (through `IReportsWarnings`) gives the values and names the EM setup as the reference.
- A via-fed pad also warns once per instance above the via's lumped limit (a twentieth of a wavelength in its densest
  dielectric, `ViaFormulas.LumpedValidityFrequency`), as a placed `VIA` does; `ViaEpsR` was injected for this and
  had been read by nothing.

## `Values=` with `Unit=` on a parametric sweep; the lumped-validity note's frequency (2026-10-24)

- **`analysis … type=parametric_sweep Values=1.9,2.5 Unit=mm` swept metres.** `Unit` was applied to Start/Stop/Step
  only, and accepted without a word on a list; the result axis even said "metre" over 1.9 … 3.5. The reader now scales
  a `Values=` list by `Unit` too (an unknown unit is an error), so the stored values are base SI as the list form
  always assumed. The schema's summary says so.
- **"this run reaches X GHz"** in the TESTPAD, VIA and MMIC-passive validity notes named the FIRST frequency past the
  limit, not the sweep's top (a 1-6 GHz run "reached 4.25 GHz"). It now reads "this run goes past it, from X GHz".

## brief-dfr26-8 — TESTPAD's unused inner pads (2026-10-25)

- **The brief's Palace figures are not the reference.** Its gate (stub within 25 % of 3.36 pF, the eight unused pads
  worth 1.61 pF) came from one order-2 electrostatic pass with no adaptive refinement. A converged axisymmetric
  finite-difference solve of the same via (0.3 mm drill, 0.6 mm pads in 0.94 mm antipads on the eight inner planes of
  the shipped ten-layer stackup, a 0.6 mm top land, the 1.5 mm pad on Bottom) gives the stub as **1.446 pF** and the
  eight pads as **0.192 pF**. Clearing Inner 8 + 7 to 2.0 mm moves it −0.71 pF (Palace −1.00). 0.2 pF per pad is not
  reachable here: it needs more than the pad's whole area facing solid copper 69 µm away, and the planes either side are
  cleared to the same antipad. (The Palace figure's cause was a grounded barrel, not under-resolution: DFR28-5
  below.) The owner chose the field solve as the reference; the gate is restated on it.
- **The form**: each pad's rim term less the bare barrel's, both a coaxial term over a fringe length,
  `2πε₀εᵣ(t + k_r·r + k_g·(b − r))/ln(b/r)`, pad (0.2, 1.0), barrel (0.19, 1.2); `TestPadFormulas.InnerPadCapacitance`.
  Fitted to 60 single-pad solves (planes 69-460 µm apart, pads 0.45-0.75 mm, antipads 0.8-1.2 mm, drills 0.2-0.4 mm):
  7 % rms, 15 % worst. A neighbouring plane's distance moved the term 15 % at most and is left out.
- **Pads screen each other, and the via's ends take a side.** The eight pads alone sum to 0.28 pF, together 0.19 pF.
  Each side keeps half the term: all of it beside a plane with only the barrel in its hole, `1 − exp(−z/(0.72(b − r)))`
  beside another pad of the via `z` away, none beside the via's own end (its land or the test pad, no plane there).
  On the board config this gives 0.191 pF against 0.192; over five pad/antipad pairs on the board, within ±14 %.
- **`AntipadD` is one row for two things**: every uncleared plane's barrel clearance and every inner pad's antipad.
  The injection writes the technology's value into it when empty and no longer writes `Bp`.
- **The model's stub on the board config is 1.76 pF against the solve's 1.45 (+21 %)**: the designer's pad formula
  (1.54 pF) ignores the antipad under the pad's centre, which the brief left out of scope.
- **Refined Palace does not agree with the field solve on the real board (2026-10-27).** The round-26 crop was solved
  electrostatically at order 2 with three adaptive refinement passes: as built, and with only the via's eight inner
  pads deleted. Robust meshing was on; it moves no outline more than 0.5 µm.

  | Pass | As built | Pads removed | Pads' worth |
  |---|---|---|---|
  | 1 | 4.65 pF | 2.93 pF | 1.72 pF |
  | 2 | 4.57 pF | 2.97 pF | 1.60 pF |
  | 3 | 4.81 pF | 3.01 pF | 1.80 pF |
  | final | 5.02 pF | 3.03 pF | 1.99 pF |

  - The share does not shrink with refinement, so "under-resolved FEM overstates" does not explain the 1.61 pF. The
    as-built value rises with refinement, the opposite of an energy bound converging from above. Its error indicator
    was still 0.19 at pass 3: not converged.
  - The axisymmetric solve (0.192 pF) is the via alone: every pad round and centred in a round clearance, the test pad
    centred on the via. On the board the 1.5 mm pad is 1.4 mm off the via, at the end of a bottom trace, beside C211 and
    a pour. The cause of a ~10× gap is NOT found; TESTPAD's inner-pad term reads ~10× low on this board until it is.
  - The reissued TP149 report says so on page 3.

### brief DFR28-5 — the 10-27 reference was wrong; the model stands (2026-10-27)

- **Cause: the TP149 barrel was a GROUND conductor in both 10-27 cells.** The EM cells' drill hit at the TP149 via
  is labelled `GND` (the full-board import leaves it unlabelled; the label came with the hand-built EM cells), and
  `Em3dLayoutSolids` gives a via its own `Net` ahead of the copper it lands on (`viaNets`). So in an electrostatic
  solve the TP terminal's lands and all eight inner pads TOUCHED a 0 V barrel: a contact, not a capacitance. The field
  is singular at every contact circle, so the value grows as the mesh refines and grows with the number of pads
  touching. That is exactly the 10-27 table's signature (as built rising 4.57 → 5.02 pF, error indicator stuck at 0.19)
  and why "under-resolved FEM overstates" never fitted. A driven run is not affected: there every metal is PEC and
  the net label is not read. Nothing in the 3D build compares a via's own net with the copper it joins.
- **Reproduced**: rung 5 below with the barrel labelled `GND` gives 4.646 / 2.941 / 1.71 pF at pass 1 and
  5.047 / 3.046 / 2.00 pF final — the 10-27 table to within 1 %. With the barrel on the TP net it gives 0.218 pF.
- **R-1, the artwork (the round-26 crop), per layer round the TP149 via at (126.6, 117.5) mm**, sampled in 72
  directions:

  | Layer | TP copper | Clearance to other copper | In it / within 1 mm |
  |---|---|---|---|
  | Top | 0.6 mm land + trace to the RF junction | GND pour 0.94 mm over about half the circle, opening to 1.7-5.5 mm toward the RF pads | RFin/RFout copper beyond the opening |
  | Inner 1-8 | 0.60 mm round land (r 300-305 µm) | 0.94 mm round (r 470-475 µm), solid GND plane all round | nothing; nearest is a GND via barrel Ø0.2 mm, 1.12 mm away |
  | Bottom | land + trace to the 1.5 mm pad, centre 1.36 mm away | GND pour 0.94 mm over about 240°, open 2.2-4.6 mm toward the pad | the pour only |

  Every inner clearance is round and 0.94 mm, as the axisymmetric solve assumed, and no other conductor is inside one:
  the artwork is not the explanation.
- **R-2, the ladder** (Palace electrostatic, order 2, three adaptive passes; each rung as built and with the eight
  inner pads deleted; worth = the difference, pF):

  | Rung | Geometry | Pass 1 | Pass 2 | Pass 3 | Final |
  |---|---|---|---|---|---|
  | 1 | FD geometry: via, round pads/clearances, solid planes, pad on the via | 0.219 | 0.210 | 0.202 | 0.197 |
  | 2 | + the board's bottom TP copper (pad 1.36 mm off the via on its trace) | 0.236 | 0.226 | 0.218 | 0.212 |
  | 3 | + the board's own inner-layer copper, GND vias and drills | 0.230 | 0.223 | 0.215 | 0.210 |
  | 4 | + the board's Top and Bottom copper (pour, C211, RF lines), three terminals | 0.250 | 0.229 | 0.222 | 0.221 |
  | 5 | + the board outline: the round-26 crop itself | 0.222 | 0.221 | 0.219 | 0.218 |
  | 5g | rung 5 with the barrel labelled GND, as the 10-27 cells had it | 1.71 | 1.60 | 1.79 | 2.00 |

  No geometry rung moves it; the label does. Rung 1 also answers the solver question: Palace and the axisymmetric
  solve agree on the FD geometry (0.197 against 0.192; a second, independent axisymmetric finite-volume solve gives
  1.440 pF as built and 0.189 pF for the pads, converged to 0.05 % between grids). Moving the pad off the via adds 8 %.
- **R-3, convergence**: rung 5 as built 3.179 / 3.213 / 3.224 / 3.224 pF and pads removed 2.957 / 2.992 / 3.005 /
  3.006 pF — the last two passes agree within 0.03 % — so the board's pads are worth **0.218 pF**, converged.
  Each rung took 0.5-3.5 min at 6-10 GB. The Gmsh meshes of two of the fixtures failed (one inverted tetrahedron; one
  "could not recover boundary mesh") and meshed when the planes were made 50 µm wider. The as-built TP net on the board is
  **3.22 pF, not 4.65-5.02**, which also agrees with the 3.1 pF a driven run reads off the same board.
- **R-4: the model is unchanged.** It gives the eight pads 0.191 pF: −0.5 % from the FD geometry's reference and
  −12 % from the board's, both inside 25 %. The gate is restated on both references
  (`TestPadRound26Tests.UnusedInnerPads_OnTheTenLayerBoard_AddWhatTheFieldSolveDoes`).
- **Every Palace ES figure of round 26 with the via in it came from those cells**, so the 1.61 pF of DFR26-8's brief
  was the same contact, and so were the report's as-built 4.80 pF and the stub of 3.36 pF it implies. Re-solved with the
  via on its own net (order 2, two passes; the report's second revision): as built 3.21 pF, test point cut off 1.33, so
  the stub is 1.88 pF; the unused pads −0.22, Inner 8 + 7 cleared −0.94, both −1.14, leaving 0.73 pF. The clearances'
  share barely moved; only the pads' share and the totals did. TESTPAD's stubs (1.35, 1.15, 0.29 pF) read 0.44-0.53 pF
  low, most of it the 1.4 mm bottom trace from the via to the pad (rung 1 → 2 above: +0.37 pF), which the model does not
  have. A static solve now refuses such a via (`src/Design/RESOLVED.md`, brief-dfr28-5).

## A side-fed TESTPAD stamped nothing (designer round 27, 2026-10-25)

- **Symptom**: with `Feed` = N, E, S or W the pad changed nothing — S21 through a line carrying one was the bare line's,
  though the run's note named its 1.54 pF.
- **Cause**: `TestPadModel.Admittance` chained the pad's shunt C at the end of the via's ABCD and converted with the
  reciprocal form `Y = [D/B, −1/B; −1/B, A/B]`. A side-fed pad has no via, so `B` is only `ViaModel.SeriesFloor`'s
  1e-9 and `A = 1 + B·jωC` is exactly 1 in floating point: the C lived only in `C`, which that form never reads.
- **Fix**: the pad's admittance is added to `Y22` after the conversion — exact for any `B`, since a shunt at port 2
  adds to `Y22` alone. Via-fed results are unchanged. Test: `TestPadModelTests.SideFedPad_IsItsShuntCapacitance`.

## TESTPAD: the pad's capacitance depends on ClearD; Kirchhoff's disc (brief DFR27-1, 2026-10-25)

- **Symptom**: sweeping `ClearD` on a pad with `ClearLayers = Inner 8`, S11 got worse from 0 to 1 mm, then better.
- **Cause, structural**: `ClearD` never reached the pad's capacitance. Naming a plane in `ClearLayers` moved the pad's
  plate to the next plane for ANY `ClearD`, even one smaller than the pad; `ClearD` only set the barrel's clearance in
  that plane, where at 0 `ln(b/a)` went negative. 0 meant "no hole" to a designer and "a hole of any size" to the model.
- **The pad formula is now Kirchhoff's disc** `ε₀εᵣπr²/h + ε₀εᵣr·[ln(16πr/h) − 1]` (owner's choice; rim term held ≥ 0),
  replacing DFR26-7's hand estimate `… + ε₀εᵣ·2πr·ln(1 + 2r/h)`. The brief's gate (within 25 % of a field solve at
  `ClearD = D + 0.5 mm`, and joining today's value at `ClearD ≥ D`) could not both hold with the old form: for the board's
  1.5 mm pad over Inner 7 (140 µm) it gave 0.944 pF against the solve's 0.573. Kirchhoff gives 1.124 pF uncut (solve
  1.118) and 0.626 fully cleared (solve 0.573, +9 %). Every TESTPAD value and the impedance tool's pad report move with
  it; DFR26-8's board stub drops from 1.76 pF to about 1.35 (solve 1.45, −7 %; it was +21 %).
- **The cleared form** (`TestPadFormulas.ClearedPadCapacitance`): `C₁ − s·(C₁ − C₂)`, `C₁` to the cleared plane and `C₂`
  to the plane beyond. `s` is the area weight `(c/r)²` of a hole whose edge is pulled in by a strip
  `δ = (h₁/π)·[(1+g)ln(1+g) − g·ln g] + t/2` (g the dielectric beyond the cleared plane over the one before it, at most
  10; t its copper), with an exponential tail of length `1.6δ` matched in value and slope where the parabola decays that
  fast, so it joins `C₂` smoothly past the pad's edge. Non-increasing in `ClearD` by construction.
- **Reference data**: an axisymmetric finite-volume solve (pad as a 35 µm conductor in air on the outer layer, the
  cleared plane 18 µm copper with its hole filled by the dielectric, the deeper plane solid, Neumann far boundaries;
  0.2 % between grids). Six geometries — pads 0.8 to 2 mm, cleared planes 69 to 300 µm away, the next plane 69 to
  460 µm beyond, holes 0 to 3 D: the share is within 3 % of the solve when given the solve's own `C₁`, `C₂`. Inside
  the pad's radius the solve's effective hole is the drawn one less a near-constant strip; the strip's two constants
  were fitted (0.51 and 1.63, rounded to 0.5 and 1.6).
- **ClearD = 0, or no wider than `AntipadD` on a via-fed pad, clears nothing**: the plane is an ordinary plane and the
  run says so in one Messages line naming it (`TESTPAD-uncleared`, names from the injected `ClearNames`, a quoted text
  parameter the elaborator keeps verbatim). The barrel's clearance in a cleared plane is `max(ClearD, AntipadD)`. The
  artwork agrees: `TestPadPCell` keeps an explicit 0 (it used to substitute D + 0.5 mm), a pour cuts only the antipad,
  and Cut Clearances into Planes refuses with the reason.
- New injected parameters beside `Hpad`: `Hcl`/`Ercl`/`Tcl` (and `…2`) for the cleared plane in front of each face.
- Gates: `TestPadRound26Tests.PadCapacitance_FallsWithClearD_FromTheUnclearedPad_ToTheFieldSolve` (non-increasing over
  0…3·D in 0.1 mm, `ClearD = 0` equal to the uncut pad, 0.575 pF ±25 % at D + 0.5 mm);
  `TestPadModelTests.ClearD_NoWiderThanTheAntipad_ClearsNothing_AndTheNoteNamesThePlane`.

## A port's number is its identity — no silent renumbering (brief DFR27-2, 2026-10-25)

- **Symptom**: after deleting two of twelve Terms and re-running, a trace naming a deleted port still showed about
  −35 dB instead of reading as invalid.
- **Cause**: `SParameterEngine` sorted the Terms by `Num` and built the result through `DataSetBuilder.FromSnp`, which
  writes port axes 1…N. Terms 1, 2, 9, 10 became ports 1…4, so `S(4,3)` meant Terms 10 and 9, and every trace, goal and
  measurement keyed by number pointed at a different pair after an edit. The elaborator warned once per missing number
  and the gaps were then closed up.
- **Fix**: the `S` cube's `i`/`j` axes and the `Z0` cube's `port` axis carry each Term's `Num`
  (`DataSetBuilder.WithPortNumbers`). Contiguous 1…N skips the rewrite, so those runs produce byte-identical `.sNp` and
  `.npy` (checked against the previous build). If two Terms share a number the axes stay 1…N, because a coordinate
  naming two ports cannot be looked up and the elaborator already reports the duplicate.
- `DataSet.S(i, j)` (expressions, goals, measurements) and the evaluator's `ResolvePin` already looked ports up by axis
  value, so they now find the right pair. A missing port's message lists the ports the result has.
- The elaborator gives **one** warning: the numbers present, the missing ones collapsed into runs ("3–8"), and that a
  Touchstone export is refused until the Terms are 1…N.
- **Touchstone writers refuse a gapped result**, because Touchstone numbers ports by position. That covers
  `TouchstoneExporter.Export` (new status `GappedPorts`, with the sentence in `Message`; the Data Display's export
  dialog shows it) and the CLI `sparam -o x.sNp` (exit 1, `sparam.export.gapped-ports`). The wording comes from one
  place, `DataSetBuilder.GappedPortsRefusal`. `.npy`/`.mat` keep the real numbers and are not refused. `SnP` blocks
  reading a file are unaffected.
- Gates: `Engine.Tests/PortNumberIdentityTests` (axes [1, 2, 9, 10], `S(10,9)` = 0.5, `S(4,3)` refused naming the
  ports, a single warning); `Ui.Tests/Cli/GappedPortsCliTests` (exit 1 naming 3–8, `.npy` written, the exporter's
  `GappedPorts`).

## `^` and `pow()` refused a swept quantity in a measurement (2026-10-26)

`Pin_W = 10^((Pin - 30)/10)`, the dBm-to-watts step of every PAE measurement, failed over a swept `Pin` with "Cube
operand must go through Add/Sub/Mul/Div": `Value.Pow` was scalar-only, and `pow()` had its own scalar-only path.
`DataCube.Pow` now does element-wise power with the same broadcasting by axis name as `+ - * /`. A negative real base
under a fractional exponent is taken in complex arithmetic, which is the scalar `^`'s rule and agrees with
`sqrt()` on a cube. `Value.Pow` and `pow()` route any cube operand to it; `pow()` on two numbers is unchanged.
Gate: `Core.Tests/Expressions/PowerOnACubeTests`.

## A worker's own log line could miss the refusal it explains (2026-10-26)

A compiled model that refuses a point writes its reason to stderr ("model fatal: … needs the bias point") and the worker
flushes it BEFORE writing the reply, but the host read stderr through `BeginErrorReadLine`, which delivers lines from the
thread pool. With every core busy (a full test run; equally a solve) the pool fell far enough behind that the refusal was
composed without the model's sentence, and a warning written at a DC solve's first evaluation was still missing when the
solve had finished. Both only under load; both classes passed alone.

- **Fix:** `ProcessDeviceWorkerTransport` reads stderr on a dedicated thread, and the exit flush now joins that thread (the
  no-timeout `WaitForExit()` waits only for the ASYNC readers, so it no longer covers ours).
- **Two pipes are still two pipes:** nothing orders the host's read of the reply against its read of the log. So the
  failed-point report (`DeviceWorkerInstance.WithWorkerOutput`) reads `ErrorOutputAfterRefusal`, which waits for 10 ms of
  quiet on the error stream, at most 100 ms. Only that path waits — a healthy evaluation never does.


## GSGPAD's model (brief-review-6 follow-up, 2026-10-28)

`GsgPadModel` is two `MicrostripLineModel`s cascaded through `MicrostripAbcd`, as MTAPER's sections are: half the
signal pad (PadW wide, PadL/2 long, the tip at the pad's middle) and the line. The ground pads are ideal ground at
the probe's reference plane, so their vias are artwork only. Gate: `tests/Engine.Tests/Devices/GsgPadSParamTests.cs`
matches the same two MLINs wired by hand to 1e-9.

## `A.P("probe")` and `A.Pt("probe")`: power through an IProbe in a measure line (brief ENV-MEAS-2, 2026-10-28)

`EvalProbePower` reads `Pprobe_fund_W` (`P("Iout")`), `Pprobe_W` (`P("Iout", k)`, `k` through `ResolveSpectralArg`, so
an index or a product tag) or `Pprobe_t_W` (`Pt("Iout")`), cubes the envelope and HB engines emit.

- **The branch and spectral axes are found by NAME and every other axis is kept.** Deliberately unlike `V`/`I`, whose
  third and later arguments slice sweep axes by position: a positional argument is the one thing that changes meaning
  when a sweep is wrapped around the analysis, so `P` offers none. One point is `at(…, "Pin", i)`.
- **`at`'s third argument is a POSITION along the axis (0-based, negative from the end), not an axis value**, and it
  returns a rank-0 cube, not a scalar. The brief's example `at(ENV1.P("Iout"), "Pin", 20)`, read as "Pin = 20 dBm",
  would have been the 21st point; the docs and the reference topic say position.
- **Precedence:** the accessor is taken when the first argument evaluates to a string and the DataSet holds no cube
  literally named `P`/`Pt`. The brief also asked that the `Pprobe_*` cube be present, but the "no IProbe" and
  "set SaveWaveforms=yes" errors are exactly the cases where it is absent, so absence is answered by those errors
  rather than by falling through to "no cube named P".
- **Errors say what is missing**: an unknown probe lists the run's probes; a DataSet with `__ProbeBranches` but no
  `Pprobe_fund_W` (a DC run) says `P` is read on envelope and HB; one with neither says to place an IProbe in series
  with the load.

Gates: `Core.Tests` `ProbePowerAccessorErrorTests` (errors, precedence); `Engine.Tests` `ProbePowerAccessorTests`
(values, sweep shapes, `at`, the PA block); `Ui.Tests` `ProbePowerTraceRerunTests` (a `P` measure's trace and a
`Pprobe_fund_W` trace both become a family when a re-run wraps an outer sweep, through the existing carry).


## Four SPICE-reader defects found by importing open process kits (brief-gdf-1, 2026-10-30)

Each one was invisible on the kits circuitRF had been tried against and silent when it struck.

- **A file over 512 KB was classified by NAME only, never opened** (`PdkImporter.PeekLimitBytes`). One
  kit keeps every corner it offers in a single 755 KB model library; it landed as "unknown (.spice)", so
  the kit offered no corners and no part got a model. The cap had been chosen for cost and became a
  correctness rule — the same mistake the 4,096-byte peek window already records, one level up. Every
  file now gets the 64 KB head window; the read is chunked and stops at the first zero byte, so a large
  binary file costs one 4 KB chunk. `PeekLimitBytes` now only bounds the whole-file reads discovery does
  (×8). Cost on a kit whose 44 per-corner MOSFET model files are 1.1–1.3 MB each: import 2.5 s → 6.8 s
  cold, because those are now read — they are the kit's models. Gate: `PdkCornerImportTests.I5`.
- **A cloned kit's `.git` folder was enumerated as kit content** — hooks, packs and indexes in the
  report as "unrecognised" (69 files across one kit's two clones), and its pack files peeked.
  `EnumerateFolder` walks one folder at a time in the order the recursive enumeration used and skips
  `.git`/`.svn`/`.hg`. Gate: `PdkCornerImportTests.I6`.
- **A trailing `$`/`;` comment on one `+` continuation line cut off the rest of the statement.** The
  comment was stripped AFTER `Join` had glued the physical lines, so `+ p5 = 2e-15 $ units` on line 5
  of a `.param` block bound `p5` and silently dropped every parameter after it — 64 of one kit's process
  constants; the first symptom was an "Unresolved name" from a capacitor that named the next one.
  `Join` strips each physical line's trailing comment before joining (the post-join strip stays: a quote
  can span lines). Gate: `SpiceReaderHygieneTests.H19`.
- **`SpicePassiveModelBinding` composed values WITH spaces** — `({rsh}) * ({l}) / ({w})`,
  `(({w}) - ({narrow}))`, `(({c}) * ({scale}))` — breaking the rule this file already states: a rewritten
  value carries no whitespace. `CnlWriter` wrote them verbatim and `CnlReader` read `*` as an unknown
  unit, so ONE bound resistor in a kit made every netlist extracted from a design using that kit
  unreadable — the GUI's own Simulate netlist included. Gate: `SpicePassiveModelBindingTests.B9b` (the
  round trip); B2/B4/B9 re-pinned to the spaceless form.
- **`CAP` was not read as a capacitor card's fixed capacitance** — the dialect's own name beside `C`;
  a kit stating only `cap=` had every capacitor left unbound. Gate: `SpicePassiveModelBindingTests.B5b`.

## A record symbol's escaped quotes, and its body terminal (brief-gdf-1 follow-up, 2026-10-30)

- **`\\"` inside a quoted template is an escaped quote, not a delimiter.** `KitSymbolFileReader` ended the
  value at it, so `value=\\"expr( … )\\"` read as two backslashes, every attribute after it in the
  template was lost (three of one kit's MOSFET symbols' four geometry expressions), and the remainder was
  forwarded to the device as a fixed parameter. Matched EXACTLY — a quote preceded by two backslashes, the
  only spelling in 738 occurrences across three kits — so a value ending in one backslash is unchanged; a
  template value opening with one now reads to the matching one, whole. Gate:
  `KitSymbolFileReaderTests.K20`.
- **A `format` line that writes a parameter among the terminals** (`@pinlist @body @model`) is read into
  `KitSymbolFile.ExtraTerminals` → `PdkPart.ExtraTerminals`. It is the only such shape in the three kits
  (30 symbols). Anything else between `@pinlist` and the model reference yields nothing. Gate: `…K21`.

## Diode and bipolar cards on circuitRF's own physics: the level gate, the dialect's defaults (brief-gdf-1b, 2026-10-30)

- **A diode or bipolar card was bound without looking at its `LEVEL`.** A level-9 bipolar card (a
  different transistor whose `IS`, `NF` and `RE` share Gummel-Poon's spellings) would have parsed,
  converged and been wrong. `SpiceModelCardTranslation` now refuses any stated level but 1 for `D`,
  `NPN` and `PNP`, by card, type and level, on every import path; an honoured `LEVEL=1` is no longer
  listed as dropped. Gate: `KitCardTranslationTests.AStatedLevelCircuitRfDoesNotImplement_…`.
- **An unstated bipolar parameter took circuitRF's component default, not the dialect's.** The BJT's
  factory defaults describe one particular transistor (Vaf 71 V, Br 3.3, Ise 1.6 fA, Cje 83 fF, Xti
  6.5 …), so a card stating only `IS`/`BF`/`RB` silently gained an Early effect, base leakage and
  junction capacitance it never stated. The translation now writes the dialect's defaults for every
  unstated parameter (zero is "not modelled" for each knee, Early voltage and `VTF` in `BjtModel`,
  which is the dialect's infinity) and says so in a note. The diode's defaults already agree with the
  dialect's and are untouched. `ModelCardImportTests.OldSpiceMultipliers_…` re-pinned: `Ise` may now
  appear, at the default, never sourced from `C2`.
- **`TREF` is read as `Tnom`** on diode and bipolar cards — the same quantity, the extraction
  temperature. Unread, a card stating `TREF=25` ran as though extracted at 26.85 °C.
- **`DcAffectingUnmapped`** lists what a binding leaves behind that would move a DC operating point
  (sidewall/density saturation currents, knees, tunnelling, `C2`/`C4`, substrate current,
  quasi-saturation, temperature coefficients); a literal zero — and `NKF` at 0.5 — is inert and not
  listed. Gate: `KitCardTranslationTests.DcAffectingUnmapped_…`.
- **A section reading another section of its OWN file was refused as a cycle.** The reader's
  open-file guard keyed on the file alone, so `.lib typical` holding `.lib 'self.spice' dio` — one
  kit's whole corner file is written this way — read nothing behind it. Keyed on file AND section now;
  re-entering the same section is still a cycle. Gate: `KitCardTranslationTests.ASectionIncluding…`.
- **A resistor line stating its own `r=` on a card holding only `TC1`/`TC2` was left unbound** for want
  of a sheet resistance. The line's value is the resistance and the card adds its coefficients. Gate:
  `KitCardTranslationTests.AResistorStatingItsOwnValue_…`. `SpicePassiveModelBinding` is public now:
  extraction runs it on the one-element cell a primitive kit symbol becomes.
- **A record symbol's netlist line is read for what it calls**: `KitSymbolFile.Element` (`spiceprefix`,
  else the template name's first letter), `CalledName` (the format's model token with `@model`
  substituted, a literal prefix kept) and `ElementArguments`, carried on `PdkPart`. A `D`/`Q`/`R`/`C`/`M`
  symbol is pointed at the one file declaring its card (test, regression and LVS folders excluded; the
  canonical library breaks a tie; still ambiguous → unpaired) and never handed a subcircuit by name
  likeness.
- **D1 decided (owner left it to judgement): an `X` symbol pairs with the subcircuit its line calls**
  (`PdkImporter.StatedSubcircuitFor`) — exact name, terminal count = pins + extra terminals, ties broken
  by the canonical library then by `NominalCornerFiles` (the files each corner file's FIRST section
  reaches, walked as inclusion lines rather than parsed — one kit imports ~9 s either way). Ambiguous or
  absent → unpaired, never a likeness guess. **Checking folders are excluded from every pairing**, the
  likeness matcher's included. Why it is not the 2026-08-08 revert, and the per-kit numbers, are in
  `docs/design/pdk-import.md` §9; the comment on `src/Core/CLAUDE.md`'s "Automatic exact-name binding"
  line predates this. Gates: `StatedSubcircuitPairingTests` (the stated name over a test-folder copy;
  a per-corner definition resolved to the nominal corner's).

## Review of briefs gdf-1 / gdf-1b: pairing, element letter and the DC gate (2026-10-30)

- **A record symbol's element letter is read off the FORMAT's first word**, which is what writes the
  line: `@spiceprefix` gives the template's prefix (or what follows it when blank), `@name` the name's
  first letter, a literal letter itself. Read off the template alone, `X@name` with `name=R1` became a
  primitive resistor, and a format never writing `@spiceprefix` became a subcircuit call because the
  template set one. Gate: `KitSymbolFileReaderTests.K22_…`.
- **A stated-name symbol with an extra terminal also pairs with a definition of its pins alone**, which
  extraction already accepts; the stated count is preferred when both exist. Gate:
  `StatedSubcircuitPairingTests.ASymbolStatingABodyTerminal_…`.
- **A primitive part's card file takes the same nominal-corner tie-break as a stated subcircuit**: a card
  declared once per corner file left the part unpaired. Gate: `…APrimitiveCardDeclaredOncePerCorner_…`.
- **Checking folders are matched by WORD, not prefix**: `test…` also excluded a model folder whose name
  merely began with those letters. The word list (`PdkImporter.CheckingWords`) keeps every word the
  prefix rule caught in a measured kit's folder names as far as known; the three open kits were NOT
  re-measured after the change. Gate: `…AModelFolderWhoseNameBeginsWithTestLetters_…`.
- **`DcAffectingUnmapped` returns null for a family with no DC list**, and extraction refuses the built-in
  on null — the routing had sent every translatable card type (JFET, MESFET, VDMOS, classical MOS, bead)
  to the built-in while only diode and bipolar cards had a "refuse rather than approximate" gate. A
  capacitor or inductor card lists nothing (an open and a short at DC); a resistor card lists all it
  leaves behind but noise and the geometry words.
- **Diode: `JS` binds as `Is`** (the same saturation current, both × AREA — it was refused as left behind),
  **and `IBVL` is DC-affecting.** Gates: `KitCardTranslationTests.ADiodeCardStatingJs_…`,
  `…ListsTheLowLevelBreakdownCurrent`.
- Checked and NOT a defect: a section reading itself under another case is already caught as a cycle at
  once — the reader's open-file set compares case-insensitively.

## Designer round 32 — a series-measured S2P gave a passive filter gain at single frequencies (2026-10-30)

- **`SnpModel.Stamp` converted S → Z, and a part measured in SERIES has no Z.** A supplier's capacitor or inductor
  file is usually a series measurement (S11 + S21 = 1), and I − S is singular for every series element: cond(I − S)
  was ~1e16 at every sample of the field file, and the converted Z was ~1e17–1e20 Ω of rounding noise. Most
  frequencies came out solvable by luck. Wherever a sweep point fell EXACTLY on a file sample (100 MHz + k·21 MHz
  against a 25 MHz sweep: every 525 MHz), a 3.9 pF part read |S11|² + |S21|² = 3.86, and the filter built from it
  showed +1.09 dB of gain and steps on the plot. That is the "it started adding points" the field report described.
- **Fix: a block whose converted Z exceeds `IllConditionedZOverZ0` (1e6) × |Z0| is stamped as its S** through
  `IdealSBlockModel.StampWaveConstraints`, the path brief-emdc-2 already took for a non-finite Z. It is exact for any
  S, so the threshold only decides which of two correct forms a well-conditioned block keeps, and no golden moved.
  Gate: `SnpStampTests.SeriesMeasuredFile_OnAndBetweenItsOwnSamples_IsTheSeriesElement`, which fails with the old
  stamp at the exact sample (S21 0 + 0.566j against 0.701 + 0.458j).

## An override nothing reads is warned (2026-11-01)

An instance override on a SUB-CELL that the cell neither declares nor reads (`cap:CB a 0 Kx=3`, where `cap` has no `Kx`)
is bound into the cell's scope and never looked at, so the circuit is built as if it were absent — and `check` said
nothing. It cost a yield measurement 500 identical trials: a hand-written `PartScale=k` on a vendor cell that had been
extracted WITHOUT its scale parameter. `Elaborator.WarnUnreadOverrides` now warns (`unread-override:<path>.<name>`).

**Undeclared is not the test — unread is.** Scope lookup walks up the parent chain, so a name the cell does not declare
is still visible to every expression below it, including in a cell it instantiates. The warning fires only when no
expression in the cell, or in any cell under it, mentions the name (identifier tokens, cached per `Cell` object); a cell
whose text will not tokenize is not judged. Primitive instances are deliberately not covered: their parameters are read
by a dozen per-family resolvers, and a list of what each one reads does not exist in one place. Checked against every
shipped example (323 documents) and every `testdata` netlist (82): no warning. Gate:
`tests/Core.Tests/Elaboration/UnreadOverrideWarningTests.cs`.

## An unresolved name names the skipped line that defined it (2026-11-01)

A `.cnl` line the reader does not know (`var x=1`, written by an agent used to another netlist
dialect) is skipped with a read warning. That warning travels on the ELABORATED netlist, so when the
skipped line was the definition of a name, elaboration threw `Unresolved name 'x'` and the warning —
the actual cause — was never printed: not by `check`, not by any run verb, not by the GUI.

`Elaborator.Elaborate` now catches `UnresolvedNameException` and, when a skipped line mentions the name
as a whole word, rethrows it with that line quoted, plus the spelling of a global variable when the
line looks like `<keyword> <name>=…`. `UnresolvedNameException` gained a third constructor argument
for the appended reason; `Name` and `Scope` are unchanged, so every catcher keyed on them is too.
`check` separately reports the read warnings when elaboration fails (`src/Cli/RESOLVED.md`). Gate:
`tests/Core.Tests/Netlist/SkippedLineCauseTests.cs`.

## SnP entry offsets: who reads an SnP block's S, and whether it sees them (brief-sens-2, 2026-11-01)

An SnP instance may state `SdB_i_j` / `Sdeg_i_j` (and `Reciprocal=auto|tied|untied`). `ComponentModelFactory`
parses them into `SnpModel.Offsets` (null when none is nonzero), and `SnpPerturbation.Apply` is the one place they
touch a matrix. The defect this guards against is a path that silently reads the unperturbed FILE. Verdict per reader:

| File | Verdict |
|---|---|
| `SnpModel.Stamp` | applies them, after interpolation; at 0 Hz the magnitude only |
| `SnpModel.ActivityFor` | measures the perturbed file (`SnpPerturbation.ApplyToFile`) on its own grid |
| `SParameterEngine` | S only through `Stamp`; `BlockWaves` and the SDD control path read `PortBranchIndices` (bookkeeping) |
| `NonlinearDcEngine`, `HbEngine` | S only through `Stamp`; `ValidateMultiPortBranch*` and the HB pin-current path read `PortBranchIndices` |
| `HbLinearExtractor` | stamps the linear partition — sees them |
| `ChainModel`, `SystemBlockPassivity` | read no SnP data (their comments cite `SnpModel` as the pattern) |
| `ComposedModelCache` | a `.cmodel` cache; reads no SnP data |
| `SmithCascade` | reads its own Smith elements' Touchstone files; an element carries no offsets |
| `EnvelopeSnpFit` | fits the FILE — refuses a block with a nonzero offset: "SnP 'X''s S-parameter offsets are not applied by the envelope's rational fit" |
| `FieldCosimulation` | the port fields are the file's structure's — refuses by name |
| `ThermalCircuitLink` | the losses are the 3D view's structure's — refuses by name (`FilePath` alone is also read, to identify the instance) |

Three traps found on the way:
- **`deg` is a SCALED unit (to radians).** An offset written `Sdeg_2_1=10 deg` evaluates to 0.1745; a bare `10` to
  10. `Elaborator.ResolveSnpParameters` therefore reads a `Sdeg_` value with `deg` as its site unit and converts
  back, so both spellings are ten degrees. `dB` is an identity unit and needs nothing.
- **`NumFlat.Mat<T>` is a struct over its storage.** "Returns the same instance" on the zero-offset path is the same
  `Memory`; `Assert.Same` boxes both and always fails.
- The tie rule needs the file, so the factory loads it (through `TouchstoneCache`) only when an offset is stated —
  an upper-triangle key on a tied block is then refused at ELABORATION, which is how `check` names it; with no
  offset stated nothing is read there and a missing file stays `SnpModel`'s own refusal, naming the instance.

## A `parameters` line dropped V, A, W, dB, dBm and % (2026-11-03)

`CnlReader.ParseParameterDeclarations` took the word after `name=value` as a unit only when `Units.IsKnown` said so.
That table holds the linear-scale units and leaves out the scale-1 base symbols and the measurement units, so
`parameters Vds=3 V` read as `Vds=3` with the `V` skipped and nothing said. The number was the same, but the
parameter was not unit-bearing: under var-unit-wins a site unit that names it (`Vdc=Vds mV`) scaled it, where the
variable `Vds = 3 V` is left alone. Found by brief vendorlib-6, whose check compares a model's declared parameters
with its manifest's.

The line now follows the instance line and the variable assignment: `Units.IsRecognizedUnit`. It also strips a `;`
comment first (`parameters L=5 ; Y=1` used to declare `Y`), rejoins spaces around `=` with the instance line's
`MergeSpacedAssignments` (`L = 5` used to lose `L`), and puts any other bare word in `ReadWarnings` instead of
dropping it (`W=5 mils` was 5 in base units, unannounced). `VendorAReader`'s own `parameters` parser had the same
`IsKnown` test and takes the same fix. No `.cnl` in the repo carried such a word. Gate:
`tests/Core.Tests/Netlist/ParameterDeclarationUnitTests.cs`.

## A VerilogA's relative `File=` in a `.cnl` resolved against the process's directory (brief vendorlib-15, 2026-11-03)

`CnlReader` rebased a quoted relative `File` against the netlist's source directory for SnP and wBond only. A VerilogA
`File="models/X.osdi"` reached the elaborator as written, and `ProviderNameFor`'s `Path.GetFullPath` resolved it
against the current directory, so a `.cnl` with a model-relative device ran from its own folder and failed from
anywhere else. Found by Export to Library's self-check on a model with a compiled device. The reader now rebases a
VerilogA `File` through `FileReferences.Rebase`, which leaves an unquoted bare word alone, since that may be a
variable the elaborator binds in scope. Gate: `ProtectedModelTests.Export_ShipsThisBuildAndTheOthers_AndCompileStartsOff`.

## MGAP: the end-to-end gap, and where its closed form departs from EM (brief-sdl-9, 2026-11-03)

`MicrostripGapModel` is the symmetric pi of a gap between two lines of one width: `Cg` across it, `Cp` from each end to
ground, from the usual even/odd-mode power-law fits (`MicrostripGap`). Quasi-static and lossless; an open at DC. `S ≤ 0`
is refused at elaboration through `MicrostripGap.Refusal` (a `Diagnostic`, which `UserFacingTextGateTests` requires of a
new message below the firewall), and the range checks (W/h, S/W, εr) warn through the instance's reporter.

**The reference is the planar engine's electrostatic solve, not its full-wave one, and the full-wave one was tried
first.** A de-embedded full-wave run of feed-gap-feed against a thru of the same feeds, with the feeds removed by
splitting the thru's ABCD, gave a `Cp` that wandered from +13 to −20 fF across 2-10 GHz and an S21 phase of 126° at
2 GHz where a capacitive pi is near 90°. The gap's |S21| is 0.01-0.1 and the de-embedding's own error floor there was
reported at 0.022 in |S| — the instrument cannot see the quantity. The gap is quasi-static, so
`PlanarDeembed.StaticCapacitanceMatrix` on meshed strips answers it directly; how `Cg` and `Cp` are separated from the
strips' own line and open-end capacitance is in `testdata/microstrip-gap/README.md`, with the convergence (about 1.6 %)
and a cross-check of the open end against the length-extension estimate (about 3 %).

**What it found, left as fitted:** within the stated W/h ≤ 1 the closed form is good (|S21| within 0.5 dB, 0.5°). At
W/h = 2 it reads `Cg` 8-14 % low and `Cp` 1.5-3.2 fF low; at W/h = 2 with S/W = 1 — both ratios at their limit, S/h = 2
— `Cg` is 43 % low, 4.9 dB in |S21|, because there `Cg = Co/2 − Ce/4` is a small difference of two fitted numbers. The
even-mode fit's two branches also step at S/W = 0.3 (about 30 % in `Ce` at W/h = 1), and nothing smooths that either.
The 50 Ω line on the schematic-to-layout substrate is W/h = 2.17, so a gap placed there warns by default. Gate:
`tests/Core.Tests/Devices/Microstrip/MicrostripGapTests.cs`, region by region at the README's own bounds.

## A cell whose name holds a space, placed in a schematic, did not simulate (2026-11-07)

The extraction wrote `Filter Board:X1  n1  n2 …` and the reader, which recognises an instance by a colon before the first
space, skipped the line with a warning. Simulate goes through that text, so the instance dropped out of every simulation of
the schematic that placed it; the `define Filter Board (IN OUT)` line always read. Cell names with spaces are legal and common
in the examples. `CnlWriter.TypeToken` quotes a type that holds whitespace (`"Filter Board":X1`) and the reader takes the
quoted form. Gate: `tests/Core.Tests/Netlist/SpacedCellNameTests.cs`.

## Deembed: one model class, the cascade stamp, and what an SnP and a Deembed cancel to (brief-de-2, 2026-11-07)

`Deembed:X … File="f.s2p" NumPorts=N` builds an `SnpModel` with `Inverse = true` (the EM Field Data precedent), so every
engine site that reads a block's port branches through `is SnpModel` works unchanged. It reads its file through the SnP's
own `TouchstoneCache` interpolator with the SnP's settings and inverts that interpolated S at each frequency.

- **It stamps the inverse's CASCADE matrix, not an S-matrix.** The inverse of an ordinary fixture often has no S-matrix
  (src/RfCore/RESOLVED.md, DE-1): a series 100 Ω in 50 Ω undoes to a series −100 Ω that shorts the two reference
  terminations together. The stamp is 2K rows of `[b1; a1] = T·[a2; b2]` in power waves, one branch current per port
  flowing into the block, exactly the branch layout the SnP has.
- **What the pair cancels to is the SnP's accuracy, not the Deembed's.** On the 2- and 4-port test networks, and on the
  6-port at its own grid points, `SnP(f)` then `Deembed(f)` is a through connection to ≤ 1e-12 (measured 1e-15). On the 6-port
  (a FET's extrinsic network, nearly a through connection) at 9.91 GHz the residue was 1.4e-10 and 2.2e-10 in the two
  orders. The cause is the SnP's existing Z stamp: there |Z| is 2.4e7 Ω, under the 1e6·Z0 switch to its S-wave stamp, and
  the SnP ALONE is off its own interpolated S by 2.0e-10, while the Deembed reproduces the inverse of that S exactly. The
  gate therefore bounds the pair by twice the SnP's own error (a rounding error of a stamp depends on the matrix around it).
  Lowering that switch, or stamping every SnP as S, would remove it, and would move existing SnP results by up to that
  amount; not done here.
- **DC comparisons need gmin off.** The paired circuit has more nodes than the part alone, and gmin's 1e-12 S on each was
  the whole 2.6e-11 V difference. With gmin 0 the two agree to 1e-16.

Sites that read a block's FILE rather than its stamp, and what each does with a Deembed:

| Site | Done |
|---|---|
| `EnvelopeSnpFit.Apply` | Not fitted: a Deembed undoes a network, so it would have to advance what that network delays, which no causal rational model can. It keeps its stamp, taken to first order around each harmonic, and the run warns once by name |
| `SParameterEngine.BlockWaves` | Matches `SnpModel { Inverse: false }` only; a Deembed is not an EM result |
| `ThermalCircuitLink` (finding the block that is a 3D view's result) | Excludes `Inverse` blocks; the list of input files still includes a Deembed's file |
| `EmFieldBlocks`, `FieldCosimulation` | No change: they key on `RecordPath`, which a Deembed never has |
| Sensitivity, yield, tunables, `check`'s entry list | No change: they key on the `SnP` type string. The factory refuses `SdB_i_j`/`Sdeg_i_j`/`Reciprocal` on a Deembed by name |
| `ActivityFor` (NDF) | Always `BlackBox`, with a note saying it is the inverse of its file's network and has gain wherever that network has loss |
| `NonlinearDcEngine`/`HbEngine` SDD control-current validators | Name the block "Deembed" in their messages |
| `ProtectPartition.OutsideTypes` | Lists `Deembed` beside `SnP`: a data block stays in the wrapper |

A 0 Hz point where the fixture has no DC path (a series capacitor) is refused naming the instance and the frequency, with
where to put the bias. `LinearDcEngine` raises it as an exception rather than returning it as a refusal, as it does any
stamp-time refusal.

## Found building the TRL and De-embedding example (brief-de-5, 2026-11-07)

- **A Deembed path grounded at both ends is not removed, and now warns.** Pins k and N/2+k are the two ends of one path
  through the network. With both on ground, the current leaving one is not tied to the current entering the other (ground
  absorbs the difference), so the cascade is not a through connection on that path. On a FET's floating six-port with
  pins 3 and 6 grounded, a known core came back with |ΔS| 0.55; with the device's source on its own net to pin 6, 8e-15.
  `Elaborator.WarnDeembedPathsGroundedAtBothEnds` names the instance and the pin pairs (keyed once per instance). Gates:
  `DeembedTests.BothEndsOfAPath_OnGround_IsNamed_BecauseThePathIsNotRemoved` and its own-net counterpart.
- **`abs()` refused a result cube** ("Value is Cube, not Complex") although the expression reference gives `abs` and `mag`
  as one function; `abs` now takes the cube as `mag` does. `mag` of a REAL cube returned it signed (`DataCube.Mag` passed a
  real cube through); it is now the absolute value, as on a scalar. Gate: `AbsOnACubeTests`.
- **`X(i, j)` by port number worked only on a cube named `S`.** `CAL.SA(2,1)` (a TRL fixture) failed with "Expected 3
  slice arguments, got 2". Any qualified cube with port axes `i` and `j` now takes the pair as `S` does
  (`DataSet.PortTrace`). Note `SP1.Y`/`SP1.Z` exist only in the written results file, not in the measurement context, so
  `SP1.Y(1,2)` in a measurement is still "no cube named Y". Gate: `PortPairOnAnyMatrixTests`.
- **The DE series' refusals are coded diagnostics** (`UserFacingTextGateTests` had failed since DE-1 on 17 new thrown
  sentences). The user-facing ones became `DeembedDiagnostics` (here) and `TrlDiagnostics` (`src/Design/Circuit`), thrown as
  `DeviceRefusalException`, `ParameterRefusalException` (which gained a `Diagnostic` constructor; it is still caught and
  re-prefixed by message) and `TrlRefusalException`. Each renders the sentence it replaced, so every catch site and test
  reading the message is unchanged. The six `ArgumentException` contract checks in `NetworkInverse` and `Em3dGenerator`
  went on the allowlist: product code calls the `Try*` forms, which return their reason.

## Port ranges: one S matrix per device on a shared bench (2026-11-07)

Owner request: a bench with two S2P parts gives one 4-port `S`; a designer wants each part's own S21. The 4-port
cube is unchanged; `measure DUT_2 = SP1.S(3:4, 3:4)` makes ports 3 to 4 a matrix of their own, renumbered from
1, so `DUT_2(2,1)` is the bench's S43. Detail in `docs/design/measurements.md` "Port ranges".

- **The bracket form already accepted `SP1.S[:, 1:2, 1:2]` and silently meant port 2 alone.** A pinned `i`/`j`
  in brackets is a port number (`ResolvePin`), but a bracket range was the raw end-exclusive 0-based position
  pair. Two meanings of `1:2` beside each other would have been a trap, so a range on `i`/`j` in brackets is now
  refused (`measure.ports.bracket-range`), naming the parenthesised form. The Data Display's `a..b` range is a
  different spelling and was left as it is.
- **`lo:hi` parses only as a call argument** (`Parser.ParseCallArg`, a `PortRangeExpr` node). A conditional's
  `?:` is consumed whole by `ParseExpr`, so a colon left after an argument can only open a range.
- **A bare `DUT_1(2,1)` was an unknown function.** The built-in table's fallback now tries a name in scope
  holding a cube with `i` and `j` before refusing, so an earlier measurement reads back by port number in a
  later measure line and in a goal.
- **No trace parser read `Name(i, j)`.** `TraceExpression.ScanRefs` skipped a cube name followed by `(`, so even
  `SP1.S(2,1)` typed into a trace found no cube. `PortPairSpelling` rewrites it to the bracket form ahead of both
  parsers and of `plot --trace`, so the card shows the pinned port rows exactly as a picked trace does.

## A kit shipping its libraries once per simulator paired no device at all (2026-11-08)

Measured on an open kit imported whole (216 parts): every device symbol that calls a subcircuit by name
stayed a provider-backed ExtDevice, and a run said the kit supplies no circuit for it. The same symbols
paired when only that kit's SPICE-dialect model tree was copied out.

- **The kit ships one model library per simulator**, each in its own directory with its own corner files,
  and the copies share file names. `StatedSubcircuitFor` (and `CardFileFor`, the same three steps for a
  primitive's card) breaks a tie by the canonical library, which is keyed on the FILE NAME, so every
  tree's copy passes; then by `NominalCornerFiles`, which walks every tree's corner file, so every copy
  is its own tree's nominal. Two candidates were left and the part stayed unpaired. Only the 3 devices
  defined in one tree alone paired, so `RestrictToUsedFlavours` still picked the right corners and
  nothing looked wrong at import.
- **`PreferTheKitsMainLibrary` already said which tree is the kit's main one** (the directory defining
  the most subcircuits) but only the likeness matcher's first-wins rule read that order; the strict
  stated-name path never did. `OnTheMainTree` is now the last tie-break of both: it applies only when
  the candidates lie in different directories, one directory defines strictly the most subcircuits, and
  that directory holds exactly one candidate. Variants in one directory and trees of equal size stay
  unpaired. A manifest `parts` entry still wins, because the installer checks the discovered definition last.
- **Not the cause, though named as candidates:** `.if/.else` in the subcircuit body, the `.lib`-section
  includes, the `@spiceprefix@name @pinlist @model` format and a `body=` extra terminal all read
  correctly. The kit's other simulator copy also leaves its devices INCOMPLETE (an element letter the
  reader does not read), but its capacitor and bipolar copies read whole, so completeness alone cannot
  pick the tree.
- Result on that kit: 174 → 207 of 216 parts paired, every device to the SPICE-dialect tree. 171 of the
  174 were standard and I/O cells paired by likeness, unchanged. The MOSFET's DC point agrees with the
  hand-bound value. Gates: `StatedSubcircuitPairingTests` (`…OncePerSimulator…`: the main tree's copy
  for a subcircuit and for a card, and equal trees unpaired).

## A SPICE comparison used as a number did not evaluate (2026-11-08)

The dialect has one kind of value: a comparison is 1 or 0, and a condition is any non-zero number. Open process
kits use this to switch a term off or clamp a value at zero (`rz=rspec/w-(flag>0)*rq/w`, `a=(a0>0)*a0`).
circuitRF's evaluators keep Bool apart from Real, so `Bool * Real` threw, the parameter stayed unresolved, and
what reached the user was the model card downstream refusing the parameter that was assigned from it ("expects
a number, but is set to 'rz'"), far from the line that caused it.

- **Fixed in the translation, not the evaluator.** Coercing Bool to Real in `Value`/`SddEvaluator` would change
  circuitRF's own language, where a comparison in arithmetic is a refusal. `SpiceExpression.RewriteTruthValues`
  (the last step of `Translate`) walks the AST by POSITION: a comparison, `&&`/`||` or `!` where a number is read
  (an operand of arithmetic or of a comparison, a call argument, a branch, the whole value) becomes
  `if(cmp,1,0)`; a number where a condition is read (an `if`/ternary condition, an operand of `&&`/`||`/`!`)
  becomes `x!=0`. Both evaluators accept that form. The second half matters too, because a `.func` or `.param`
  whose value is a comparison is now a number, and one used as a condition must still read.
- **An expression that needs neither is returned exactly as written**, so no existing value is reprinted. One that
  needs it is printed fully bracketed by `SpiceBehaviouralSource.Print`, as the time rule already does. Text the
  parser cannot read, or that holds a node the printer cannot write, is left as it was.
- Measured on a kit's 2 µm × 20 µm resistor: before, the run stopped with the error above; after,
  0.1 V / I = 74.114 Ω against the reference simulator's 74.152 Ω. That run needed the
  instance's `m` removed by hand, and the 0.05 % left was the worker's 300.0 K against 300.15 K (0.15 K at the
  card's tc1 of 0.0031/K is 0.047 %). Both are fixed by the two `ExtDevice` entries of the same date.

Gate: `SpiceExpressionTests.AComparisonIsANumber_AndANumberIsACondition` (every operator and position, 16
cases), `AComparisonAlreadyInACondition_IsLeftAsWritten`, `ASwitchedTermInASubcircuitEvaluates`.

## External devices: noise sources in the descriptor, and their densities at a stated bias (2026-11-09)

`ExternalDeviceDescriptor.NoiseSources` carries what a worker's `describe` lists under `"noise"`: each source's name and
its node pair in the type's own node numbering, −1 for ground. Empty for a type that declares none and for every
provider that does not speak the protocol, the two being the same thing to a caller (as with `OpVars`).

- `IExternalDeviceInstance.EvaluateNoise(voltages, freqs)` is a default interface method returning null, so the other
  worker kinds and in-process providers need no change. `DeviceWorkerInstance` sends `noise` only when the descriptor
  declared sources, and it uses eval's framing: the node voltages in eval's layout, then the frequencies. A reply whose
  source count or payload length does not match is refused as a desync (`external.noise.reply-mismatch`), never read
  as a result.
- `ExternalDeviceModel.ReadNoiseAt` goes through `Guarded`, so a failure names the instance. Like
  `ReadOperatingPointAt` it takes the bias from the caller, and it returns one device's densities: the caller applies
  the multiplicity.

## Expressions: `nf()` and `ns_circle()` (first named `nf_circle`), read off a noise run (2026-11-09)

`nf(SP1.S, Γs)` (dB, `{…, freq}`) and `ns_circle(SP1.S, NFdB[, npts])` (complex `{…, freq, point}`) are network
built-ins in `Evaluator.Network.cs`. Nothing in them computes noise: they read the NFmin, Rn and Sopt cubes of the
analysis that owns the S cube and call `NoiseMetrics.NoiseFactor`/`NoiseCircle`.

- **The owner lookup is the network metrics' own.** `ReadSNetwork` already found the owning DataSet through
  `MeasurementContext.TryFindOwner` for its Z0; `SNetwork` now carries that DataSet, so a sliced or computed S is refused
  exactly as for `mu`. Γ is on Re Z0 of port 1 of each sweep slice, which is what the engine references Sopt to; a
  sweep stacks NFmin/Rn/Sopt as `[sweep…, freq]`, one value per S matrix.
- **There is no stability-circle function to follow.** The Data Display's stability circles are trace-card items drawn
  from a centre and a radius, not expression values. `ns_circle` returns points instead: a closed loop, point k at
  2πk/(npts − 1), so the first and last coincide (scikit-rf's `nf_circle` layout, which the Pozar gate compares point
  for point). A Data Display expression trace must reduce to one axis, and a network function's S argument cannot be
  sliced per sample, so the circle reaches a Smith chart as a measurement (`measure NF2 = ns_circle(SP1.S, 2)`, trace
  `NF2[~, :]`).
- **No answer is NaN, never a plausible number.** `nf` at |Γs| ≥ 1 (the formula goes below Fmin or negative there) and
  `ns_circle` below NFmin (no circle). Refusals are coded (`NoiseFunctionDiagnostics`, `measure.noise.*`): not a
  two-port, a run without `Noise=yes`, and malformed arguments.
- `SParameterAnalysis.WithSweeps` takes an optional `noiseExpr`, so the analysis editor's Noise box replaces `Noise=`
  while every other key is still carried by the one copy.

Gates: `NetworkMetricFunctionTests` (the refusals; a circle is closed and each point is its own NF through `nf`; the NaN
rules) and `SParamNoiseTests.NfFunctions_AgreeWithTheRunsOwnCubes` (a 75/50 Ω run: `nf(SP1.S, 0)` = NF, which the
engine takes from Cs, and `nf(SP1.S, SP1.Sopt)` = NFmin, to 1e-9) and `NsCircle_PozarEx12_5_ThroughARun` (scikit-rf's
points, the closed-form centre and radius to 1e-9, the textbook's to 1e-2).

## Expressions: the noise functions take Qucs's and ngspice's names, an output port, and a circle from parameters (2026-11-09)

The functions were renamed and extended in the same PR, to the names RF simulators commonly use: `nf(SP1.S[, Γs][, port])`
(dB), `te(…)` with the same arguments (K, T0·(F − 1)), `rn(SP1.S)` (Rn/R) and `ns_circle` (was `nf_circle`), in two forms,
`ns_circle(SP1.S, NFdB[, npts])` and `ns_circle(NFdB, NFmin, Sopt, rn[, npts])`.

- **They read `Cs`, not the parameter cubes.** `ReadNoisePair` takes the {1, port} submatrices of S and Cs and runs
  `NoiseMetrics.FromWaves` on them, so one path serves a two-port and the two-port from port 1 to any port of an N-port.
  That submatrix IS the two-port: every other port stays in its own noiseless Z0, which neither reflects a wave nor adds
  one. `nf(SP1.S)` with no source is `NoiseFactorAtZ0` on that pair, the same doubles as the engine's `NF`, bit for bit.
  Γs has to come before a port (`nf(SP1.S, 0, 3)`): a lone second number could be either.
- **`ns_circle`'s forms are told apart by argument count** (2–3 against 4–5) and the first argument has to fit (an S cube
  for the first, a number for the second); anything else is `measure.noise.circle-form`, naming both spellings. The
  explicit form's parameters are numbers or equal-length cubes, and the first cube's axes lead the result, so
  `ns_circle(2, SP1.NFmin, SP1.Sopt, rn(SP1.S))` has the run form's `{freq, point}` shape and points (1e-12).
- New coded refusals: `measure.noise.port` (an output port outside 2..N), `.circle-form`, `.parameter`. `rn` and the
  run form of `ns_circle` still refuse an N-port (`not-two-port`); `not-run` now means "no Cs".

Gates: `NetworkMetricFunctionTests` (every refusal id; nf with no source, te; the explicit circle from numbers and from
cubes equals the run's) and `SParamNoiseTests.ThreePort_NfAndTeToEachOutputPort_MatchTheReference`.

## Gain and stability circle functions beside ns_circle (2026-11-09)

Brief NZ-2. `ga_circle`, `gp_circle`, `stab_circle`, `stab_side` in `Expressions/Evaluator.Circles.cs`; the math is
`RfCore.Data.TwoPortCircles`, which `RFNetwork.StabilityCircles*`/`StableRegionInside*` now call too.

- **A note is not a refusal.** "That gain has no circle at 3 of 41 frequencies" is worth saying and is not an error, and
  the evaluator had no channel for it. `Evaluator.TakeNotes()` is one, beside `TakeCompanions()`; `MeasurementEvaluator`
  reports each as the run's warning, once per measurement.
- **The maximum is `max_gain`'s, so it is MSG on a part that is not unconditionally stable.** There a constant-Ga circle
  exists past MSG mathematically; the brief asks for none, so above `max_gain` is NaN either way, with a 1e-9 relative
  slack so a circle asked at exactly the maximum is its single point rather than NaN by round-off.
- **A level per frequency.** `ns_circle`, `ga_circle` and `gp_circle` take one value per frequency as well as a number,
  so a chart drawn at a picked frequency keeps "NFmin + 0.5" meaning that frequency's NFmin.
- **`stab_circle` leaves a `side` companion**, its `stab_side`, so a measurement of it also gets `<name>:side`.
- **The squares in the stability circles are magnitudes squared**, as `RFNetwork` always computed them, so the Data
  Display's stability traces that now come through `TwoPortCircles` keep their bits.

Gates: `tests/Engine.Tests/Linear/CircleFunctionTests.cs` (closed forms on the `pozar_ex12_5` fixture's device, gains and |Γ| on the
circles' own points, an unconditionally stable part's whole chart stable, NaN and one warning above the maximum, the
shape refusal).

## Noise figure on the system blocks (2026-11-09)

Brief NZ-3. `NF`/`NFopt`/`Rn`/`Gopt` on `Amp` (`AmplifierNoiseSpec`), `NF`/`NFType` on `Mixer`; the amplifier's noise is
one more `SParameterNoise.Sources` entry (`NoiseModelKind.Specified`), written through the block's power-wave Y exactly as
an S-parameter file's noise data is.

- **NF alone is one input noise wave**: Fmin = F, Zopt = Zin, Rn = (F − 1)·|Zin|²/(4·Re Zin). That puts det C_A at zero,
  which is what a single wave is, so NF comes back exactly at Zs = Zin and the mismatch curve follows with no extra term.
- **The system blocks' `Passive` was a claim, not a measurement.** `IdealSBlockModel.ActivityFor` now measures σ_max(S)
  (over the run's frequencies for the filter, once for the flat blocks) and answers `BlackBox` above 1, as `SnpModel` does
  for a file with gain. Without it the noise analysis gave such a block Bosma noise with a negative eigenvalue. It also
  means an NDF run now refuses one by name instead of counting it passive. Return loss, isolation and directivity add in
  phase in this family, so ordinary-looking sets cross 1 (a 0.4 dB circulator at 22 dB isolation and 25 dB return loss is
  σ_max 1.09).
- **The balun is non-passive at ANY imbalance**, whatever its loss: its common mode is a lossless total reflection, and
  an amplitude or phase imbalance couples the unbalanced port into it. A balanced balun is passive and thermal.
- **A passive intermod adds no noise**, but it makes the block `Nonlinear`, and `Stamp` stands down on a nonlinear block —
  so the thermal recording goes through `IdealSBlockModel.StampLinearS` instead. Without it a PIM circulator read as a
  "built-in nonlinear model" and was named noiseless.
- **Blank noise rows are dropped at extraction** (Amp, Mixer, MixerD), and `NFType` is dropped when `NF` is blank, so a
  placed tile's defaults add no key to the netlist.

Gates: `tests/Engine.Tests/Linear/SystemBlockNoiseTests.cs`; `SystemBlockElaborationTests.AFreshlyPlacedAmplifierOrMixerExtractsNoNoiseKey`
and `NoiseExplainCliTests.Amplifier_IsListedAsSpecifiedNf` in `tests/Ui.Tests`.

## Noise in the built-in models and the composed FET (2026-11-09)

Brief NZ-4. One seam on `ComponentModel` — `NoiseSources`, `EvaluateNoise(v, kelvin)` at the instantaneous state, and
`NoiseDensitiesAt` (the per-frequency form, which an external device's worker answers) — and one branch in
`SParameterNoise`: any model that declares sources, built-in or external.

- **A model declares only the sources its keys turn on**, so a device whose noise keys are all at their defaults is
  named exactly as before. On by design: diode shot, BJT base and collector shot, MOSFET/VDMOS channel thermal, and the
  thermal noise of any stated series resistance.
- **`Gamma` was taken.** It is the MOSFET's body-effect coefficient, so the channel-noise coefficient is `GammaN`.
- **The FET family had no intrinsic gate resistance for `Tg` to act on.** `Ri` (default 0) now puts `Cgs`, the gate diode
  and the drain current's control voltage on a minted node `gi`, four ports `(g,gi) (gi,s) (d,s) (g,d)` with `Cgd` alone
  on the last; at `Ri = 0` the two-port path is untouched. `Tg`/`Td` are noise temperatures in KELVIN, unlike `Temp`.
- **A composed FET's thermal network was being given Johnson noise.** `Rth`/`Cth` are an ordinary R and C on the thermal
  node, so the Bosma path made them noisy, and the core's thermal coupling carried that into the drain. They are now
  noiseless by definition. The network's other elements are thermal at the core's requested temperature plus the
  thermal node's DC rise; its `Ri` at `Core.Noise.Tg`.
- **The vendor model library worker (`tools/senior-worker`) leaves its devices noiseless.** Its host ABI does carry a
  linear-analysis entry point (`analyze_lin`, `UserNonLinDef` word 1) and a host callback `add_lin_n(inst, i, j, re, im)`,
  which reads as a noise-correlation sink. But the worker stubs `add_lin_n` and never calls `analyze_lin`, and nothing
  available here establishes `analyze_lin`'s argument layout or the units and normalisation of what `add_lin_n`
  receives; the fake model library does not implement either. Wiring it would mean guessing densities, so it was not
  done. It needs a real kit device whose noise is known, to measure the convention against.
- **The SPICE importer now carries `KF`/`AF`** onto the diode, BJT, MOS, VDMOS and MESFET cards; the JFET and IGBT still
  drop them (no noise sources).
- **The Model Composer's Noise step is optional.** Its fit is linear: the device's chain correlation is
  `C₀ + Tg·C_g + Td·C_d`, so three noise runs of the assembled model give the basis and a least-squares solve the
  temperatures; the network's own parasitics in `C₀` are the de-embedding. Export writes `Core.Noise` only when the step
  lists data and has a result.

Gates: `tests/Engine.Tests/Linear/DeviceNoiseTests.cs`, `tests/Ui.Tests/ModelComposer/NoiseFitTests.cs`,
`SystemBlockElaborationTests.AFreshlyPlacedFetStatesNoNoiseTemperature`.

## Controlled-source delay, the Delay block and time units (2026-11-10, issue 55)

A delay `T` on the VCCS and VCVS and an ideal `Delay` system block. `ControlledSourceTransfer` holds
the shared arithmetic: `K · e^(−jωT)` with a REAL gain `K`.

- **The delay is the only source of phase**, as in other frequency-domain simulators' controlled
  sources: `e^(−jωT)`, positive `T` lags, DC untouched. A complex-gain option was built alongside it
  and taken out at the owner's direction — two ways to state a phase on one part is confusing.
- **A complex `G`/`E` is now a refusal by name** (`ComponentModelFactory`'s complex-parameter rules).
  It used to be silent and wrong in two different ways: the VCCS read a complex `G` as **zero**
  (`Kind == Real ? … : 0.0`, an open circuit) and the VCVS kept only the real part of `E`.
- **circuitRF had no time units at all.** `s, ms, us, ns, ps, fs` are now in `Units` (lower-case `s`,
  so never confused with the siemens: the table is ordinal, `ms` ≠ `mS`), with `UnitDimension.Time`
  appended LAST because `.ccell` persists that enum. Before this, `R=1 us` on an instance line was
  refused as an unknown unit — and the IGBT tile's `Tau` default row has always been `1 us`.
- **HB needs nothing special.** The linear partition is stamped per harmonic ω, so each harmonic gets
  its own delay phase; a 1 GHz HB run with `G=10 mS T=125 ps` into 50 Ω reads 0.5∠135° at the
  fundamental (−0.5 lagged by 45°).
- **The Delay block is an `IdealSBlockModel`** — matched, reciprocal, lossless, `S21 = S12 = e^(−jωT)`
  — not a controlled source: a block diagram wants a two-port in a `Z0` system, a device model wants
  a unilateral source with an ideal sense pair. Same phase factor, different element.

Gates: `tests/Engine.Tests/Linear/DelayTests.cs`, and the Delay tile in `SystemBlockComponentTests` /
`SystemBlockElaborationTests`.

## The one-argument math built-ins take a cube (2026-11-12)

- **Root cause.** `UnaryMath` serves `sin cos tan asin acos atan sinh cosh tanh exp floor ceil round int`. It branched
  Real against everything else and called `AsComplex()` on the rest, so a cube threw "Value is Cube, not Complex". In a
  measurement every swept variable is a cube. The operators and `^` already broadcast (`Value`), and `sqrt`, `log`,
  `log10`, `abs` had been made cube-aware one at a time as each was found. So `e^(j*x)` worked where `exp(j*x)` failed,
  which is why the RF Chain Budget's Steering and Canceller benches write e^(jx) as a power of e.
- **Fix.** `UnaryMath` maps a cube element by element through `DataCube.MapElements`, now internal and visible to
  `CircuitRF.Core`. The axes are kept, a real cube stays real and a complex one complex, and NaN stays NaN.
  - `conj` required a complex cube (`DataCube.RequireComplex`). `sign` refused anything that was not a real number,
    with a TypeError. Both now take a real cube and give what they give a real number. `sign` of a complex cube is
    still refused, as `sign(j)` is.
  - **`imag`, `phase` and `phase_rad` still refuse a real cube, on purpose.** A real cube is often a complex quantity
    already reduced: `log` of a complex cube is ln|z|. Giving 0 or 180 there would make `imag(log(S21))` silently 0
    and `phase(log(S21))` silently 180.
- **Unchanged on purpose.** `sqrt` keeps its own cube rule: a negative element promotes the whole cube to Complex.
  `log`/`log10` of a cube keep reading `|z|`, because `20*log10(SP1.S(2,1))` is a dB spelling a measurement may already
  use, and a complex log would change those results. The two-argument `atan2`, `min`, `max`, `polar`, `complex` and `if`
  still take numbers.

Gates: `tests/Core.Tests/Expressions/MathOnACubeTests.cs`.

## An unwired thermal pin collapsed onto an internal node was held at the ambient (issue 67, 2026-11-13)

- **What OSDI does with the pin.** circuitRF's own Verilog-A export of a composed FET writes its network on the internal
  node `ti` and, when the port is connected, `potential(t, ti) <+ 0`. The worker reports that as a collapsed pair: `t`
  is `SlavedTo` `ti` (index 10 of 14), the elaborator gives `ti` the pin's net, and the model's `1/Rth` (0.02 S for
  50 K/W) sits at `Dg[10,10]` on that net while `Dg[3,3]`, the pin's own entry, is 0. There is no branch unknown.
- **The defect.** `SelfReferencedThermalNodes` read only the pin's own diagonal, so a pin drawn on a net of its own was
  judged unreferenced and `PinUnreferencedThermalNodes` held it at the ambient. The pin carries the rise (convention B,
  `docs/design/pdk-external-devices.md` §5.1), so the part ran 25 K hot and its network was overridden.
  `NonlinearDcEngine.DeviceThermalConductance` had the same blind spot.
- **Fix.** `ExternalThermalPaths.HeldByDevice` sums every local entry that lands on a net, groups nets the model joins
  through thermal-to-thermal entries into one network, and reports that network's conductance to everything outside it
  (a network on ground is held by definition). Both checks read it. A convention-A pin, which the model holds by
  nothing, is still held at the ambient, which is right for it: its node is the absolute junction temperature.
- Gate: `VerilogAThermalTests.DrawnButUnwiredPin_IsNotHeld_AndReadsItsOwnRise` (no source added, no warning; Id and
  the pin's rise equal an open-ended 1e12 Ω to 1e-6 and agree with the `ComposedFET`). The convention-A path stays
  gated by `ThermalNodeRobustnessTests`.

## brief-paa-3 — the Phased Antenna Array component, Elements mode (2026-11-14)

- **The lattice, the coupling extension and the lattice fit moved from src/Engine/Array and src/Design/Em3d into
  `src/Core/Devices/Arrays`** (`ArrayLattice`, `ArrayCoupling`/`ArraySparseMatrix`, `ArrayLatticeFit` + `RecordLatticeFit`). The
  component builds its S at elaboration, and src/Core references no layer above it; a hook installed from above was the other
  option and was not taken, because it would make an Engine-only caller elaborate a PhasedArray differently from one that had
  loaded src/Design. One implementation each: src/Engine's pattern sum and src/Design's `RecordLattice` call these.
- **`PhasedArrayModel` stamps through `IdealSBlockModel.StampWaveConstraints`** (the wave form an SnP falls back to), one branch per
  pin, so `SParameterEngine.BlockWaves` reads it exactly as an EM Field Data block. Its S is built on the record's own frequencies
  from the record's Touchstone (TouchstoneCache) and interpolated with SnpModel's defaults (cubic spline, magnitude/angle, warned
  clamp). Measured: Level=exact on the 1×4 fixture against an EM Field Data block on the same record and circuit, S 1.9e-15 and the
  pattern 8.4e-16 of the peak (gate 1). The fields analysis takes an exact array through `PointOf` itself, its waves put back in
  record port order; embedded/isolated through PAA-2's engine, normalised as `PointOf` normalises.
- **Level=auto** is what the parameter editor's picker writes for "from the record" (a blank combo entry renders as nothing); a blank
  `Level` in a hand-written line means the same.
- **lambda(f)** is a built-in (c/f, metres). No shipped example or test defines a function of that name; `lambda` appears only as a
  device or Verilog-A PARAMETER name, which is a different namespace (a reference, never a call). The shadowing rule that applies is
  the evaluator's existing one: a user-defined function is looked up before every built-in, so one named `lambda` replaces it. It
  is UNIT-BEARING for var-unit-wins (power 1), so `0.5*lambda(f0)` in a field whose unit selector says mm is half a wavelength,
  not half a wavelength of millimetres; its argument is never scaled by a length site unit.
- **A swept Rows/Cols in Elements mode** is refused before any point runs by `PhasedArrayChecks.SweptStructure`, called by
  `ParametricSweepEngine` and by `check` alike; dependence is followed through top-level and the cell's own variables.
- **The D5 pitch warning is reported by the model when it is first stamped**, keyed on the instance and carrying both pitches, so a
  sweep reports each point past 0.02 λ and none within it (gate 3: 29 mm warned, 25.86 and 26.5 mm not).
- **Units (gate 2):** `25.86 mm`, `0.02586` and `0.02586/2.54e-5 mil` give identical patterns (0 difference); the brief's
  `1018.11 mil` is 25.8599939 mm and differs by its own rounding, 1.1e-7 of the peak.
- **Embedded through the schematic adds nothing (gate 5):** the 6×6 from the 5×5's active reflections equal PAA-2's harness
  reference to 1.1e-15; a 7×7's pattern equals the engine's sum to 1e-12 and its Γ_act the engine's sparse product to 1e-9.

## brief-paa-4 — Feed mode: element scope, weights, quantisation and the channel cell (2026-11-14)

- **A Feed-mode array is placed as its parts, not stamped as one model** (`Elaborator.PhasedArray.cs`): `PA1.feed`
  (`PhasedArrayFeedModel`, the Combiner's ideal N-way split with each path's weight), `PA1.ch[n]` (the channel cell, an ordinary
  hierarchical instance) and `PA1` (the array network, `PhasedArrayModel` with `FeedMode`, on internal element nodes). So every
  analysis that runs an ordinary circuit runs it with nothing added: S-parameters, S-parameter noise, two-tone HB with a mixer's LO
  and envelope are gated in `PhasedArrayFeedTests` gate 6. The fields path needed no change to find it: the component named
  `PA1` is still the array network, read by `BlockWaves` through its branches.
- **The beamformer is sparse, not an `IdealSBlockModel`**: that family keeps a dense (N+1)² buffer and settles passivity by an SVD,
  268 MB and an O(N³) decomposition at 4096 for a matrix whose one singular value is ‖w‖/√N. It stamps 3N entries. An element
  switched off has weight zero, so its feed port is a matched Z0 termination and the array network is stamped whole (in Feed mode
  `SAt` no longer opens an Off element at its pin: the beamformer terminates it).
- **No dense row in the beamformer's stamp.** The MNA is ordered by minimum degree on AᵀA (`MnaSystem.Factorize`), and the common
  port's row b₀ = Σ tₖ·aₖ is dense: every column in it becomes adjacent to every other, AᵀA is a clique, and the LU goes dense — a
  48 × 48 feed sat minutes in `SparseLU.Factorize` at 3 GB. The sum is written as a running chain of auxiliary unknowns
  (σₖ = σₖ₋₁ + tₖ·aₖ, four entries a row), the same equations; v₀ and i₀ stay dense COLUMNS, a star in AᵀA, eliminated last.
  The 32 × 32 gate went from 6 s to 0.8 s. The Combiner has the same dense row; at the N a schematic draws it does not matter.
- **Element scope** (`ElementScope`) binds `n`, `row`, `col`, `x`, `y` (x, y in metres, bound with the unit `metre` so they are
  unit-bearing) plus three hidden `__paa_*` bindings for the tapers; values are injected as resolved, so cycle detection sees no new
  edges. Its debug name is `PA1[n]`, unique per element, because it keys the evaluator's memo. A name of the five that does not
  resolve gets `ElementScope.WhereValid` appended to the ordinary "Unresolved name" sentence; a user VAR of that name is legal and is
  shadowed only inside element scope. The channel cell's scope is a child of the element's, which is what lets `3+0.1*n` inside the
  cell read the element.
- **Phase's degree site unit is narrower than var-unit-wins** (`Evaluator.EvalPhase`). The ordinary rule skips the site unit for any
  unit-bearing expression, which is wrong here: `360*x/(10 mm)` is unit-bearing by its literal but its value is degrees. An
  expression carrying an ANGLE (a literal or a VAR whose carried unit's base is `rad`) takes the ordinary rule; any other is a
  number of degrees. The PhaseShifter's `Phase` is resolved the same way, so `Phase=90` and `Phase=90 deg` are one angle.
- **Weight calls are opaque to the site-unit rule** (`Evaluator.WeightView`, used by `IsUnitBearing` and the bare-operand scaler):
  `steer(theta0, …)` with θ0 in degrees is a bare number of degrees, `steerDelay` is seconds (power 1, as `lambda`), the tapers bare.
  Without it, `Phase=steer(theta0,0,f0)` read the degrees as radians.
- **Identical** is decided statically: the channel cell's identifiers (its own and every cell below it, `NamesReadIn`) minus the
  names it declares itself, intersected with the five. A cell that cannot be tokenised is taken to differ. Written on the array
  model (`PhasedArrayChannels`), said in the run's notes, `check` and `explain --analysis`.
- **The tapers' line weights** (`ArrayWeights`): Taylor is the continuous n̄ line source sampled at element centres; Chebyshev is the
  M-point inverse DFT of `T_{M−1}(x0·cos(ψ/2))·e^{j(M−1)ψ/2}` — an expansion of T in powers of x cancels catastrophically at M = 64.
  Measured on 32×32 isotropic elements, `taylor(-30,4)`: −30.243 dB in both principal planes (gate 3).
- **Quantisation lobes on 16 elements do not sit exactly on the closed form's position**: the p = −1 lobe of a 45° step at 10° scan
  is at u = 0.812 against 0.749 predicted (its level −16.96 dB against −16.90), because on 16 elements the lobes' own sidelobes and
  the main beam's overlap; a periodic-error θ0 (P = 4 elements) moves it no closer (0.04). Gate 4 holds the peak to the predicted
  lobe's main lobe and its level to 1 dB, and requires the continuous line to have nothing within 4 dB there (−21.8 dB).
- **The PhaseShifter's Phase is a delay** (`S21 = e^{−jφ}`, the brief's gate 7: `Phase=90` is `S21 = −j`), the opposite sign to an
  array weight (`w = A·e^{jφ}`, R-paa4-1). A channel cell steering through it writes `Phase=-steer(…)`; said on its parameter row.
- Not done here: the parameter editor greying the weight rows in Elements mode (D2's "greyed") and the dynamic symbol (PAA-5).

## brief-paa-7 — the Phased Antenna Array as a receiver (2026-11-14)

- **The default sky is the array's own temperature, not T0.** The brief said `Tsky = Tground = T0` by default and that nothing existing would
  change; the default ambient is 26.85 °C (300 K), so a T0 default would have moved every array's noise by 10 K. Blank `Tsky`/`Tground` are the
  physical temperature (`Temperature.ResolveDeviceC` of the instance), which is exactly the Bosma noise a passive block stamps.
- **The sky's part of the correlation is split from the network's** (`ArrayNoise.Correlation`, note eq. (5)): k·Λ^½·(I − S·Sᴴ)·Λ^½ plus the
  integral of (T_b − T̄) only. Integrating T_b whole would put the EM record's losses, its discretisation and the isolated/embedded levels'
  approximations (the pattern overlap of an L0 array is not in its diagonal S) into the noise as negative or spurious correlation; split
  this way a uniform sky at the physical temperature is Bosma exactly and a cold sky on a lossless record is zero exactly.
- **Integrated over the record's 5° (or 1°) grid, the sky's part never decays with offset** — the phase turns more than a radian between
  samples once the offset is a few wavelengths, and 15,566 of a 64×64 array's 16,129 offsets read above 1e-4 of the diagonal. Taken as a
  Fourier integral over direction cosines on the lattice's period (`ArraySkyTransform`, note eq. (6)) it is resolved — and still 14,404 stay
  above 1e-4: a sky bright at the horizon is a thin ring whose transform decays as 1/√(kΔ), so the long reach is physics. Hence the next point.
- **The sky's part is held as its offset table and never filled** (`ArrayOffsetTerm`): the brief asked for a sparse fill truncated at a stated
  fraction, and with that reach a fill is dense and a harder truncation drops a coherent sum the beam's noise is made of. The run's note states
  how far the term reaches above 1e-4 of the diagonal instead.
- **Isolated and embedded arrays hold their S sparse** (`SparseNetwork`, one pattern of entries, values per record frequency, interpolated entry
  by entry exactly as SnpFit interpolates — cubic in magnitude and unwrapped phase, linear below three frequencies, clamped and warned): the
  dense N×N per frequency PAA-4 left at 4096 elements was 268 MB, plus the same again for each stamp. Passivity at size is a power iteration
  (`ArraySparseMatrix.SigmaMax`). An exact array, and one renormalised to another Z0 (at most 1024 elements), stay dense.
- **Patterns reach src/Core through one seam**, `PhasedArrayModel.RadiationSource`, filled by `src/Design`'s module initializer
  (`ArrayRadiationSource`) from the same `FieldCosimulation.Elements` the fields analysis reads, with the grid's radiated-power quadrature
  (`PlanarFarFieldPattern.SolidAngles`). Without it only a sky at the array's own temperature with no incident wave can run, and the refusal
  says why.

## brief-paa-8b — a move that reaches only a phased array's weights does not elaborate (2026-11-14)

**Per tuning move** (one `CircuitEvaluation.Evaluate` with drag output, theta0 moving, coupled E5 array, the PAA-8 channel with its shunt
capacitor; Apple M4; median of 20 moves after two warm-ups; milliseconds):

| N | channel | Release before → after | Debug before → after |
|---|---|---|---|
| 64 | no / yes | 3.4 → 3.0 / 4.0 → 3.3 | 2.3 → 4.4 / 3.1 → 4.1 |
| 256 | no / yes | 6.1 → 4.8 / 8.4 → 4.4 | 5.6 → 7.8 / 7.8 → 5.7 |
| 1024 | no / yes | 15.5 → 8.1 / 28.0 → 13.0 | 16.4 → 10.9 / 28.2 → 12.6 |
| 2025 | no / yes | 24.0 → 11.4 / 32.7 → 16.1 | 16.9 → 12.1 / 35.2 → 18.1 |
| 4096 | no / yes | 29.2 → 18.9 / 70.2 → 25.1 | 32.5 → 21.9 / 75.6 → 33.6 |

Below 256 elements the numbers are noise (a few ms either way). The 90th percentile at 4096 with a channel is 35-44 ms, the median 25-34
ms: 30-40 moves a second on the evaluation side, against 13-14 before. Run to run the median moves by ±10 ms at 4096 (one breakdown run
read 37 ms: re-weigh 18 ms, fields run 22 ms).

- **What the re-weigh does.** The circuit keeps a copy of its last full elaboration (`ElaboratedNetlist.Copy`: the same component
  objects, a copied node map, the resolved globals and the elaboration's warnings and notes, none of a run's). A move whose changed
  tunables reach only the weights (`PhasedArrayReweigh.Refusal` returns null) makes a new copy with each top-level Feed-mode array's
  beamformer component replaced, its weights from `FeedWeights` — the function `ElaboratePhasedArrayFeed` now calls too — and the globals
  resolved again (`Elaborator.Reweigh`). Gate 2: pattern, Γ_act, waves, quantised weights and a measurement reading theta0 differ from a
  full elaboration by exactly 0, with the same notes and warnings.
- **The read-set check reads directive lines value by value.** A whole `analysis …` line does not tokenize (a bare `=` is not an
  operator), and the first version took every analysis to read everything, so nothing was ever re-weighed. Each `key=value`'s value is now
  tokenized alone; one that does not tokenize (a file path) is read word by word, which can only refuse more.
- **Parse once, evaluate many — in `Evaluator` itself.** `EvalPhase` and `Eval` parsed their text on every call; an array evaluates the
  same `Phase=steer(…)` once per element, 4096 times. A per-evaluator parse cache (`Evaluator.Parse`, at most 65,536 texts; the parser is
  pure and its trees are immutable) took a 4096-element re-weigh from 26 to 18 ms. It serves every elaboration, not only arrays; Core.Tests
  (3,539) unchanged.
- **One evaluation at a time.** The re-weighed and kept netlists share models, which write state while they stamp, so `Evaluate` holds the
  reuse for its whole run (`ElaborationReuse.TryHold`, non-blocking) and a second evaluation at once elaborates as before. Nothing is kept
  when a part is `IDisposable` (the run's netlist is disposed when it ends, and it shares that part), when the request sets values (`--set`)
  or draws statistics, or when the plan solves EM; a different EM switch from the kept one elaborates.
- **What is left at 4096:** about 18 ms of re-weigh (4096 element scopes, eight injected names each, and the steer evaluation) and the
  fields run. Not pursued: the evaluation side is past the 20-a-second target, and the drawing is the other half of a frame.
- **A model's once-per-instance warning** (the array's pitch warning, raised at its first stamp) is said by the first evaluation and not by
  the re-weighed ones that reuse the model; the warnings the elaboration raised are carried over.

## brief-pch-6 — the Propagation Channel with pin ends (2026-11-15)

- **Two nets, not four.** The `.cnl` line is `PropagationChannel:CH1 tx rx`, so the model derives from `ComponentModel` and stamps
  through `IdealSBlockModel.StampWaveConstraints` with the node list `[tx, 0, rx, 0]`. Subclassing `IdealSBlockModel` would have
  put it under the system blocks' 2N-net contract, and `InstanceNetContract` states it as 2 instead.
- **Which frequency a model is evaluated at.** The model's loss in excess of free space is evaluated once at `f0`: the stated
  `f0`, else the run's carrier (`ICarrierContext`, set beside every `SetToneContext` call in HB and both envelope engines), else
  the frequency asked. The free-space part λ/(4π·d) follows λ at every frequency, which is what makes S21 Friis to the last digit
  across a sweep. A model evaluated at each HB harmonic instead would be refused at 3f0 by any model with a frequency range.
  H is 0 at DC: an antenna radiates nothing there, and λ/d grows without bound.
- **A word several models share broke the elaborator's word table.** `Los`, `Scenario` and `Polarization` are each parameters of
  more than one registry model, so `ToDictionary` over every model's word parameters threw "same key" on every channel. The
  table is grouped by name now.
- **A `.cnl` `Amp` with no `IP3=` is nonlinear.** The factory's default intercept is 40 dBm, the tile's, not the 200 dBm "ideal"
  sentinel. A test's "linear LNA" was in the HB interface beside the PA, which coupled the receive side to the Newton tolerance:
  1 % instead of 0. A linear amplifier states `IP3=200`.
- **A pattern has no polarization at its own pole unless it is a physical one.** At θ = 0, θ̂ and φ̂ depend on φ, and a boresight
  ray's φ is round-off. A fake pattern with constant Eθ therefore gave a random polarization along the line of sight, and
  rolling the receive end did not cross it. A field polarized along a Cartesian axis (Eθ = cos θ·sin φ, Eφ = cos φ for +y) is
  defined there, as every solved pattern is.
- **Realized gain from a stored pattern.** `PortFarFieldSet` patterns are per unit incident wave in the peak convention, U = |rE|²/2η₀ and
  P_inc = |a|²/2, so e = rE·√(4π/η₀) has |e|² = G with the port's mismatch in it. Two pattern ends couple as e_tx·e_rx in the global
  frame, so polarization mismatch is in H. A gain end is co-polar with the other end's pattern along the line of sight.
- **`Distance=150 m` is refused.** The design note's own example wrote it, and `m` is milli in every value, so it read as
  0.15 metres. A channel's three lengths typed in `m` are refused, naming `metre` and the bare number.
- **`Reverse=`** binds after flattening (the forward channel may be placed later), looked up beside the reverse first and then as a
  full path. The reverse takes the forward's geometry, model and rays transposed; its ends are its own.
- **Noise.** The receive pin is a `NoiseSourceDecl` from the rx net to ground with 4k·T_ant·Re(1/Z_rx), so the S-parameter, HB and
  envelope noise read it through the device-source path. An S-parameter run with `RxTant=150` gives the receive port's wave noise
  k·150 = 2.07e-21 and Te = T_ant/|H|² at the input.

## brief-pch-7 — fading and tapped delay lines on the Propagation Channel (2026-11-15)

**Nakagami's m is `NakagamiM`, not `m`.** `m` is the device multiplier on every component, read by the elaborator before
any model sees it. The channel has branch unknowns, so `m=2` is refused outright, and on any other device it would
multiply silently. The brief's `m` cannot be spelled `m`.

**`Profile` names the tapped delay line; a terrain profile is `Terrain=`.** PCH-6 passed `Profile` through to the
large-scale model, which reads a terrain CSV under that name, and the elaborator resolved it as a file path (so `TDL-A`
became `<dir>/TDL-A`). `Profile` is now a channel word, resolved verbatim and refused without `Multipath=tdl`. `Terrain`
is a file, handed to the model as its `Profile`. The parameter editor's file picker moved from `Profile` to `Terrain`,
and `Profile` became a picker of the profile names. PCH-6 was not pushed, so nothing written with the old spelling
exists outside this repo.

**A file's taps are normalized now, including PCH-6's static ray lists**, as R-pch7-5 asks, and the note says by how
much. PCH-6 took a ray's power as relative to the large-scale loss. Any existing ray list that does not sum to 0 dB
moves by that sum. A static ray keeps its Doppler; a fading tap with no `doppler` column has none of its own, since
its motion is in its fading.

**The draws' stream names need the instance path, which a model does not get at construction.** `BindReverseChannels`
(the post-elaboration pass) now sets `PropagationChannelModel.InstancePath` on every channel first, and setting it clears
the realization cache. That matters because a stated `f0` realizes once in the constructor to validate the model, under
an empty name. A `Reverse=` channel uses its forward channel's fades, so it is the same realization transposed.

**Velocity is m/s, a bare number.** The design note's example writes `Velocity=3 km/h`, but `km/h` is not a unit the
expression engine knows. Adding one is a global change to `Units`, which this brief did not make. Blank `Velocity` is
the ends' relative speed from `TxVel`/`RxVel`.

**Where fading reaches.** S-parameter and HB runs see H frozen at `TimeOffset`, fading included. HB's note now says the
fading is frozen too. The envelope multiplies each ray by its tap's gain at the receive time, at the reference
frequency's f_D in every product.

## brief-pch-8 — instance ends, clustered delay lines, polarization on the Propagation Channel (2026-11-15)

**An instance end is coupled through ray unknowns, and the coupling needs the array's branches.** Each ray is two
auxiliary unknowns (θ and φ of the field it delivers). Each unknown's row reads the transmit elements' incident waves,
(v + Z0·i)/√Re Z0 from the element node and the branch the array allocated, and each receive element's source row reads
the ray pairs. The array allocates its branches in its own `Stamp`, so a channel with an instance end has to be stamped
after every array. `ElaboratedNetlist.MoveToEnd` moves those channels last during elaboration. It rebuilds the two
position-indexed lists (the nonlinear partition, the WSProbes') because both store component indices, and moving a
component without rebuilding them would point both at the wrong components with no error.

**PAA-7's j, and only on an array receive end.** A receive element takes ½·j·Σ_r F_nᵀ·y_r. That is eq. (4) through the
channel: a pin of EIRP P·G at distance d delivers exactly what PAA-7's incident wave of density P·G/(4πd²) does,
2.5e-11 relative including phase (gate 1, off boresight, at an oblique polarization). A pin receive end keeps PCH-6's H
without the j. The bulk phase is not simulated, so a constant phase is invisible, and pin-to-pin numbers are unchanged.

**The polarized form is used only where it is needed.** Pin to pin with no ray matrix, no stated polarization and no
Faraday rotation keeps PCH-6's `Couplings` exactly. Everything else uses F_rxᵀ·M·F_tx in the global frame's (θ̂, φ̂) at
each ray's directions. The line-of-sight matrix is diag(1, −1): φ̂ of a direction and of its opposite are opposite, so
it carries the field vector unchanged. For a line-of-sight ray this equals PCH-6's global dot product. A gain end with
no `TxPol`/`RxPol` is matched to the other end's reference element along the line of sight, as PCH-6's gain end was
co-polar. Two such gain ends are both θ̂.

**Nets.** `InstanceNetContract` takes the channel's net count from its `PortCount` (one per pin end). The schematic's
pin table for the channel is a code in `SymbolPortDefs.For`: 2 both, 1 the receive pin alone, 3 the transmit pin alone,
0 none, read from the `Tx`/`Rx` rows by `EditableComponent.ChannelPinCode`. The symbol has to build its pins from that
code itself, because `Sym` treats 0 as "the default" and would have given every channel two pins. The netlist drawer's
variadic-count insertion skips the channel, as it skips the array, so it does not invent a "Tx and Rx" row.

**An EM Field Data block as an end is refused.** It is an `SnpModel` with no received-wave source nodes, so receiving into one
needs those nodes added to it. The refusal names a Phased Antenna Array on the same record as the way to have that end.

**Faraday rotation is applied where the coupling carries polarization.** With `Ionosphere=on` on a satellite path,
P.531's rotation turns every ray's field (R(Ω)·M), and its polarization-loss term comes out of the excess, since the
ends' polarizations now say what the rotation costs. A pin-to-pin link with no polarization keeps the loss term, as
PCH-2 had it. `Faraday=` states the angle. The rotation is applied at any frequency, not only below 3 GHz: P.531 gives
it everywhere, and it is a fraction of a degree above.

**CDL and ray lists take their Doppler from geometry.** ν_r = (v_rx·û_A + v_tx·û_D)·f/c. `Velocity`, `fD` and `Fading` are
refused with them, because those make a tap with no directions fade.

## brief-trn-2 — waveform sources, Idc, IC=, `time` (2026-11-15)

**One model under ten types.** `WaveformSourceModel` (V_/I_ Pulse, PWL, Exp, SFFM, Expr) holds the waveform arithmetic once,
as `ToneSourceModelBase` holds the tone table. Outside transient it stamps exactly as Vdc/Idc: its `Dc`, else the waveform
at t = 0, at DC and nothing (short / open) elsewhere. `ITransientWaveform.StampOverride` replaces that DC value while set —
the transient engine reads each source's own right-hand-side column with it (value 1 minus value 0) and clears it. A corner
of zero duration reads its LEFT value at the corner itself (segments closed on the right), so the step that lands on the
corner integrates towards the level before it and the jump starts the next segment.

**`time` is one rule in `TimeVariable`, applied lazily by the Evaluator.** Unbound, `time` inside a comparison operand
resolves to +∞ (steady state: every finite instant has passed — `time > 0` true, `time < 1n` false, `exp(-time/τ) < 0.5`
true), and outside one throws `TimeOutsideConditionException`, naming it. The Evaluator counts comparison depth and
**resets it while resolving a named binding**: otherwise a global `t2 = time*2` first resolved inside `t2 > 1` would be
memoized as +∞ and then read silently as +∞ outside any comparison. So `time` must be written in the comparison itself to
take the steady-state reading, which is also what `TimeVariable.SteadyStateError` checks on an AST.

**An SDD reads `time` through one more parameter slot.** When an equation names it, `SddModel` compiles with a `time`
parameter (+∞ by default) and `Time` sets that slot on every compiled equation (`CompiledSddExpr.SetParameter`; the
register program reads parameter slots at call time, nothing folds them). A steady-state evaluation of an equation that
reads `time` outside a condition throws at `Evaluate`/`EvaluateGrid`. A transient run sets `Time` before each step and
clears it after, so the model is back in steady state for whatever runs next.

**PWL `Points=` is evaluated per entry by the elaborator** and handed to the model as plain numbers; `File=` resolves
through `ResolveFileReference` like an SnP's, so the workspace archive (which treats any `File` parameter as a reference)
carries it. `Expr=` is stored verbatim with the resolved value of every name it reads (`_var_<name>`); a global that
itself names `time` is resolved once at elaboration and is therefore refused, not followed.

**The SPICE reader's current sources were reversed on import, and are not any more.** The dialect's `I a b v` sinks `v`
from `a`; circuitRF's current sources deliver into their first node (this file, "The two current sources"). The import
placed the same value on the same nets — every imported DC current source pushed the wrong way, silently. A current
source now takes its nets swapped (`SpiceSourceTranslation.Independent`), held by `SpiceSourceImportTests.S3`.

**SIN maps onto a tone source with two conversions.** The dialect's phase is a sine's in degrees; a tone source's is a
cosine's in radians, so `Phase = (φ − 90)·π/180`. And a tone source with `Delay` is zero before it, where the dialect
holds VO + VA·sin φ: identical for φ = 0 (the common case), different by VA·sin φ before TD otherwise. Noted for TRN-6,
which writes the dialect back.

## brief-trn-3 — the voltage-controlled switch (2026-11-15)

**It is `VSwitch`, not `Switch`.** `Switch` was already the ideal SPST/SPDT system block's engine type (`Throws`, `State`), so the
owner chose `VSwitch` — the dialect's VSWITCH family, with room for a current-controlled one beside it.

**The transition is a cubic smoothstep in the LOGARITHM of the conductance.** ln g = ln gOff + (ln gOn − ln gOff)(3u² − 2u³),
u = (vc − Voff)/(Von − Voff) clamped to [0, 1]. Linear in g would cross nine decades almost entirely at the on end (g passes
1/Roff·1e3 only at u ≈ 1e-6 of the way), so a step limit sized to the window would be spent where nothing happens; in ln g the
decades are crossed evenly. The cubic's zero slope at both ends makes g and dg/dvc continuous (gate 2: the largest step in
dg/dv over 200,000 samples is 1.4e-4 of its peak). Von = Voff is refused: a transition of no width is a step no analysis resolves.

**Hyst is state, kept only in transient, and flips only where it moves nothing.** Off, the window sits Hyst/2 further towards
Von; on, Hyst/2 further towards Voff; the state flips once the device is fully across its window, where g is at its end value
in both windows, so the flip changes g by exactly nothing and needs no breakpoint. Outside transient the model has no state and
queues a note; `NonlinearDcEngine` drains `ITransientDevice` models after its stamp loop (nonlinear models are skipped there),
which reaches DC, HB's seed, the S-parameter pre-pass and the envelope's start. A transient run calls `EnterTransient` before
its own operating-point solve, which clears the note, so a transient run never shows it.

**The reader maps VSWITCH and refuses SW.** Every VSWITCH value is written at the dialect's default when the card is silent,
because VSwitch's own Roff default (1e9) is not the dialect's (1e6). SW switches abruptly at VT with hysteresis VH, which a
smooth transition cannot express: refused naming VT. The dialect's VSWITCH transition shape is its own; what maps is the four
values, not the curve between them.

## The Propagation Channel's drop (brief PCH-10, 2026-11-15)

- **`Shadowing=on` is the default**: each drop adds the model's σ times a normal draw to the excess loss (a scenario drop's correlated
  SF instead, negated: TR 38.901's positive SF is more received power). No committed test or example used a model with σ > 0 in a
  channel, so nothing moved. `link:<ch>:PathLoss_dB` stays the model's loss; the draw is `Shadowing_dB`.
- **`Los=auto` draws the state** (`LosProbability` of the model) and evaluates the model again with `Los` forced; a stated `Los` draws
  nothing. The Chain Budget still evaluates the median (the more probable state).
- `Multipath=scenario` takes the transmit end as the base station (the 38901 model's `TxHeight` is hBS) and refuses `DelaySpread`,
  `KFactor`, the angle spreads, `Xpr`, `Fading`, `Velocity` and `fD`. `States=p681` needs `PathLoss=satellite`, `Multipath=none`, no
  `Fading`/`KFactor`/`fD`, the satellite model's `Scenario=none` (TR 38.811's states and P.681's describe the same surroundings) and a
  `StateEnvironment`; the terminal moves at `Velocity`.
- A P.681 ray's gain rides in `FadingProcess` through a supplied gain function (`FadingProcess(TapFading, Func<double, Complex>, int)`),
  described for the regime as Rician at the state's mean direct-over-multipath K.
- `SteadyDrive` (set by `EnvelopeChannel` for a drop that replays a recorded transmit side): the harmonic-balance start stamps the
  recording's first sample on the receive rows in place of the frozen coupling. `ElaboratedNetlist.Prune` removes components and appends
  others, rebuilding the index lists; removed parts that hold something are disposed.

## brief-trn-5 — time-domain measurements (2026-11-15)

**Two of the note's names collided and were renamed, not shadowed.** `at(x, t)` became `value_at(x, t)`: `at(x, "axis", i)`
already pinned an axis by position, and `value_at` already read a point by its value, so the new function was the old one
with a default — `value_at` now takes `time` after `freq`. `freq(x)` became `frequency(x)`: `freq` is the frequency variable
(`FreqDeferral.FreqName`). Every other name was checked against the built-ins and the variables first.

**`fft` is a direct DFT at the harmonics, on the record's own times.** Xₖ = 2Σx e^{−jk2πf₀t}/N with t absolute, so a phase
reads as harmonic balance's (whose phasors are full-amplitude, v = V₀ + Σ Re{Vₖ e^{jkωt}}) without aligning anything. The
window is the last whole periods ending at the record's end. On a uniform grid whose step divides the window the record's
own samples are used, the window's end point left out (it is the next period's first); otherwise the record is interpolated
(cubic, four nearest samples) onto as many points as the window held, at least 256. It reports at most 16 harmonics: at 64,
a −6 dBm amplifier's spectrum showed a smooth −65 to −82 dBm floor above H8 that only cluttered the preset.

**Harmonic power needs the probe's voltage, which the transient did not keep.** `P[time, branch]` is v·i, and the Fourier
transform of a product is not the product of transforms, so a harmonic's power could not be read from it. The run now keeps
`Vprobe[time, branch]` (the v it multiplied by), and `fft_power(v, i, f0)` gives V₀I₀ at DC and ½Re(VₖIₖ*) above, HB's
`Pprobe_W` exactly — the DC term is why it is a function and not `0.5*real(fft(v)*conj(fft(i)))`, which halves it.
`A.Vprobe("probe")` reads one probe as `A.I("probe")` does.

**The step functions read the step from the first value to the last.** A record that ends where it began has no step, so
`rise`/`fall` then take the minimum-to-maximum swing (when the end-to-start step is under a tenth of the range); `rise`
measures from the last crossing of lo before the first crossing of hi, so a noisy foot does not lengthen it. `undershoot` is
the first trough after the overshoot's peak (e^{−2ζπ/√(1−ζ²)} on a second-order step), not a dip below the starting value. A
waveform with no such edge gives NaN, so one sweep point does not fail the rest.

**check refuses a time-domain function only where the run would.** An envelope result has real `time`-axis cubes
(`Pout_t_dBm`, `Idc`, `Pprobe_t_W`), on which every function works, so `TimeDomainUse` counts transient and envelope
analyses (and sweeps around them) as having time, and anything else as not.

Gate measurements (`TransientMeasurementTests`): the −6 dBm Angelov stage over 30 ns at T/512, RelTol 1e-6 (15,846
accepted steps, 3 rejected), against HB with MaxHarm 16: worst 8e-4 dB and 0.032° on harmonics 1–5 (H5 at −77 dBc). At
4 dBm drive the worst was 1.8e-3 dB and 0.021°. HB itself floored at ‖F‖ 2.8e-10 (ideal chokes on ideal supplies), so the
gate runs HB at Tol 1e-9.

## brief-trn-6 — the SPICE deck writer (2026-11-15)

**The dialect's defaults are not circuitRF's zeros, and that decides what PULSE can say.** The ngspice manual: "If parameters
other than source values are omitted or set to zero, the default values shown are assumed" — a zero PULSE rise or fall is the
run's output step, a zero width the stop time; a zero EXP Delay2 is Delay1 plus the step; a zero SFFM carrier or signal is
1/Stop. circuitRF's abrupt edge (Rise=0) has no PULSE spelling, so it is refused by key rather than written as something that
looks the same. An unbounded Width (unstated) and a single pulse (Period unstated) are written as twice the stop time, exact
within the run. The SPICE reader still fills an unstated trailing PULSE argument with circuitRF's zero, not the dialect's step:
a deck read from outside with `PULSE(0 1)` gets abrupt edges where the dialect would give one step's ramp. Noted, not changed.

**Two behavioural-source functions are not the mathematical ones.** The manual: `exp` "has a limit of 14 for its argument,
beyond that value it will increase linearily", and `pow`, `**`, `^` all resolve to `pow(fabs(x1), x2)`. So `exp(x)` is written
`pow(e, x)`, `x^n` with odd integer n is `x*pow(x, n−1)` (an even power of |x| is the even power of x), and a non-constant
exponent is refused — a negative base's sign would depend on the exponent's value. `tanh` and `sign` are not in the behavioural
source's list and are written through `1 − 2/(e^(2x) + 1)` and a conditional; `atan2`, `round`, `int` are refused.

**CPL takes R and G as diagonals.** The manual: "For the R and G matrices the diagonal elements must be specified, for L and C
matrices the lower or upper triangular elements". A symmetric pair's per-unit-length matrices come from its modes, and R and
G have an off-diagonal (Re − Ro)/2: zero only when both modes lose alike. Every lossy MCLIN has modes that lose differently
(the conductor loss Rs/(Z·W) depends on the mode impedance), so under `SpiceLines=rlgc` only a lossless pair (CLIN) or an equal-loss pair
is written; the rest are refused by name.

**Device temperature relations differ, so a device away from its Tnom is refused.** circuitRF's junction relations take the
temperature-dependent bandgap (`Temperature.BandgapAt`) with Eg as the 0 K gap (default 1.16 eV); the dialect's diode takes EG as an
activation energy (default 1.11) and its MOS levels 1 and 3 have no XTI or EG at all. At T = Tnom every relation in both is the
identity, so the card states `TNOM` and the instance `temp` and the device sits there; away from it they are different
equations. circuitRF's nominal is 26.85 °C (300 K), the dialect's 27 °C, so `TNOM` is always written and `.options TNOM=26.85`.

**The MOS gate charge is a different model.** circuitRF's level 1 and 3 gate charge is the charge-based long-channel form
(`MosfetModelBase`); the dialect's is Meyer's capacitance set, included "only if TOX is specified". With Tox unstated neither
has a thin-oxide charge and the two agree; a Tox is refused by name.

**The diode's reverse region is not identical, and the table says so.** The dialect's diode below −3·N·Vt is
−Is·(1 + (3·N·Vt/(e·V))³) (its manual, eq. 36); circuitRF's stays Is·(exp(V/(N·Vt)) − 1). They meet at −3·N·Vt and differ by
under 0.05·Is beyond. Recombination (ISR) is modelled by the dialect only when given and its equation is not stated in the
manual, so a non-zero `Isr` is refused rather than assumed equal.

**A placed SPICE file is included, not re-translated — and that needed provenance.** The elaborated netlist holds what a
`.subckt` flattened into, not that it came from a file, so `SpiceModelNetlist.AddCell` now records the file on the cell
(`Cell.SpiceSource`), and `CnlWriter`/`CnlReader` carry it as `spice "<path>"` inside the `define` (beside `part`) — a schematic
run goes `.csch` → `.cnl` → reader, and the field would otherwise vanish in that round trip. A cell scaled by
`ScaleQuantity` (a statistical vendor part) is rebuilt without it, so its scaled contents are written element by element.

**Reading the writer's deck back needed three letters and a top level.** `K` (Mutual, M = k·√(L1·L2) resolved when the cell is
whole, since an inductor may follow its coupling), `T` (TLIN, E = 2π rad at F = 1/TD, the import's angle unit being radians)
and `B` (as `E`/`G` with that VALUE; a source of `time` alone is `V_Expr`/`I_Expr`, nets swapped for a current as every current
source here is) — and `SpiceNetlistReader.ReadDeck`, which reads a flat deck's elements into one cell instead of noting each.
`T` was in the reader's refused letters; one whose two ports have different references (two modes) is still refused.

**Fits for `SpiceFit=yes` come from the engine's own realization.** `TransientSpiceFits` runs `TransientRealization` on the
netlist and reads back each `RationalSnpModel` and lossy `TransientLineModel` it swapped in (with the fit's Z0, now recorded as
`TransientRealization.FitZ0`). The deck realizes an S fit with RationalSnpModel's own rows, each state a node on a 1/|a| F
capacitor so it carries the size of its input wave — a 1 F state would hold u/|a|, ~1e-10 V at GHz, below VNTOL.

## brief TRN-7 — the deck wrote a device's internal pins as its terminals (2026-11-15)

**Found by TRN-7's references, not by TRN-6's own gates.** The ring of MOS level-1 inverters written for
`testdata/transient/ngspice/` did not oscillate under ngspice: every instance line read `MN1 n2 0 0 0` for
`MOS1_N:MN1 n2 n1 0 0`. `SpiceDeckWriter` took the first `m.Terminals` of `ElaboratedComponent.Nodes`, but the elaborator
EXPANDS a device's drawn nets into the model's ports: a MOS's four nets become six branch pairs (drain', source'), (bulk,
source'), …, so the first four are `d s b s`; a BJT's first three are `bi ei bi`; a diode with `Rs` is `(a, int), (int, k)`.
Only a plain diode came out right. Every MOS gate was written as its source, every BJT collector as its base, every Rs diode's
cathode as a dangling internal node — and the deck still parsed and ran, which is why nothing complained.

**Fix:** `SpiceDeckWriter.DrawnTerminals` reads the drawn terminals back from each expansion's documented layout (Elaborator's
comments and `MosfetModelBase`/`BjtModel`'s port tables): MOS d = pin 0 (or pin 12 with Rd), g = pin 6, s = pin 1 (or the Rs
pair's first), b = pin 2; BJT c = pin 4 (or the Rc pair's first), b = pin 6, e = pin 1 (or the Re pair's first); an Rs diode
pins 0 and 3. The dialect's card carries RD/RS/RB/RE/RC and makes its own internal nodes. Gate:
`tests/Ui.Tests/Transient/NgspiceSolverTests.Deck_WritesEachDevicesDrawnTerminals` (a MOS with Rd and Rs, a BJT with all three
resistances, an Rs diode); after the fix the ring agrees with the native engine to 1.3e-4 of its swing over 8 periods.

**Also:** the deck now `.save`s each IProbe's first net, which the native engine records so a probe's power is v·i at a
recorded node; without it the ngspice result could not give `P` and `Vprobe`.
## RF passives — the Wilkinson plan and the planned-passive model (2026-11-15)

- **A plan is existing parts, placed.** `PassivePlan` is sections (`PlanTee`, `PlanCurve`) with node lists and poses;
  `MicrostripPlanModel` stamps each through the part's own model into the shared `LocalAdmittanceBlock` and reduces it,
  so the composite equals the same parts wired by hand to rounding (`WilkinsonSParamTests`, 1e-9). The block moved out
  of `JunctionArms` for this; its `ReduceOnto` is the one copy of the reduce-and-stamp step.
- **Every plan dimension is on a 2 nm grid** (`PassivePlan.OnGrid`). The generators round each part's own pins to the
  1 nm database unit and take halves of widths (`MTeePCell`'s `w3 / 2` is integer division). Off-grid numbers left
  two pieces that meet in the plan a unit apart in the artwork, which LVS reads as open. On the grid, every
  abutment is exact.
- **Widths and λg/4 are MLIN's at F**, from `PlanarLineSynthesis.SynthesizeWidth` over `MicrostripLineModel.LineParameters(F)`
  (the dispersive Z0), and the quarter wave from the same model's εeff. The arm's λg/4 is measured between the
  junctions' reference planes, which is where `MicrostripTeeModel` refers its star network; an output tee's through
  arms are exactly W3/2 long, so the curve's end and R2/R3 ARE the junction's ports with no line.
- **MWPD at 2.4 GHz on 20 mil RO4350B**: W 1.05768 mm, arms 0.548 mm, λg/4 18.903 mm (εeff 2.729), ring radius
  5.743 mm (10.5 W, outside MCURVE's stated 3-7 W, which it reports). |S11| −47.7 dB, |S23| −36.4 dB,
  |S21| = |S31| = −3.149 dB at F with the example's 5 mm feed lines and bends; |S11| and |S23| stay below −20 dB from
  2.0 to 2.75 GHz.
- **By symmetry the resistor never carries current for a drive at pin 1**: S11, S21 and S31 are bit-identical with
  R = 100 Ω and with R removed. This is what lets the EM results, which cannot include the resistor today
  (`src/Design/RESOLVED.md`), be compared on those three terms.

## RF passives — the Wilkinson's split ratio and broadband sections (2026-11-16)

- **K = 1, N = 1 is the equal split bit for bit.** The variant arithmetic was written so the symmetric case reduces to the
  stage-1 expressions exactly: z0·√(K(1 + K²)) at K = 1 is z0·√2; the arms' length difference d is 0 − π·c·0 = +0.0;
  the gap's offset is OnGrid(0/2) = 0, so the arms stay gap/2 + (w0/2 + w0/2) = gap/2 + w0 (halving and doubling are
  exact). `WilkinsonPlanTests.TheEqualSplit_IsUnchangedBitForBit` fingerprints every double of the plan, taken on the
  stage-1 code before the change.
- **The transformers are left out at K = 1, not drawn as Z0 lines**: they would change nothing electrically but would move
  the outputs a quarter wave and break the bit-exact plan. A K just off 1 therefore steps the outputs' phase by 90°.
- **The multi-section design**: even mode an equal-ripple transformer 2 → 1 over f1..f2 centred on F, symmetric
  (z_k·z_(N+1−k) = 2) so z_1 is the one unknown; Re Γ(θ1) changes sign once on (1, √2) for every band tried (1.2 to 10,
  N = 2 and 3), so a bisection finds it. Odd mode: the resistors make the shorted half's admittance 1 at θ1 (two real
  equations, the conjugate at π − θ1 following from the lines' symmetry) and, for N = 3, at π/2 (one more, real there).
  Newton from all-ones conductances converges in 4 to 7 steps over the same range. For N = 2 the solve equals the closed
  form R2 = 2·z1·z2/√((z1 + z2)(z2 − z1·cot²θ1)), R1 = 2·R2(z1 + z2)/(R2(z1 + z2) − 2·z2) to 1e-9; an octave gives
  z 1.2196/1.6399 and R 4.8428/1.9539 (resistor 1 at the outputs). On ideal TLIN lines each N = 2, 3 design is matched
  and isolated to |S| < 1e-9 at every zero.
- **On the example board** (20 mil RO4350B, 2.4 GHz, the 5 mm feeds and bends): the two-section divider keeps |S11| below
  −20 dB over 1.31–3.22 GHz and |S23| over 1.31–3.36 GHz, against 1.98–2.85 and 1.92–2.77 GHz for one section; at F its
  |S21| is 0.09 dB lower and its |S11| null 26 dB rather than 48 dB deep (the junction tees and the ripple). K = 1.4142
  gives P3/P2 = 3.04 dB at F against 3.01, every port below −31 dB and |S23| −37 dB.
- **NetlistContractTests failed on the first MWPD** ("MWPD states no net count"); `InstanceNetContract` now states a
  planned passive's plan pin count, so a short MWPD line is refused at elaboration.
## RF passives — the branch-line and rat-race hybrids, MBLC and MRRC (2026-11-15)

- **An MTEE whose branch ends at the through line's edge has no junction.** `L3 = max(W1, W2)/2` leaves the branch no line
  past its reference plane, and `MicrostripTeeModel` then stamps the tee as two through lines meeting at pin 3 (its
  straight-line case). `testdata/schematic-to-layout/C2-branch-line` draws all four tees that way, so its network carries no
  junction at all. The hybrids' plans give each tee's branch one W0 of the arm's own line, so the junction is simulated; the
  one-section plan laid out on C2's dimensions with no such stub is C2's network to 1e-9 (`HybridSParamTests`).
- **Two-section shunt arms share one span.** The arms of (1 + √2)·Z0 and √2·Z0 have different εeff, but both through lines
  are straight, so one span serves all three. Each arm takes the mean of their quarter waves: about ±1.5 % of λg/4 on 20 mil
  RO4350B at 2.4 GHz, which alone limits the match to about −38 dB on ideal lines.
- **The junctions move the centre a little.** With the arms λg/4 between reference planes, the tees' own reactance puts the
  one-section coupler's best match at 2.36 GHz for F = 2.4 GHz; at F it is −30 dB with 90.1° between 2 and 3. No further
  correction is applied.
- **A rat-race ring of quarter-turn sections.** A plan section turns only in multiples of 90°, so the ports cannot sit 60°
  apart on a circle. The ring is two straight runs and two 180° MCURVEs, tees 2, 1 and 3 on one run and tee 4 on the other.
  Closing it with one tee against three fixes the half-turns: π·(R − 0.2·W) = λg/4 − W0, with W0 of line between the
  right half-turn and tee 4 and λg/2 + W0 between tee 4 and the left half-turn.
- **The planned passives state their net count.** `InstanceNetContract.Expected` had no case for `MicrostripPlanModel`, so
  `NetlistContractTests` listed MWPD; it is the plan's pin count.
- **Engine.Tests links nothing above the engine**, so the C2 comparison extracts the fixture's netlist with the CLI built beside
  the tests, run as a process, as `MatchStampTests` runs `sparam`.

## RF passives — the coupled-line coupler, the interdigitated coupler and the coupled-line balun (2026-11-15)

MCLC, MIDC and MCBL are planned passives (`CoupledLineCouplerPlan`, `LangePlan`, `MarchandBalunPlan`) stamped by
`MicrostripPlanModel` through MCLIN and MLIN; `CoupledLineSynthesis` inverts MCLIN's own Kirschning-Jansen modes at F.
What would cost time to rediscover:

- **What 20 mil RO4350B builds at 2.4 GHz** (`CoupledLinePlanTests.Realisability_OnTwentyMilRo4350b` prints it). A 3 dB
  four-finger interdigitated coupler needs 138 µm fingers 69 µm apart, under a 75-100 µm board rule; 3.5 dB needs 86 µm and
  4 dB 105 µm, so 4 dB is the example's design. An edge-coupled coupler reaches 10 dB at 115 µm and needs 65 µm for 8 dB.
  A coupled-line balun matching 50 Ω to 50 Ω on each output needs −4.8 dB sections, below the coupled-line model's
  S/h = 0.1 (51 µm), and is refused; 200 Ω on each output (−9.5 dB) needs 102 µm. The balun's match fixes the mutual
  admittance 1/Zo − 1/Ze = √(2/(ZL·Z0)) whatever the impedance level, which is why a lower √(Ze·Zo) does not help.
- **The balun is exact only as TEM lines.** The plan's Ze and Zo as CLIN pairs at 90° give |S11| below −100 dB and
  S31 = −S21 exactly, which checks the match condition c = 1/√(1 + 2·ZL/Z0). In microstrip (εeff 2.97 even, 2.30 odd) the
  outputs come out 164° apart with 0.2 dB amplitude balance and −20.5 dB match. Scaling both sections' length moves the
  phase by under 5°; a section-1 about 5 % longer than section 2 crosses 180° (with ~0.4 dB amplitude imbalance), which
  was not adopted: the plan stays the textbook symmetric pair and the limit is stated.
- **Microstrip directivity of the single-section coupler** at 2.4 GHz on that board: 11 dB at 10 dB coupling, 7.6 dB at
  15 dB, 4.6 dB at 20 dB. The leak to the isolated port stays about −21 to −25 dB while the coupling falls.
- **The interdigitated section is Ou's model, split by finger.** Ou gives a two-conductor pair (Ze,N, Zo,N) assuming each
  conductor's strips are at one potential. Stamped as such, the inner fingers' pins would have nothing on them. Instead
  each conductor-A strip and its mirror strip in conductor B stamp that pair of strips' own share of the modal
  admittances (an outer strip: the adjacent pair's Ye and Yo; an inner one: Ye²/(Ye + Ym) and that plus 2(Yo − Ye)).
  With ideal jumpers the shares add back to Ou's pair to 1e-9 (`WithIdealJumpers_TheLangeIsOusEquivalentPair`); without
  them the circuit is still solvable and couples less, and a real jumper carries its strip's current.
- **A planned passive's DC islands.** MWPD's ω = 0 handling declared every pin one node; a coupler's two strips are not.
  `MicrostripPlanModel` now unions each section's joined ends (a coupled section joins only each strip's two ends) and
  declares a tree of shorts per island.
- **A loop of DC shorts does not solve.** Ideal `Short` jumpers on the interdigitated coupler close a loop with the fingers'
  DC shorts (pin 1 - finger - pin 2 - jumper - J2 - finger - J1 - jumper), and the DC solve fails to converge. Two ideal
  lines in parallel are the same case. A jumper with any resistance (1 mΩ, or a bond wire) solves; S-parameter runs are
  unaffected.
- **Kron order in the balun.** `LocalAdmittanceBlock` eliminates without pivoting, last node first. The balun's open end
  has a near-zero self admittance at F (a quarter-wave null), so it is numbered first among the internal nodes and is
  eliminated after the joining line's ends, when its pivot is no longer that null.
- **Jumper part.** circuitRF's jumpers are wBond (a bond-wire design, the board's real part), AIRBRIDGE (an MMIC crossing,
  four terminals) and Short (ideal). The tests use Short.
- **EM on coupled lines needs more mesh than the Wilkinson's recipe** (`examples/Dividers and Couplers`, cell Coupler,
  10 dB, S = 0.115 mm on 20 mil). Planar with the edge mesh off read |S31| −11.96 dB against the model's −10.49; on,
  −10.72. EMerge Draft read −7.2 dB and Palace Draft −5.8: a 3D Draft mesh does not resolve a gap a fifth of the substrate
  height. Refining converges both towards the model: EMerge −8.0 (Standard) and −9.7 (Standard, 3 adaptive passes,
  where its refinement stops); Palace −8.5 (second order on the Draft mesh, 20 min) and about −9.3 (Draft, 3
  refinement passes, 14 min). The example's setups are the refined ones; the last 1 dB between 3D and the model and
  Planar was not chased.
- **Planar refuses the balun as built.** Its via-current kernel fit is validated to ρ/λ ≤ 0.1 between vias; the two
  ground vias at the ends of the sections are 44.5 mm apart (0.71 λ at 4.8 GHz). `PlanarFillSettings.DirectVerticalKernel`
  would lift it but no setup reaches it. The balun is compared on the 3D solvers only.
- **The interdigitated coupler has no example cell.** Planar cannot model a jumper across a finger (a component port's
  strip would short the finger between) and the 3D view would need its bond wires drawn by hand; its 163 µm fingers also
  need tapered feeds before a calibrated port can sit on them.

## RF passives — corners on the rings: `PlanBend` and the `Corner` of MWPD and MRRC (2026-11-16)

- **MBEND could not sit in a plan.** `MicrostripBendModel` stamps its corner as a two-branch Z block at every frequency,
  and `LocalAdmittanceBlock` held admittances only, so a square corner threw at its first stamp. The block now takes a
  section that stamps in branch form (`LocalAdmittanceBlock`); nothing before allocated a branch, so MTEE's arms and every existing
  plan reduce as they did. MMITER stamps in admittance form unless its series term nearly cancels, so the mitred corner
  needed nothing.
- **A corner's length is its insertion phase, not its image phase.** MBEND's unmitered series L per side,
  220·h·(1 − 1.35·e^(−0.18·u^1.39)) nH, is negative below W/h ≈ 1.44, and a 70.7 Ω arm on the example board (20 mil, εr 3.66) is at
  W/h ≈ 1.1, so its A = 1 − ω²LC exceeds 1 and acos(A) is imaginary although the corner does delay the wave. The plans use
  −arg S21 between two lines of the arm's impedance, which is defined for either part, as a length of that line
  (`PlanBend.LineLength`). A mitred corner there stands for 0.567 mm of arm at 2.4 GHz.
- **Leaving the corners' length in the runs costs 10 to 20 dB at F.** Each arm is then 2 × 0.567 mm (6 % of λg/4) long:
  the mitred divider's |S11| and |S23| at F go from −52 and −36 dB to −30 and −26 dB, and the rat-race's |S11|, |S44|
  and |S23| from about −50 to about −30 dB. The S-parameter tests' limits sit between the two. A square corner stands
  for only 0.18 mm (MBEND's negative series L), so its test cannot tell the two apart by much; the mitred one can.
- **The divider's rectangle keeps the curved ring's height.** With equal arms the lowest rectangle needs no rise: the
  arms run straight across from the input tee's ends, a little over Gap + 2·W0 apart, along most of their λg/4. The plan models
  no coupling between its arms, so that result would overstate a real board's isolation. The arms now rise to the
  half-turn's top from the curved plan of the same specs (5.3 mm here) and run across what is left, 6.0 mm, about
  (π − 2)·R less the corners. MRRC's sides are already λg/4 apart, so it is unchanged.
- **Square corners' reflections added up once the rectangle was tall.** In the flat rectangle an arm's two corners sat
  about 0.9·λg/4 apart and their reflections nearly cancelled (|S11| −42 dB); at the ring's height they are 6 mm apart
  and add, and the square divider's |S11| at F is −29 dB. The mitred corners reflect far less (−52 dB).
- **A corner's pins are not on the 2 nm grid.** MMITER's pin offset at its default chamfer (M = 0.67 here) is 2·M·W − W/2,
  not a multiple of 2 nm, and both corner generators round their pin to the 1 nm database unit. `PlanBend.Arm` rounds the
  same way from the same function, so the next piece starts on the corner's own pin; positions are on 1 nm, lengths stay
  on 2 nm (each run is a width less two arms).
- **The curved plans are bit for bit.** The corners are a branch beside the curve code, which keeps its arithmetic and
  section order; the variants' and the rat-race's fingerprints were taken before the change.

## TRN series review (2026-11-16) — what the review of TRN-1…9 found in src/Core and fixed

- **Time-domain functions.** fft/fft_power/thd took their harmonic count from the 256-point resample, not from the record's
  own samples, so a 2.4 GHz tone sampled every 1 ns reported 16 harmonics from a cubic through samples periods apart; the count
  is the record's now, and a window holding fewer than four samples is refused (expr.tran.fft-resolution). overshoot,
  undershoot and settle treated a record ending a microvolt from its start as a step of a microvolt (1e8 % overshoot); they use
  Edge's own no-step rule (within a tenth of the swing). rise/fall accepted lo = 0 and always returned NaN; refused now.
  undershoot took the deepest dip after the peak, not the first trough the docs promise. tmin/tmax refuse a window outside the
  record as avg/rms do.
- **`Stop=10 ns`** — a unit apart from its number — read as 10 s on a tran line (the bare unit passed the directive check and
  the parser skipped it); it is glued to the number before it.
- **V_Expr reading a variable that reads `time`** played the variable's steady-state value (resolved once, before the run):
  refused, naming the variable.
- **SPICE reader:** a stimulus without parentheses (`PWL 0 0 1n 1 AC 1`) swallowed the rest of the line; it takes the numbers
  that follow and stops at the first word that is not one.
- **PULSE corner:** with Fall = 0 and Rise + Width = Period, the period's end read V1 instead of its left value V2.
- **Deck writer:** `.save`/`.ic` named an alias (a VProbe's) as a deck node no element connects to, so a VProbe under ngspice
  failed the run and an IC through an alias was lost; both go through the net's own name now, nets inside a placed .subckt are
  not saved, an unknown IC net is refused. A delayed tone is a behavioural source: the dialect's SIN holds VO + VA·sin(PHASE)
  before its delay (measured on ngspice 47), where circuitRF's tone is zero. Model card names are made unique without regard to
  case; a nested Port/Term writes no resistor (the native run loads none); a Vdc stated as V= is not written as 0 V.
- **Left as found, for a decision:** a placed .subckt's overrides are evaluated against globals only; MOS level 3 with Tox
  unstated may differ in gate charge (unverified against the dialect); a passive whose value has a `time` comparison is now
  refused on import where it used to be read in steady state (the reader's comment says this is deliberate).

## PCH review (2026-11-16) — the Propagation Channel component, steerDelay

- **`steerDelay` pointed the beam at −θ0.** steer's phase is −360·f0·path/c and a weight is e^(+jφ); a delay weighs e^(−j2πfτ),
  so the delay that matches it is +path/c. It was −path/c in `Evaluator.Array` and in the elaborator's closed form. Gate
  `PhasedArrayFeedTests.SteerDelay_PointsTheBeamWhereSteerDoes`.
- **A channel's registry numbers ignored the registry's unit.** `Elevation=30 deg` went through the ordinary unit scale and
  arrived as 0.52°; `d0=1 m` as 1 mm. A registry `deg` parameter is now read as the orientations are (EvalPhase), a registry
  `m`/`km` length typed in `m` is the metre-is-milli refusal, and a length or frequency typed in its own unit is brought back to
  the registry's km or GHz.
- **`PathLoss=Satellite`** passed `Find` and then failed every case-sensitive "satellite" test: the model takes the registry's
  own spelling now. A pin end with a pattern no longer reads its record at DC (it warned on every DC/HB run and stamped the RF
  S11 as the DC termination), and the nearest-record warning is said once per record frequency, not per swept point.
- **`outage_over` dropped NaN drops from both counts**, so a metric that reads NaN when the receiver loses the signal (exactly
  the outage) under-counted it. The fraction is still over the values present, but the interval takes each NaN both ways (no
  outage for `lo`, an outage for `hi`, over every drop) and the evaluation's note says how many. Gate
  `PropagationChannelDropTests.OutageOver_ANaNDrop_WidensTheInterval_AndIsSaid`.
- **Left as found:** a gain end with no stated polarization projects a fixed Cartesian vector on each ray, so off the line of
  sight it is dipole-like; SIR sums interferers' powers where HB sums their fields.

## Deck writer: placed-subcircuit overrides in their own scope, and the level-3 oxide (2026-11-16)

**Placed `.subckt` overrides.** These were evaluated against the globals alone, so `w=W` inside a cell whose parameter W
is 5 took a global W of 1, silently. The override was also scaled by its unit after evaluation, which scaled a variable
that carries its own unit a second time.
- The writer's hierarchy walk now builds the elaborator's scope chain: globals, then each cell's parameter defaults and
  variables in its own scope, then each instance's overrides evaluated in the parent's.
- A placed override is evaluated in that scope, with its site unit applied by the evaluator's own rule.
- An intermediate override that cannot be read there (a frequency-dependent one) fails whatever reads it, rather than
  falling through to a name further up.
- Gate: `SpiceDeckWriterTests.APlacedSubcircuitsOverride_ReadsTheCellsParameter_NotTheGlobal`.

**MOS level 3 and its oxide.** Measured on ngspice 47, a level-3 card with no TOX takes 100 nm. That gives two differences
from circuitRF's card, which states no Tox and so has Cox = 0:
- a Meyer gate charge, 1.446e-5 A at 1 MHz into a 100 µm × 100 µm gate in saturation, about 2.3 pF;
- with KP unstated, a KP of 2.07e-5 derived from UO·Cox, so the drain current is 3.6 % high.

Level 1 has neither effect. The fix:
- The card always states `KP` and states `TOX=1e6`. The gate charge is then 1.4e-16 A at 1 MHz (1e-13 of it), and the
  drain current does not move.
- `ETA`, `VMAX` and `DELTA` are not written, since circuitRF ignores them without an oxide and they act through Cox in
  the dialect too.
- Gate: `SpiceDeckWriterTests.AMos3Card_StatesKpAndAThickOxide`.

## File references the extractor did not rebase; a switch's dependent source; plan fingerprints across platforms (2026-11-16)

- **`FileReferences` missed two families.** A waveform source's `File=` (V_PWL/I_PWL, TRN-2) and a propagation channel's
  `File`, `TxPattern`, `RxPattern`, `Terrain` and `Codebook` (PCH) are resolved by the elaborator like every other path,
  but the predicate the extractor rebases with did not know them, so a relative file in a sub-cell would resolve against
  the wrong folder. Both are listed now; `OwningRootPathTests` is the gate (it reports only the FIRST unlisted site per
  run, so list every site at once).
- **`VSwitchModel` is `ActiveExact`.** Linearised, the branch current depends on the control pair (entry (0, 1),
  `(dg/dv_c)·v_sw`), a dependent source the stability probe's passive reference must zero; it inherited `Passive`. Its
  `ControlledConductances` is `[(0, 1)]`; the switch's own `g` stays. Recorded in docs/design/stability-wsprobe.md §11.
- **Plan fingerprints are to twelve digits, not to the bit.** One Wilkinson variant's SHA of raw doubles differed on macOS
  alone (Linux matched): a platform maths library's last bit. `WilkinsonPlanTests.Fingerprint` now rounds each double
  through .NET's own `G12` formatting, which is identical everywhere; the seven Wilkinson and three rat-race fingerprints
  were recomputed.
- **Net-count stand-ins for the transient sources.** `V_Exp`/`I_Exp` need `Tau1`, `V_PWL`/`I_PWL` a point and
  `V_Expr`/`I_Expr` an expression before a model can be built to count its nets (`InstanceNetContract.MinimalParameters`).

## The envelope directive ignored `enabled=false` (2026-11-18, designer round 38)

- `TryParseEnvDirective` built its `EnvelopeAnalysis` without `ParseEnabledToken`, the one directive parser that did
  not read it. A card switched off in the schematic was written `enabled=false`, read back enabled, planned, run, and
  warned. Gate: `NetlistContractTests.EveryDeclaredTypeTokenReadsEnabledFalse`, over every type the schema declares,
  so the next parser that forgets fails there.

## `cdf()` over several axes (discussion 75, 2026-11-19)

`cdf(x)` took one axis only, so the Indoor IoT Link example's `Prx_cdf = cdf(Prx_dBm)` failed as soon as a distance sweep was
wrapped around its drop sweep. Each slice sorts to different values, so the single-axis form (the sorted values AS the axis)
cannot hold a family; over several axes it is now one empirical CDF per point of the other axes, along the last axis (the
innermost sweep, where the trials sit) or the one named by `cdf(x, "axis")`, every curve evaluated on one shared `value` axis:
every value present, or 1,024 evenly spaced points when there are more. A plot draws it as a family with value along x; a curve
whose trials were all refused is NaN. Gate: `StatisticsFunctionTests.Cdf_OverTwoAxes_IsOneCurvePerDistance_OnASharedValueAxis`.

## LC Filter Designer — high-order ladders and compact elliptic tanks (2026-11-18)

- **Butterworth / Chebyshev have no order ceiling in the ladder path.** `FilterPrototype.Create`
  overflows its spectral factorisation around order 10; the ladder never needed that polynomial.
  `FilterLadder.ClosedFormG` / `ButterworthG` / `ChebyshevG` feed `BuildFromG` directly, so N=80 is a
  routine result. The ideal transfer plot can still refuse at high N — the Designer keeps the ladder
  and plots it alone (`LcFilterDesignerViewModel.Design`).
- **Bessel / Gaussian Cauer leftover degree.** After `a − g·s·b` the algebraic degree drops by two,
  but a ~1e−9 leading residual kept `MatchPoly.Trim` from dropping it, so the next step saw equal
  degrees and aborted around order 8. `ExtractCore` now forces the expected remainder length;
  Bessel reaches 9 and Gaussian 10. Past that, `BuildBessel` / `BuildGaussian` themselves lose the
  Feldtkeller `F` degree in double — a Create problem, not the continued fraction.
- **Elliptic order 9 at 0.1/40 dB now builds** via an exhaustive Cauer search fallback when the
  first AllPositive finish fails Zin (that first finish was a short wrong ladder). InvCheby and
  elliptic ≤ 7 stay on the fast first-success path. Order 11+ at tight ripple still fails in double.
- **Bandpass elliptic series arms drew as two series-LC legs in a tall box.** Side-by-side L and C
  on one elevated rail wired them in series. `PlaceBridged` now stacks a true L∥C rectangle (both at
  mid-X, two rails). `PlaceParallelTank` is C on the spine with L on one short rail above. Elevated
  labels sit beside the glyph so stacked rails do not cover each other.

## LC Filter Designer — elliptic ladder rebuilt from roots, any order, types b and c (2026-11-21)

Reported: elliptic ladders failed above about order 9, were slow, and even orders were refused.
Brief: `docs/briefs/brief-filter-designer-elliptic-ladder.md`.

- **The old synthesis could return a ladder several percent wrong.** It divided expanded
  coefficient polynomials in double with a 1e-3 remainder tolerance, accepted residues with a 1e-4
  imaginary part, and accepted any ladder within `3e-3 × order` of the prototype's input impedance,
  ranked by an ad-hoc score; an exhaustive search over removal orders (exponential in the zero count)
  ran on every edit. Tightening those tolerances was tried and reverted (`87995bd0e`). Replaced, not
  tuned: `FilterLadder.Zeros.cs`.
- **Prototype as roots.** `FilterRoots` holds zeros/poles; elliptic poles are closed form
  (complex-argument Jacobi `cd`, `v0` via Carlson's `R_F`) and polished by Newton on the
  characteristic equation as products, then again in double-double. The closed form matched the old
  spectral factorisation on every existing equiripple test unchanged. `k'` must come from the
  complementary nome when `k` is near 1; `√(1−k²)` lost up to 7 digits at order 21.
- **Zero shifting by point evaluation.** At a transmission zero the doubly-terminated input
  function is purely reactive, so the partial element is `Im f(jω)/ω` and the next residue is
  `1/f'(jω)` — no polynomial division anywhere. In double this reproduced the reference to ~1e-10 up
  to order ~13 and drifted to ~1e-8 at order 18 with 80 dB floors; the same code in double-double is
  exact to 1.1e-10 relative on all 654 reference ladders and verifies at order 31.
- **The verification itself has to be double-double.** Deep in the stopband S21 is a cancellation
  of chain entries of order 1/|S21|; a double ABCD chain contributed ~1e-8 of its own error at 80 dB
  and failed correct ladders.
- **Zero order.** Lowest zero in the centre section, the rest alternating outward, realises every
  elliptic in the table except a few very narrow transitions (`n=7..11` at 0.01/20 dB, `n=16` c at
  0.01/40 dB), where no order of the zeros gives positive elements — the reference agrees; those
  are refused by name. Inverse Chebyshev with a shallow floor for its order has the same property.
- **Even order: types b and c.** A Möbius map in `Ω²` (pass edge fixed, highest zero to infinity,
  and for c the lowest reflection zero to DC). b's load ratio is `4r/(1+r)² = 1/(1+ε²)`. Minimum
  order for b/c is checked against the mapped stop edge, which sits above type a's.
- **Cost.** One pass per order of zeros instead of a search: order 15 ~5.5 ms, order 31 ~16 ms
  uncached (Release); the normalised ladder is cached per specification, so changing form,
  frequency or impedance costs ~0.05 ms.
- **A tank at its own resonance is a NaN in an ABCD chain**; verification samples either side of
  each zero.

## The held thermal pin: a driving-point solve, at the device's own temperature (2026-12-03)

`ExternalThermalPaths.HeldByDevice` asked whether a device's own network holds its thermal pin by summing the Jacobian over
thermal nodes grouped into nets joined by thermal-to-thermal entries (issue 67). That misses a join the model cannot collapse:
a conditional `potential(t,ti) <+ 0` becomes an implicit-equation unknown, which is not a thermal node, so the pin and `ti`
were two networks, the pin read as unreferenced and was held, and a rise-type pin ran the ambient hot. It is now a
driving-point solve over every internal unknown (external electrical terminals dropped, 1e-12 on the diagonal, 1 W at the
pin's net, held conductance 1/x), which reads the collapsed, coupled and implicit joins alike; its two callers
(`Elaborator.SelfReferencedThermalNodes`, `NonlinearDcEngine.DeviceThermalConductance`) change with it. The hold itself,
`PinUnreferencedThermalNodes` and the DC engine's retry, is now the owning device's `Temperature.ResolveDeviceC` rather than
the run's ambient, so an instance's own `Temp=` is honoured and HB's electrothermal loop moves the hold with the device.
Gates: `VerilogAThermalTests.UnwiredPinBehindAnUncollapsibleJoin_IsNotHeld`,
`ThermalNodeRobustnessTests.AnUnconnectedThermalTerminal_IsHeldAtItsOwnDevicesTemperature`.

**An Rth above `Temperature.ImplausibleThermalResistanceCPerW` (1e4 °C/W) is still read as no path**, so a small device
whose own Rth is above it, unwired, is held with a warning and loses its self-heating. Raising the limit is one constant.

## A defined cell named like a built-in was simulated as the built-in (brief-pk-8, 2026-12-05)

A workspace cell named `Amp` was elaborated as the built-in behavioural amplifier of that name: its DC run drew a gate
current equal and opposite to the drain current, through a part that was not in the drawing. The elaborator asked
`ComponentModelFactory.IsPrimitive` before `FindCell` at every place an instance's reference is resolved, so a
definition never got a look-in when its name was also a type name. `Elaborator.IsPrimitiveHere` now answers primitive
only when no cell of that name is defined in scope. Used at all four sites (three in `Elaborator.cs`, one in
`Elaborator.PhasedArray.cs`). The names at risk include `Amp`, `Balun`, `Coupler` and `Delay`. The Dividers and
Couplers example's cells of the last three names are only ever reached through their EM results, so no shipped result
moved. Gate: `CellNamedLikeAPrimitiveTests.ADefinedCell_WinsOverTheBuiltInOfItsName`.

**That alone made the cell win over a built-in placed beside it.** A netlist instance line names only a type, so with a
cell called `R` defined, a resistor placed on the same sheet was simulated as the cell. A cell may share a component's
name, and each placement must simulate as what was placed, so the schematic extraction now defines such a cell under
the next free name (`R_2`), as it already did for two cells of one name (`NetExtractor.CellScope.NamesABuiltIn`). A
type is matched as spelled, since cells are found by exact name and the elaborator takes a defined `amp` over the
built-in `Amp`; the words the reader rewrites (`V`, `SDD`, `Z_Port`, `Tuner`) and the elaborator takes before any lookup
(`Pin`, `VProbe`, `ExtDevice`) are matched in any case. A hand-written netlist that defines a cell under a type's name
still means the cell. Gate: `NetExtractorHierarchyTests.ACellNamedLikeABuiltIn_AndTheBuiltIn_EachSimulateAsPlaced`.

## A junction's exponential turned into its tangent inside a wide-bandgap device's working range (brief PK-6, 2026-12-05)

Every junction's saturation-current exponential (`JunctionMath.Exponential`, which `DiodeModel` and `BjtModel` now
share instead of their own copies) was continued by its tangent above a fixed argument of 40. That argument is a fixed
CURRENT only for one Is: a GaAs PN junction fits Is near 1e-22 A with N near 1.15, which reaches an argument of 40 at
about 20 µA, so its forward I–V above that was a straight line and the fit of a measured one could not follow the data
(it fitted Is = 0). The switch is now where the current reaches `JunctionMath.LimitCurrent` (1 kA), and never below an
argument of 40 (nor above 600): a junction of Is above about 4e-15 A is continued exactly where it always was, so no
silicon card moved. Value and slope stay continuous at the new point. The breakdown exponential keeps its fixed
argument limit — its Ibv is a current at a voltage, not a saturation current. Gate:
`DiodeModelTests.T20_AWideBandgapJunction_FollowsItsExponential_UntilTheLimitCurrent`; `Core.Tests` whole and the
Engine diode, BJT, HBT, mixer and detector tests are unchanged.

## The tangent law continued a negative gm without end (review 7)

A family model's fitted Id had a gm just below zero at the top of each gate sweep, where the measured gm only falls
toward zero but stays positive. `GuidedExtrapolation` under `ExtrapolationMode.Tangent` continues a current by its value
and gradient at the nearest domain point, so the drain current fell linearly beyond the data and reversed. A DC solve
then found a second operating point at forward gate bias, the internal source and drain driven far apart while both
terminals sat at 0 V. Nearly every other DC point still agreed, which is what made it look like a bad fit rather than a
bad continuation.

The constructor now takes a transconductance lane (`vgs`), passed by `ComposedCoreProgram` for `Id` and `IdRF` only, and
under Tangent the continuation reads max(gm, 0). Its gradient stays the exact derivative: with g~ the floored gradient,
D g~ + P D ((g - g~) + H w - w_v H e_v), one extra Hessian-along-a-direction call when the floor is active. Global and
Local are unchanged bit for bit, as is every model whose edge gm is positive. Gates: `GuidedExtrapolationTests`
(`TheTangentLaw_NeverContinuesADrainCurrentWithANegativeGm`, and the exact-Jacobian theory over the floored region on a
table whose gm turns negative inside the top edge).

**Extended to gds the same day.** With gm floored, the same family model still put a few forward-gate DC points on a
spurious solution, now in reverse operation: its fitted gds was negative at the vds = 0 edge, so below it the channel
delivered current (a negative resistance). `GuidedExtrapolation` now takes monotone lanes, `vgs` and `vds` for `Id` and
`IdRF`, each floored at zero under Tangent; the gradient carries one Hessian-along-a-direction term per floored lane.
A self-heated drain current falling with vds at the top-vds edge now continues flat there too, rather than falling
until it reverses. Gates: `GuidedExtrapolationTests` (`…WithANegativeGds`, and the exact-Jacobian theory on a table
that falls with vds toward its top-vds edge). On the family model it cured the remaining spurious points.
With both floors, every installed kit model's measured power sweeps moved by at most 0.01 dB and 0.01 pp when the
reports were regenerated; only HB convergence counts at the loadpull disc's edge moved, by a load or two.

## A worker-evaluated run used a quarter of one core (brief WSP R-wsp-1, 2026-12-08)

A model report over a family of sizes, on a part whose core a device worker evaluates, ran with the host at about a
quarter of one core and the worker nearly idle. Two causes. Every bench the run solves in parallel asked the registry for the same
provider, and a provider is one process on one channel behind a lock, so the benches queued on it. And a parametric
sweep elaborates its circuit again at every point, so a DC set created and destroyed one instance per point, each
costing several hundred evaluations' worth of library set-up.

A worker that says `"statelessInstances": true` in its describe reply now gets both fixed. `DeviceWorkerProvider`
keeps a released instance for the next create with the same type and parameters (the key includes the temperature and
connected-terminal fields, which ride as parameters), and `DeviceWorkerPool` runs the worker as several processes, each
create going to the process with the fewest live instances. Two limits came from running it. The worker holds 64
instances, and keeping 64 per parameter set ran it out of handles across a family of sizes, so a process keeps 16 in all, least
recently released destroyed first, and a create refused for want of a handle frees the kept ones and is retried once.
And the registry resolved a name once per asking thread at the same moment, starting nearly twice as many workers as
the pool allows.
`ExternalDeviceRegistry.Find` now resolves one name at a time.

The same report now runs about ten times faster, with the same numbers. A worker that does not say it is stateless behaves exactly as
before: one process, every create sent, every release destroyed. `ComponentModelFactory` sends the temperature key to a
pool as it does to a single provider. Gate: `WorkerInstanceReuseTests`.

## An Amp's table file is rebased like every other file parameter (2026-12-09)

`Model=Table` gave the Amp a `File` that `ResolveParameters` resolves against the run's base directory, but
`FileReferences` did not list it. The extractor rebases only the parameters that list names, so an Amp placed in a sub-cell
living in another folder kept its relative table path, and the path was then resolved against the wrong directory. Found
by `OwningRootPathTests`' source scan, which fails on any `ResolveFileReference` call whose parameter the predicate does not
name. `Amp.File` is now a `Path`. The elaborator strips its quotes, so the quoted path a rebase writes reads back unchanged.

## A compiled model's noise never reached the noise analysis, and a cell had no noise switch (2026-12-11)

**The C-entry worker dropped every noise output.** A library of that kind declares noise outputs beside its
currents and charges, and ties each to two terminals with a separate noise-source declaration. The worker skipped
both, so every part built on such a library was noiseless in the S-parameter and harmonic-balance noise analyses.
Only the resistors around the core were noisy, and an NF from such a part read optimistic with nothing to say so
(the noiseless-parts warning only names a part that declares no sources at all; the part's resistors kept it off
that list). The worker now serves them (`tools/senior-worker/README.md`, Noise). Two findings shape it:

- **The density is written by the evaluation, into the result block.** Not into the current vector and not into
  any other field of the state: probing every field with sentinels found nothing until the result rows were read.
  The value already includes `4kT` at the temperature the model was given, so the host passes it on unscaled.
- **Libraries commonly gate their noise behind a parameter that defaults to off.** With it off the densities are
  all zero, which looks like a model with no noise rather than a switch left off. The map's default has to turn
  it on; the part's user switches noise with `Noise=yes|no`, not with that parameter.

**`Noise=no` on a cell instance now quiets every element the cell elaborates to**, nested cells included, using
the same depth counter the ComposedFET path already used. Before this, the switch was taken on primitives and on a
ComposedFET only, so a device delivered as a cell (a kit's native part) could not be switched off by the key every
other part takes, and the GUI drew no Noise box on it. A cell that declares a parameter or variable named `Noise`
keeps it as its own: the override binds that parameter and the switch is not taken. The parameter editor now
draws the Noise box on any cell instance (`ParameterEditorViewModel.HasNoiseRow`).

**A stand-in for an ideal element must be noiseless.** A native part rebuilds the network around a compiled core
from circuitRF parts, and one element of the foundry tool's network, an ideal delay, is built here as a 1 Ω input
resistor driving a delayed controlled source. That resistor's thermal noise sits on the device's own current path
and dominated everything else: NFmin rose several-fold across the band and Rn by more than an order of magnitude.
Any resistor that exists only to emulate an ideal element carries `Noise=no`. Gates:
`DeviceNoiseTests.CellInstance_NoiseNo_QuietsEveryElementItElaboratesTo`,
`DeviceNoiseTests.CellDeclaringNoise_KeepsItAsItsParameter`, `PartNoiseSwitchTests.ACellInstance_HasTheBox`,
`verify-centry.py`'s noise checks.

## White noise sources, and how a series noise voltage reaches a current-only noise analysis (2026-12-11)

`Inoise` (a current in parallel, an open circuit to the signal) and `Vnoise` (a voltage in series, a short to the
signal) exist so a model can state a noise its elements do not carry, and so a netlist written for a simulator
that has such elements can be rebuilt here. Both take an rms density (A/√Hz, V/√Hz) and declare one source through
`ComponentModel.NoiseSources`, so the S-parameter and harmonic-balance noise analyses read them exactly as they
read a device's.

Every noise source in those analyses is a current between two nodes, mapped onto node rows only; a series voltage
needs a branch row they never look at. `Vnoise` is therefore a 1 S gyrator whose second port runs from an internal
node (`__vnoise_{path}_int`, minted by the elaborator) to ground and carries only a noise current of density V². A
gyrator port driven by nothing but a current source holds the other port at `−i/g` with zero impedance, which is an
ideal series voltage source, with no branch unknown and no special case in either analysis. The internal node's
diagonal is zero, as an ideal source's branch row is. Gates: `NoiseSourcePartsTests` (each gives the closed-form
F = 2 on a matched thru; `Vnoise` leaves S21 = 1 exactly).

## A passive compiled model was noiseless, and the worker's map read keys across models (2026-12-11)

**A model with no noise outputs.** A switch core commonly declares no noise, so a part built on one was noiseless
whether it was on or off. The worker now serves thermal noise from the map (`"thermalNoise"`,
`tools/senior-worker/README.md`, Thermal noise): 4kT times each pair's weight in the symmetric part of the core's
own G at the bias. Three findings shaped it:

- **Pairing by reciprocity misses conductance.** Serving only pairs whose two entries are both negative (a
  resistor's signature) left out a channel that a core senses on one pair of terminals and injects on another,
  separated by milliohms: its entries are one-sided. The symmetric part over every coupled pair is the
  thermal noise of a passive core; its few negative weights are small, and clamping them to zero is invisible in NF.
- **A conductance routed through the network around the core is not in G.** Where a core drives its channel
  from a current it senses through a delay stand-in (a 1 Ω resistor and a delayed controlled source), G carries
  only the sense and the drive, and the channel appears once that loop is closed. Without the closure an on-state
  switch reads well below its passive-network NF; with it, simulated NF equals 10·log10(1/G_A) on and off when the
  delay is set to zero. With the delay in place the two drift apart at high frequency, because the noise is taken
  at zero frequency while the delay changes the loss.
- **A heat port is not a pair.** Its rows carry power sensitivities, and including them made the noise
  covariance indefinite (NaN NF). `"thermalSkip"` leaves them out.
- **The added noise can be turned off per instance.** A simulator that gives the model only the noise it
  declares shows such a switch noiseless apart from its network, with an NF well below its insertion loss, so a
  user comparing the two would see an advantage that is not physical. The noise stays on by default, and the
  worker declares one extra instance parameter, `thermalNoise` (0 serves zero), so a part can expose the other
  simulator's result on purpose. It is declared only for a model the map gave thermal sources, because the host
  refuses any parameter `describe` does not list.

**`json_object` returned a length that ran to the end of the enclosing text**, so a search inside one model's map
section found a key from a later model's section whenever the first lacked it. Any key one model sets and another
does not (`temperature`, `celsius`, `defaults`, `arguments`) could leak forward. It now returns the object's own
extent. Gate: `verify-centry.py`'s thermal checks, whose map sets different thermal keys per model.

## Filter extraction: the spec checks judged the board's loss as mistuning (2026-12-13)

**`FilterExtraction.Extract` read the centre, bandwidth, ripple and return loss off the lossy samples** and held them to
the lossless spec within 2 %. On a real board (Qu ≈ 111 on the shipped 20 mil stack) the passband sags toward its edges,
so a filter tuned exactly to its synthesis failed all four; the Filter Designer's own ideal-at-Qu curve would have too.
The Designer opened on 9 of 11 checks failing, and no realiser on no spec surveyed passed. The four now come from the
extracted matrix run with no loss (`CouplingMatrix.Response` at Qu = ∞); the loss stays reported as the insertion loss
and Qu, with no verdict. Gate: `FilterExtractionTests.AnIdealChebyshev_ShowsItsSpec(111)`.

**Do not take the loss out by evaluating the fit at s = −δ + jω.** It is the same response for an ideal filter (the gate
above passes either way), but off the axis it amplifies the rational fit's error on a real one: a polished hairpin whose
every matrix entry and return loss passed read 1 dB of ripple and a 17 MHz band that way. The matrix is consistent with the
matrix checks by construction.

**What the same survey found, and what became of it (2026-12-13):**
- **Shorted stubs and arrays ignored their grounding vias.** A shorted end is a VIAGND on the bench and on Place, a short
  through ~0.5 nH on 1.6 mm, which a line reaches atan(ωL·Y) further on: the combline on FR-4 landed at 2.1 GHz for 2.4.
  The combline's and interdigital's strips are now drawn that much shorter (`CoupledArraySynthesis.ViaLength`), and a
  shorted ladder stub likewise (`LadderSynthesis.ViaAngle`). Tests that ground those pins on node 0 no longer describe the
  part, so `CoupledArraySynthesisTests` and `LadderRealiserTests` ground them through a VIAGND too.
- **The ladder realisations had no via sites at all**, so a shorted stub floated on the bench and on Place; they carry the
  plan's sites now.
- **Shorted-stub lengths ran from junction centres**, while MTEE/MCROSS draw a stub from its through line's edge and a line
  between stub edges: on FR-4 a 12 mm wide stub on a 4.8 mm line landed 20 % low. Drawn to those planes now
  (`JunctionPlanes`); a stub as wide as it is long is refused, as no junction model describes it.
- **Polish and the fab check never read a ladder's dimensions**: their patterns wanted `W=1.2,` where `LadderPlan.Format`
  writes `W=1.2mm,`. Every MLAD went untuned and unchecked.
- **The lumped ladder's reach was a reactance window, Z0/10 to 5·Z0**, which refused a 3 pF capacitor at 180 MHz and every
  5-pole elliptic. It is now what limits a chip part: under 1 nH or 0.3 pF its pads rival it, and above half its
  self-resonance (0.15 pF across an inductor, 0.5 nH in a capacitor) it is no longer its value. At 2.4 GHz the pads and
  vias of a 1 nH part still detune a third-of-an-octave filter beyond what its values can absorb; at VHF it passes.
- **The ripple check was four times stricter than return loss**: 2 % on 0.1 dB is 0.002 dB, while 2 % on 16.43 dB is
  0.33 dB. It now passes the ripple whose return loss is 98 % of the spec's (0.108 dB for 0.1 dB).
- **An unbounded tuner makes unbuildable filters.** The first Polish for every family found an interdigital with 22 µm gaps,
  asymmetric strips and a 0.1 mm strip; it is bounded around the synthesis and floored at the board's rules (`FilterPolish`).

**Still open:** the interdigital on 1.6 mm FR-4 lands far from its band (17.8 dB loss at 2.4 GHz, 8 % wide) and Polish does
not recover it in 20 s; on 20 mil RO4350B its terminating lines need a 0.1 mm gap. The stepped-impedance hairpin refuses on
both shipped boards. Neither has a Designer example (`FilterExamples`).

**With no technology the Designer had nothing that could build the default.** Every microstrip realiser refused for want of a
substrate, leaving the lumped LC ladder, whose MLAD body then ran on the part's built-in default board anyway (εr 4.4,
1.6 mm) and whose pads swamp a 4 % ladder's 0.048 pF series capacitor: 11 of 11 checks failed, with the same six ideal
parts wired directly giving a perfect response. The Designer now designs on that same default board when there is no
technology (`FilterDesignerViewModel.NoTechnologyBoard`), which is what `MicrostripSubstrateInjection` leaves a placed part
on, so the placed part simulates as designed.


## Package: a flange left unwired

**A cutout package's flange is easily left unwired in a schematic**, because the board has no land for it and the carrier beneath grounds
it. Every lead's capacitance is to that pin, so with nothing on it the capacitance returns nowhere and the leads couple to each other through
it instead. The run went on with no message: a two-device harmonic-balance run through CER-780S-4-2 leads moved by about 1 % at the
fundamental, and more where the leads carry larger capacitance. Elaboration now warns when a Package's pad or flange touches nothing outside
or inside (`Elaborator.WarnPackagePadsUnconnected`), and says to ground it. With it grounded, the same run matches the leads drawn as
discrete L and C to 0.05 %.


## Trace temperature (brief DOH-9)

**MCURVE was open at DC.** It wrapped an MLIN but declared no shorted terminals, so the DC engine kept only the real part
of the line's clamped near-DC stamp, which is not a short: a current fed through a curve met an open circuit with no
message. It now declares its two pins shorted at DC (`IDcShortedTerminals`), as MLIN does, and is an `IUniformLine`
through its inner MLIN, so envelope, transient and the SPICE writer now step it as the line it is modelled as instead
of as an opaque frequency-domain block.

**`Microstrip/TraceTemperature` is the one trace thermal model**, reached by MLIN/MCURVE/MTAPER (`Kth`, `TempBase`) and
by the plugin host call `temperature`. Heat leaves only through the board: the thermal conductance per length is the
line's capacitance per length with εr taken to infinity (the electrostatic analogue, top face insulated), scaled by
k/(ε0 εr). DC loss is the copper's at temperature; RF loss is the strip's share of the line's conductor loss (the
incremental inductance on the strip surfaces only, the ground plane's share is not under the trace), never below DC; half
the dielectric loss is counted. The fixed point T = Tb + q'(T)/G'th is iterated from Tb, so it lands on the lowest root;
past the copper resistivity table it is runaway (NaN). Axial conduction and air are left out, so it errs hot near a
cooler pad. MLIN's pin current at DC is recomputed with the same sinh clamp its stamp uses (`TLineModel.UniformLinePinCurrent`),
otherwise the recomputed DC current disagrees with what HB's k = 0 solve carries.

**`Kth` comes from the technology, and is not declared on the part.** `SubstrateResolver.ResolveElectrical` puts the
dielectrics between the two conductors in series by thickness (k = H/Σ hᵢ/kᵢ, each material's k at 25 °C) and the
schematic's substrate injection writes it as `Kth`, as it writes `Roughness`, only when every one of those dielectrics names
a material that states a conductivity; an instance's own `Kth` wins. A declared default would be written into every
existing netlist. No technology circuitRF ships names a dielectric material with a conductivity (their dielectric layers
state εr inline, and the one that names a material names one without k), so no shipped example reports `TraceTemp`.

**MCLIN, MCLINN, MKLOPF and MRADIAL are heated too.** A coupled line is `ICoupledTraceHeated`: each strip is a trace,
its current along z from the part's own admittance blocks over the near and far segments, and each strip's rise adds its
neighbours' heat through the line-source image resistance ln(√(d²+4h²)/d)/(πk), capped by the strips' own. The strips
are solved together by fixed point and the hottest is reported. MKLOPF's trace is its section table; MRADIAL's is its
sector stepped as chords, from its RF current only (a stub carries no DC). MCLINN's stamp now goes through the same
admittance blocks its pin currents are read from.

## Package lead coupling and 3D corrections (DOH-8, 2026-12-18)

Two leads of a power package are 0.8 to 2.6 mm long at 8.89 mm pitch. A 2D coupled-line estimate of their mutual inductance read
3.4× (ceramic) and 12× (molded) the 3D value: per unit length it is right, but leads this short couple as loops, and a loop's mutual
falls off far faster with spacing. The mutual is now that of the two lead-and-image loops (`PackageTypes.ImageMutual`, the bar
mutual at the pitch less the bar mutual at the image distance); the capacitance between them stays the coupled-line estimate. Both
still read about half the 3D, which the stored factors (`PackageCorrections`) take up. The self values read low too: the molded
TO-248 lead's L by 49 %, not the 20 to 25 % once quoted. A blanket `M` override was left out on purpose: lower-case `m` is the
device multiplier, and a mistyped case would silently multiply the package.

## BONDPAD's model (2026-12-18)

`BondPadModel` is two open MLIN stubs of `L/2` from the centre, each ended by `MicrostripOpenEnd`'s capacitance, in
parallel to ground. The comparison test against MLIN stubs lengthened by the open end's Δl runs on a LOSSLESS substrate:
the end capacitance is lossless by construction and a Δl of line is not, so on a lossy one the two differ by ~1e-3 in
S11 for that reason alone.

## The microstrip line on thick, narrow metal (2026-12-19)

Two errors in the shared static line and loss, both largest where W/h is small, so on thin-substrate lines more than on boards:

- **Thickness.** `HammerstadJensen.Compute` took the air line's impedance at u₁ and the permittivity at u_r, which multiplies
  the side walls' air capacitance by the substrate's permittivity: thicker metal RAISED εeff. The published form is
  Z₀ = Z₀₁(u_r)/√ε(u_r), εeff = ε(u_r)·[Z₀₁(u₁)/Z₀₁(u_r)]². Against the boundary-element solve at W/h = 0.1, t/W = 0.22 the
  εeff difference went from 4.7 % to 0.02 %, and on the microstrip branch of CPWG from 3.6 % to 1.7 % at worst.
- **Conductor loss.** `MicrostripLoss.ConductorLossNpPerM` was the wide-strip limit Rs/(Z₀·W) under the name of Wheeler's rule:
  3.5 times too high for a 12 µm strip, 3 µm thick, on 100 µm. `CausalLoss` turns conductor loss into phase, so εeff at 11 GHz
  was another 10 % high. It now takes h and t and goes through `PlanarLineLoss`, as CPWG and SLIN do; its floor at DC is the
  sheet resistance, which MTAPER and MKLOPF now subtract as MLIN did.

Every part synthesizing a width from Z₀ (the plans, MKLOPF) draws slightly different copper; fingerprints and the PCell golden
file were re-recorded. The internal reactance still goes into γ alone, not Z₀ (below 3 % on the narrowest strips tried).
`TransientRealization.LineTolerance` is 1.5e-3: 25 mm of 0.8 mm FR-4 costs 1.1e-3 at 20 GHz from holding one Zc, whatever its value.

## MCROSS: the negative inductance joins the two lines' midpoints (2026-12-19)

The cross had `L3` in series with arm 4 alone. A cross of four equal widths was then not symmetric, and opposite arms
differed. Each line has its own midpoint and `L3` sits between the two. Gate: `MicrostripJunctionModelTests`.

## Trace temperature no longer follows the line's electrical thickness terms (2026-12-19)

`TraceTemperature.ThermalConductancePerM` took the board's conductance from √εeff/Z0 of a line at a very high permittivity.
When the thickness correction was put right, εeff came to carry the side walls' share through air, where no heat leaves in
this model, and the rise grew by 5 %. It now takes the board-only capacitance, ε(uR)/Z01(uR). For the fixed-heat line the 3D
thermal solver was run on, the model reads 5 % hotter than the solver's peak (2 % before).

## Z_Port takes Noise=no (2026-12-19)

The elaborator honours `Noise=` on every part, but the `Z_Port` line has its own parser, which refused it. A block with a
positive real part is thermal at the ambient by default, so a kit's noiseless via or feed could not be written.

## MTEE: the through arms start at the branch's centre line, and the junction's capacitance is negative (2026-12-19)

Two errors in one part. Against the planar EM solver, six tees on 0.635 mm of εr 9.9 (through 0.35 to 1.2 mm, branch 0.6 to
2 mm, 3 mm arms) were off by up to 0.60 in S at 8 GHz; they are now within 0.01 at 2 GHz and 0.08 at 8 GHz. Plain lines on the
same board agree to 0.03, so the junction was the difference.

- **Reference plane.** The star network is what the junction adds to lines that meet at the branch's centre line, which is
  why its `L1` is negative. The arms stopped at the branch's edge, so half a branch width was missing from each side. `W3/2`
  of line now belongs to each through arm, declared length or not: a tee with no `L` still has its pins at the copper's edges.
  The branch keeps its plane at the through line's edge.
- **Sign of `CT`.** The closed form gives the size of a capacitance the junction takes away, where the branch covers the
  through line's fringing edge. Extracted from the EM results it is negative for all six shapes.
- **MCROSS is different and was right.** Its `L1` and `L2` are positive: they include the copper from the edge to the centre.
  Three crosses agree with the EM solver within 0.03 at 8 GHz.
- **A tee is no longer a fixed lumped network**, since its through arms always hold some line. A SPICE deck writes it through
  `SpiceFit=yes`.
- **Open: the planned parts.** Dividers, hybrids and ladders measure λg/4 between the copper's edges, so their arms now run a
  little long electrically. They still work at F (a mitred divider reads |S11| −37 dB, a three-section branch line −32 dB, a
  single-stub matcher −25 dB). Taking the junctions' length out of the arms, as their corners' already is, would centre them.

Gate: `JunctionArmTests.Tee_AgreesWithThePlanarSolver`.

## A value stated on an instance read differently from the same value as the default (2026-12-19)

A cell's expressions ask whether a name carries a unit. The cell's own parameter said so from its declared default; a value
given on the instance said nothing, so `L=40 um` on the instance and `L=40 um` in the cell gave different answers inside one
expression. The cell's declaration now decides in both cases.

- **A library part's microstrip line with no substrate runs on the default board**, since the part carries no technology.
  That was silent; the run now names the line and what to write on it.
- **Equations on a line of their own were skipped**, leaving a device that carries no current in a run that reports success.
  The reader refuses them and says how to continue a line. A `Z_Port` line checks a stated port count against its nets.

## A controlled source given the other one's gain key ran at its default gain

A VCVS reads its gain from `E` (or `Gain`), a VCCS from `G`. Writing `G=1` on a VCVS was accepted,
never read, and the source ran at gain 1 — right by accident here, wrong for any other value — and a
VCCS given `E`/`Gain` ran at 0. Found in a thermal network whose sensed copy read the wrong value
only once a gain other than 1 was meant. `ComponentModelFactory.RefuseTheOtherControlledSourcesGain`
now refuses the crossed key by name. It is deliberately not a refusal of every unread key: schematic
extraction and importers carry keys a model does not read, and listing every one is a separate job.
Gate: `DelayTests.TheOtherSourcesGainKey_IsRefusedByName`.

## Microstrip width steps, inserted where parts of two widths meet (2026-12-20)

There is no step part: `MicrostripStepInsertion` adds one after flattening wherever exactly two microstrip pins
meet on a net with different widths, both parts leaving `Step` on. `MicrostripPlanModel` does the same between its
own sections and GSGPAD between pad and line. Design and EM data: `docs/design/microstrip-models.md` §4A.

- **Published closed forms disagree with EM, in opposite ways.** The common curve fit for the step capacitance is 2-5×
  high (and negative below a 1.5:1 ratio); the wide line's open-end capacitance less the narrow one's is within 0-16 %
  at 10:1 with no fit. The common inductance fit, made at one narrow width, is up to 3× low on a thick board; the
  inductance is fitted here (two coefficients, 15 steps on four boards).
- **Extract the junction with the solver's own lines.** The planar solver's line error (~0.03 in S) is as large as a
  2:1 step's whole effect, so comparing whole structures says nothing. Each step run was de-embedded with EM runs of
  its two widths, Zc and γ from each line run's own reference planes (the log's "reference plane at x =", one cell in
  from the metal edge, not the drawn edge).
- **A plan's section nodes are shared with LVS and the layout.** `MicrostripPlanModel.Build` now copies them before
  `AddSteps` moves a wide section's pin; mutating `section.Nodes` would have rewired the drawn part.
- **An open-end section is not a strip meeting another,** in the plan as on a net (a capacitor does not count), or a
  hand-wired check that writes the end as a C disagrees with the plan.
- **Synthesis that assumed ideal junctions moves.** The stepped-impedance lowpass cut off 9.5 % low once its steps
  were modelled; `LadderSynthesis.SteppedImpedance` now draws each line short by the C or L its steps add (−2.8 %).
Gates: `JunctionArmTests.Step_AgreesWithThePlanarSolver`, `Step_GoesInOnlyWhereTwoPartsOfDifferentWidthsMeet`.

## Microstrip open ends, inserted on free pins (2026-12-20)

The same pass puts `MicrostripOpenModel` (the open-end capacitance, static) on a microstrip pin nothing else is on,
unless the part says `OpenEnd=no`; `MicrostripPlanModel.AddOpenEnds` does it inside a plan. Detail:
`docs/design/microstrip-models.md` §4A.

- **No fit was needed.** The open-end closed form is within ~6 % of the planar EM solver on all four boards (9 stubs).
- **A one-part elaboration is no longer one component.** A line elaborated alone has two free ends, so it comes back
  with two `MOPEN`s; `LineCalculator` took `Components.Single()` and broke. Look the part up by its path.
- **A hand-wired check that lengthens a stub by Δl now counts the end twice** — such a copy says `OpenEnd=no`.
- **A plan's free end was an ideal open before**; a stub with a `PlanOpen` and one without now null within 0.05 MHz
  of each other (`PlanSectionsSParamTests.AFreeEnd_IsTheStatedOpenEnd`).
Gates: `JunctionArmTests.OpenEnd_AgreesWithThePlanarSolver`, `OpenEnd_GoesOnlyOnFreeEnds`.

## A table's spline is contracted one axis at a time (2026-12-20)

`TableEvaluator.Evaluate` summed the 4^d live coefficients term by term and rebuilt each term's basis product for the
value, every gradient entry and every Hessian-vector entry. For a five-input table (two voltages, two trap states and
temperature) that is tens of thousands of multiplications a sample, and a profile of a harmonic-balance power sweep put
most of the run inside it. It now contracts the last axis first (its four coefficients are contiguous) and then each
remaining axis, carrying a small jet per partial sum (value, gradient, the directional derivative along `w` and its
gradient), which is the same sum in a different order: several times less work for the same answer. Two traps found on
the way: a `stackalloc` of the partial sums is zeroed by .NET on every call, which on a sweep cost a third of the run
again, so the scratch is a per-thread array that is never cleared (every entry a contraction reads was written by an
earlier one); and the reference is the plain tensor sum, which `TableEvaluatorTests` checks on a five-input table
for value, gradient and Hessian-vector product.

## A trap state's node is scaled to 0.1 mF, not 1 mF (2026-12-20)

`RateTrapDynamics.NodeCapacitance` sets the capacitance a trap state's node carries, so that the node voltage is the state
in volts. Newton does not care about a row's scale, but two round-off floors do. In DC, the engine's `gmin` pulls a state
by `gmin·phi·τ_emit/C`. In HB, the round-off of the charge's DC part, multiplied by `kω`, floors the residual at about
`6e-5·C` amps for a few-volt state at 2 GHz and eight harmonics, and that floor grows with frequency, harmonic count and the
state's own voltage. At 1 mF, a drain-lag state of tens of volts, driven at a few GHz with ten or so harmonics, floored
just above the 1e-6 A default tolerance. Newton then took steps of 1e-14 V for most of a solve until one happened to pass,
so a composed model that converges in a few iterations spent some points near the iteration limit, and a power sweep
took several times as long.
At 0.1 mF the floor sits an order of magnitude below the tolerance, while the `gmin` pull on a DC state, 1e-11 of the
state at τ_emit = 1 ms, is still far below anything measured.

Two things follow from it. The Verilog-A writer prints the constant into `ddt(C·V(phi))`, so a shipped `.va` has to be
exported again whenever the constant changes (`ModelComposerExampleShippedTests`). And a point at the edge of the ampere-norm
line search's reach (MC-25) can fall out of it: the synthetic GaN stage with `Charge=false` at 18 dBm converged under that
norm in 79 iterations and now does not, while the scaled norm a run actually uses converges there in 23.

Two things that look like the same trouble are not, so they were measured and left alone. The cold start's 1 mV seed on
every harmonic is about 2.4e4 A on a state node's row at RF, yet leaving state nodes unseeded saved about one iteration.
And a trap whose fill is far faster than its emptying has a kink in its cycle-averaged rate near the drain's peak: a full
Newton step from there overshoots by tens of volts and the line search crawls. The Jacobian matched finite differences to
1e-9 there, so the overshoot is the model's own curvature, not a wrong derivative. A network wrapped around the composed
core that adds stiff junctions of its own makes that crawl much worse, and the cure for that is in the network.

## Review of the VACASK series: answers that were wrong with no message (2026-12-22)

The goldens ran under VACASK and matched the committed text, but only a few benches had been compared with the native engine, none with a
time source in a DC, AC or S-parameter run, an expression holding whole numbers, or a Verilog-A device. Each of these was reproduced against
VACASK 0.3.4 first and re-run after:

- **`op` takes a sine at its value at t = 0**, so a tone of 0.5 V DC and 1 V amplitude biased the circuit at 1.5 V in every DC, AC and
  S-parameter deck (a diode's AC response read −26.2 dB for −10.3 dB). `WaveformSourceModel.SteadyValue` and a tone's DC are what an analysis other
  than a transient sees, so a deck whose analyses play no source writes `dc=`. A deck of several analyses keeps the waveform on the line and puts
  `alter instance("V1") type="dc" dc=…` before each analysis that does not play it, then `type="sine"` before one that does
  (`Writer.Sources`): measured, it gives the single-analysis decks' rawfiles exactly. ngspice was always written the DC value there.
- **`Delay`, `Ramp`, `Damping` and a waveform source leaked into `hb` and `pss`.** They are a transient's; `Method=shooting` alone plays a waveform
  source, and only one that repeats in its period. A tone off the harmonic-balance grid was sampled off it and answered for another drive; it is
  refused, as the native run does (`VacaskPeriodic.Holds`).
- **Whole constants in a behavioural expression are integers whatever the deck says.** VACASK re-prints every whole constant below 1e17 as an integer
  in the Verilog-A it generates: `(1.0/2.0)*v(a)` becomes `((1)/(2))*V(a)`, which is 0, and `3000000000.0` stops its compiler. An expression that is
  one constant is folded first and comes out right, which hides it. `SpiceExpressionWriter` makes one operand real where both could be integers
  (`pow(x,1.0)`: `pow` returns a real) and writes a whole number from 2³¹ up as a product with a real factor (`VacaskNumber`).
- **A Verilog-A module's parameters go on the model line**, in both dialects. The instance line takes only those the module declares
  `type="instance"`, so no ordinary model ran on either solver; the text gate had asserted the names were in the deck, not where. VACASK also wants
  module and parameter names in lower case. A source that includes a file from its own folder gets it written into the copy (`VacaskSource.WriteInto`).
- **ngspice's `pre_osdi` takes the rest of its line as the path, quotes included**, and cannot open one with a space, which circuitRF's folder of
  compiled models has on macOS. The `.osdi` goes beside the deck as `veriloga1.osdi`.
- A line was judged lossless at 1 Hz in a VACASK deck with no `SpiceFit`; it is judged at the highest frequency the deck reaches. `SpiceFit` and
  `SpiceLines` are suggested only where the analysis reads them. An exported oscillator deck now carries the kick net's operating point, as a run's does.

Gates: `VacaskDeckWriterTests.ASource_IsItsDcValue_InEveryAnalysisThatDoesNotPlayIt` and the two after it, and the live
`VacaskRunnerTests.Live_DcOfADrivenBench_AndWholeNumbersInExpressions_NativeAgainstVacask`.

## VACASK's dialect, as the deck writer relies on it (VCK-2, 2026-12-20)

Each point below was confirmed against VACASK 0.3.4's own documentation and device sources, and then **by running the goldens
under VACASK 0.3.4 built by `circuitrf solver install vacask`** (`Live_EveryGoldenDeck_RunsUnderVacask`). The live run found four things
the documentation did not say, listed first. A lumped two-port's `acsp` S11 at 1, 2 and 3 GHz, with 50 Ω and 75 Ω ports, matches an
independent calculation to 1e-15 (VSWR 1.000), and a transformer, a tone's phase and a capacitor's IC read as written.

- **VACASK exits 0 on an analysis it aborted** ("Timestep too small. Transient analysis aborted."), so the live gate reads its output
  for `abort`, `error`, `not found` and `failed` as well as its exit code.
- **A behavioural source's instance name must be lower case.** VACASK names its generated module after the instance and looks the module
  up in lower case: `B_VX` is "Device '__behavioral_B_VX' not found", `b_vx` runs. `SpiceNameMap` lower-cases an element named with
  the letter `B` for this dialect.
- **VACASK's integers are 32 bits.** `values=[3000000000]` read as −1294967296 and S-parameters were silently computed at −1.29 GHz. A
  whole number is written with a decimal point (`3000000000.0`). In a behavioural expression that is not enough: see the review below.
- **A Delay with no Ramp on a tone is refused.** As a behavioural source it is a step in time with no breakpoint, and the integrator
  aborts at it; VACASK's own sine holds its value at the delay before it, which circuitRF's tone does not. With a Ramp the source is
  continuous and runs.

- **Built in:** `vsource`, `isource`, `vccs`, `vcvs`, `cccs`, `ccvs`, `mutual`, and a behavioural source line (`name (p n) v=expr`, `i=expr`).
  Everything else is a loaded model: `resistor.osdi`, `capacitor.osdi`, `inductor.osdi`, `tline_ideal.osdi`, and `spice/diode.osdi`,
  `bjt.osdi`, `mos1.osdi`, `mos3.osdi` (modules `sp_diode`, `sp_bjt`, `sp_mos1`, `sp_mos3`). `resistor` has `noisy`.
- **Parameter names are the SPICE3 ones, lower case** (VACASK lower-cases every name it reads from a model), so the device table's
  names map by `ToLowerInvariant`. **The defaults are not ngspice's** (`tnom`, `eg`, `nbv`, `area` default 0 or differently), so
  VACASK writes **every** mapped parameter and omits none at a default. The multiplier is `$mfactor`, the BJT's and MOS's polarity is
  `type=1|-1`, and a MOS level 3 card gets `tox=1e6` as ngspice's does.
- **A source's sine phase is `tdphase`**, in degrees: the documentation's table says `phase`, but `phase` is the AC small-signal phase
  (`devvisrc.cpp` reads `tdphase` into the waveform). A cosine tone is `tdphase = arg + 90`. Damping is `theta`. Before its `delay` a
  sine holds its value at the delay, as SPICE's does, so a delayed or ramped tone is a behavioural source on `$abstime`, as for ngspice.
- **Pulse:** `delay`, `rise` (must be > 0), `fall` (≤ 0 means *no fall*, the pulse stays at its top), `width`, `period` (0 = single).
  So a zero rise or fall is refused, and an infinite width is `fall=0 width=0 period=0`. **Exp:** `td2` is the *length* of the rising
  phase from `delay`, not an absolute time (ngspice's TD2 is): `td2 = Delay2 − Delay1`. **SFFM** is `type="fm"`. **PWL** takes
  `wave=[x1, y1, …]`, strictly increasing x, and a `period` only when the waveform's first and last values meet.
- **An independent current source** drives from `p` to `n` through the device, as SPICE's does, so circuitRF's sources are written
  on swapped nets as for ngspice. `vccs` is `I(p→n) = gain·V(cp,cn)`, the same orientation as SPICE's G.
- **Behavioural expressions** translate to Verilog-A: time is `$abstime`, `exp` and `pow` are the mathematical ones (so none of the
  workarounds `SpiceExpressionWriter` makes for ngspice apply, and it takes a `DeckDialect`), `ddt()` is available — so an SDD's charge
  is `ddt` of its expression on the same current source and needs none of ngspice's 1 F capacitor idiom. A node in `v()` that starts
  with a digit would read as a number, so a net `1` is written `n1`; a net named like a reserved word (`model`, `load`, …) gets a
  trailing underscore (`SpiceNameMap` takes the dialect).
- **Initial conditions:** the transient's `ic={"node", v, "n2", "n3", v2}` takes single and differential entries. A capacitor's `IC=` is
  one such entry on any pair of nets; **an inductor takes none** and is refused. `icmode="uic"` is `InitialState=zero`.
- **`acsp` takes each port as a `vsource` and the series resistor whose terminals meet at the source's `p`**; the Port/Term/P1Tone
  Num orders them. The frequencies are written as `values=[…]`, which is exact for any union of circuitRF's segments.
- **What VACASK cannot express** and is therefore refused by name: a placed SPICE file; TXL and CPL (`SpiceLines=rlgc`, its device set has
  the lossless `tline_ideal` only); a coupled pair; a P1Tone with `Z[k]` other than `Z[1]`; a negative coupling; IC on an inductor.
- **Verilog-A devices** are loaded by `load "x.va"`, which VACASK compiles with its own Verilog-A compiler, so the deck's folder carries the
  source. circuitRF's reference is the compiled `.osdi`, so the `.va` is looked for beside it (the platform-neutral path, then the
  platform folder's), and a model with only a build is refused by device. A device at a temperature other than the ambient is refused:
  a Verilog-A model has no instance temperature in the dialect.
- **The first line of a VACASK deck is its title**, not a comment; comments are `//`.
- **A sweep stays circuitRF's.** The brief asks for a DC sweep "as VACASK's sweep", but circuitRF has no DC sweep analysis of its own: a
  sweep is a `parametric_sweep` over a *global variable* around an analysis, and the elaborated netlist the writer reads holds the
  variable's resolved values, not the expressions. There is nothing for `sweep` to vary without keeping the design's expressions in the
  deck. The design note (§2.6) and VCK-3's *Not here* both put VACASK's own `sweep` in a later brief, so the writer writes the inner
  analysis at the bench's values and says so; running a sweep is one VACASK process per point.
- **`SpiceFit=yes` and `SpiceLines=rlgc`:** the brief asks for both "exactly as for ngspice". The fit is written as behavioural sources,
  capacitors and a `tline_ideal` delay, with the same notes; `rlgc` cannot be, for the reason above, and refuses by name.


## Current-controlled sources, and Noise=off in the external decks (2026-12-21, S2L-3)

- **`CCCS` and `CCVS` read the probe's branch as a `Mutual` reads an inductor's.** The control is a named `IProbe` (`Probe="IP1"`, a sibling of the source),
  found once after flattening (`CccsModel.Resolve` / `ProbeLookup`, which refuses a missing control or one that is not an IProbe, by name, at elaboration)
  and read at stamp time as the probe's `LastBranchIndex`. A stamp reads the index the probe set in the same pass, so `Elaborator.ResolveCurrentControlled`
  moves the sources to the end of the component list (`MoveToEnd`, which PCH-8 added for a channel after its array); a netlist with neither is untouched.
  The CCCS stamps `A[out+, b] += F` and `A[out−, b] −= F` (the VCCS's direction, in at `out+`); the CCVS takes a branch of its own with `−H` in the
  off-diagonal block at the probe's column. Both are `ActiveExact`, noiseless like the voltage-controlled ones (the S-parameter noise analysis lists them
  as a linear part with a dependent source).
- **A stamp on its own cannot be checked, so the transient takes them as affine.** `TransientRealization` measures each linear element by stamping it alone
  at two frequencies; a current-controlled source's control is another element's branch, so alone its matrix is singular ("singular port impedance matrix").
  It joins `Mutual` in the cases that return before that check, which is exact: the gain is constant on a branch.
- **The golden two-ports** (`CurrentControlledSourceTests`) short port 1 with the probe, so the control is the whole Norton current of an incident wave,
  I = 2a/√Z0: the CCCS gives S11 = −1, S21 = −2F, S12 = 0, S22 = +1; the CCVS gives S21 = 2H/Z0, S22 = −1. To 1e-9, on both and in either netlist
  order. DC and harmonic balance read the same closed forms to the DC engine's own gmin (1e-8, 1e-7).
- **The reader turns a constant times one branch current into the sources.** `F`, `H`, and a behavioural `E`/`G` of that form were an equation-defined device
  with a control-current reference; `SpiceSourceTranslation` now reads them as `CCCS`/`CCVS` on the probe the line names, and the writers write
  `F`/`H` (the control the zero-volt `V` an IProbe is written as) and VACASK's `cccs`/`ccvs` with `ctlinst`. Anything else with a sensed current
  (`-I(V)*I(V)`) is still the SDD. The transformer's `F` now reads back as a CCCS.
- **`Noise=off` on a resistor was already the elaborator's switch for every part** (`Elaborator.TakeNoiseSwitch`, with a check box in the parameter
  editor); the S-parameter noise analysis, harmonic-balance noise and the oscillator's phase noise all take their sources from the one list that skips a
  switched-off part. What was missing was the external decks: the VACASK writer tested a `Noise` parameter that the elaborator had already removed from the
  instance, so `noisy=0` was never written. Both decks now write it from `ElaboratedComponent.NoiseOff` (which a switched-off cell carries to its parts), and
  the reader turns ngspice's `noisy=0` on a resistor back into `Noise=no`. A live VACASK noise run with one resistor off agrees with the native one.
- **Found on the way: the ngspice route read the end of the record at a grid point on a source's breakpoint.** `NgspiceRunner.Resample` took any
  point whose time was a rounding error above a recorded one (1.0000000000000002e-9 against 1e-9) as "past the last point" and returned the final
  value, silently, so a pulse corner on the output grid gave a wrong sample. The test is now the same tolerance the search uses.

## Composed models: the ambient as an input, a transit time, and shared terms in a long equation (2026-12-21)

- **`Tamb` is a constituent input of its own.** `T` is the device's temperature plus the rise a self-heating model carries, so a constituent that follows
  the surroundings and not the channel had no way to say so. `Tamb` is the last seed lane (`ComposedCoreProgram.AmbientLane`, −1 when no constituent
  reads it), after the trap states, so no other lane's index moved. It is a constant of the instance: its gradient reaches no matrix column
  (`Col` returns −1). `RuntimeEvaluator.MaxInputs` is 8 for it. A caller of `DcSeeds` that knows the ambient apart from `t` passes it; every other
  caller gets `t`, which is the same number without self-heating. The Verilog-A export reads `Tamb` as the module's ambient.
- **`Core.TransitTime` is a delay, on a state node of its own.** As `−τ·Id` in the drain charge it was right to first order only: the drain current's
  magnitude grew as `√(1 + (ωτ)²)`, so gain read high at the top of the band and every harmonic of a driven stage was too large. The node `w` gives the
  all-pass `(1 − sτ/2)/(1 + sτ/2)`, magnitude one at every frequency. It is zero at DC, so no DC result moved. Refused with `Drift` charges,
  `Core.Dispersion` and a `Shift` coupling, each of which already sets what the RF current is.
- **`Core.TransitResistance` stands behind the delay.** One τ on the whole `Id(vgs, vds)` also delays `gds`, and where the channel conducts as a resistor
  that delay is not there: a fitted Cds then falls by `τ·gds` and can go negative. With the late source behind `R` the current is read at `vds − R·w`,
  both `gm` and `gds` are late by `τ·(1 − R·gds)`, and one τ and one R serve every bias. `ComposedCoreProgram.Charges` still reports the first-order
  `−τ·Id`, with that factor on its two voltage derivatives, because a capacitance extracted from S-parameters holds it; the core asks for the charges
  without it (`transit: false`).
- **`SddRegisterProgram` gives a repeated sub-expression one register** (value numbering in `Put`). A closed-form law whose parameters each depend on
  one shared hidden layer repeats every hidden unit once per parameter, and evaluated them all. Not shared: `Log`, `Sqrt` and `Throw`, which can raise an
  error that belongs to their own place in the expression, and `ConstOfValue`. `CompiledSddExpr.EvalDualInto` rents a long register file from the array
  pool in place of the stack. Values and derivatives are bit-identical to before (`SddCompiledBitIdenticalTests`, the repeated-term case).

## GSLIN and GSCLIN: striplines with copper beside them (2026-12-23)

- `ShieldedCoplanar` takes each half's capacitance from the conductor-backed coplanar map with its plane on that side, adds the slot walls, and uses the plain stripline's when that is
  larger, which is the limit with the copper far away. Against the field solve it is within 3 % for T/G up to 0.2, and 4.4 % at worst up to 0.35 (W/H 0.4 to 2.5, G/H 0.25
  to 7.5, H2/H1 up to 2). The pair has no formula: it is SCLIN's solve with the grounds in it.
- `NdfTests`' activity table names every component model. It had no rows for the uniform-line, side-coupled and field-solved models, so that test failed; they are passive, through
  TLIN's and CLIN's stamps.

## Broadside pair synthesis: 15 s, then a refusal of a pair it had found (2026-12-24)

`BroadsideSynthesis` ran Newton's method to 1e-10 with 1e-4 finite differences on a solve whose impedance steps by 0.06 % where the
cross-section's cell count changes. Beside a step the slopes were wrong, the halved steps ran out, and after 76 solves (15 s) the pair was refused
at a residual of 3e-4. The search now corrects its slopes from every solve (8 to 15 solves), measures them 50 times wider, and accepts 2e-3
when it gets no closer. Where the old search converged, the new one gives the same W and O. The solve with and without the dielectric run together.
The Line Calculator's field solve starts from this answer, so its stacked pair was slow for the same reason; the field solve itself is 0.3 s.

## Bends report a temperature (2026-12-27)

MBEND, MMITER and MCURVE report `TraceTemp` as a line does (`Microstrip/BendTemperature.cs`). MCURVE did before, as a plain line of its electrical
length; it is now its drawn arc with the current crowded inward.

- **A corner is much cooler than its loss density.** The density at the inside corner is hundreds of times the line's mean, but the foil carries heat
  λ = √(k_foil·T·W/G') along itself: 2.7 mm for 1.12 mm of 35 µm copper on 0.508 mm laminate. At 2.14 GHz a square corner there rises 0 % more than its line,
  a half chamfer 10 % more, M = 0.65 24 % more, and curves of R = W and 3W 3 % and 1.5 % more.
- **A square corner makes less heat than the centre line it replaces** (0.56 of a square at DC, and the uncrowded outer copper still cools): 5 % cooler
  than its line at DC. **The chamfer is what makes a bend hot**: it removes the copper that cools and narrows the strip where the current is densest.
- On a wide strip with a thin foil (λ/W near 0.4: 5 µm gold on 0.25 mm alumina) the corner is local, and the same bends rise 2 to 3 times their line at RF.
- **Checked** against circuitRF's 3D thermal solver (foil, laminate, cooled base): DC driven through each shape, bend over line 0.950, 1.051 and 0.998 (square, M = 0.5,
  R = W) against the table's 0.950, 1.048 and 0.995; the RF heat map put on as patches, 0.999 and 1.098 (square, M = 0.5) against 1.006 and 1.107. Off the table's
  nodes (450 cases, 30° to 120°, W/h 0.5 to 9) the interpolation is within 4 %, 0.4 % rms at λ ≥ 1.2·W.
- **The RF assumption** is a skin depth well under the thickness and a strip whose reactance, not resistance, spreads the current. The part of R(f) above
  the DC resistance is crowded that way and the rest is even; between the two (below a few MHz for 35 µm copper) that is a blend, not a solve.
- **A bend's current is not read from its two pin voltages.** Its series inductance is picohenries and passes through zero for a compensated corner, and at DC the pins are tied
  by 1e-9 Ω. `ITraceHeated.CurrentRow` names the unknown the stamp already holds the current in.
- **MBEND's `Angle` reached its model in radians**, under a parameter named for degrees that nothing read. The factory converts it now; a bare number past a full turn is
  taken as degrees.
- Not covered: arms close enough to heat each other (a hairpin of R = W reads 10 to 20 % low), λ below 0.15·W, and the bend's extra heat in the line beside it, so
  the two can step where they meet.

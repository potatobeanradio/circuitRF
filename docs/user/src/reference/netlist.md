---
title: The Netlist (.cnl) Format
slug: reference/netlist.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > The netlist (.cnl) format
lede: A circuitRF netlist is a human-readable text description of a circuit and what to simulate. It's the same thing the schematic editor produces internally, and it's what the engine actually runs.
keywords: netlist, cnl, elaborated netlist, flat netlist, node numbering
---

<nav class="toc">
    <h2>On this page</h2>
    <ol>
      <li><a href="#what">What a netlist is, and why you'd use one</a></li>
      <li><a href="#example">A complete example</a></li>
      <li><a href="#walk">Line-by-line walkthrough</a>
        <ol>
          <li><a href="#w-header">Header comment</a></li>
          <li><a href="#w-define">Cell definition (<code>define … end</code>)</a></li>
          <li><a href="#w-globals">Global variables</a></li>
          <li><a href="#w-components">Components &amp; instances</a></li>
          <li><a href="#w-analyses">Analyses (HB + parametric sweeps)</a></li>
          <li><a href="#w-measures">Measurements</a></li>
          <li><a href="#w-labeled">Labeled nets</a></li>
        </ol>
      </li>
    </ol>
  </nav>

## What a netlist is, and why you'd use one {#what}

Most users never write a netlist by hand — you draw a schematic and press **Run**, and circuitRF
extracts the netlist for you. But the `.cnl` file is worth understanding because:

- It is **human-readable and diff-friendly** — you can read, review, and version-control a design
  as text.

- It is the **engine's input contract**: the schematic, the CLI, and the engine all meet here. The
  [headless CLI](cli.html) runs a `.cnl` directly — every verb but `em` takes one.

- It's the clearest way to see exactly *what* got simulated — components, parameter values after
  resolution, analyses, and measurements, all in one place.

Syntax basics: one statement per line; `;` begins a comment (to end of line); whitespace separates
tokens; values may carry a unit (`50 Ohm`, `2 GHz`, `1 mF`); and expressions may reference
variables and parameters.

## A complete example {#example}

This is a single-FET GaN power-amplifier test bench: a harmonic-balance power sweep, swept again
over frequency, with measurements for gain, efficiency, and return loss. We'll walk through every
line below.

```netlist
; netlist.cnl — generated from TestBench "HBTest.csch"

define MyFET (gate drain)
  parameters Periphery_mm=1
  Sv = -0.837
  Sc = 0.71
  TV0 = 4.268
  TC = 1.507
  th = 0.001
  a = 0.176
  g = 0.089
  lam = 0.0012
  B = 1130
  SDD:X1  gate  0  drain  0  I[1,0]=_v1/50  I[2,0]=Periphery_mm*(B*TC*tanh(_v2*a*(tanh(g*(TV0 - _v1 + _v2*th + Sc*ln(exp(-(Sv - _v1)/Sc) + 1)))+1))*ln(exp(-(2*TV0 - 2*_v1 +2*_v2*th + 2*Sc*ln(exp(-(Sv - _v1)/Sc) + 1))/TC) + 1) * (_v2*lam + 1))/2
end MyFET

Pin = 0
RFfreq = 2 GHz

C:C1  Vin  n1  C=1 mF
L:L1  n2  n3  L=1 mH
L:L2  n4  Vout  L=1 mH
R:R2  n5  0  R=80 Ohm
C:C2  n5  n6  C=1 mF
P1Tone:P1  n1  0  Pavl=Pin dBm  Z=50 Ohm  Freq=RFfreq  Phase=0 deg  Z[0]=1 Ohm  Z[2]=30 Ohm
Vdc:V1  n2  0  Vdc=-3.05 V
Vdc:V2  VDD  0  Vdc=48 V
MyFET:X1  n3  Vout  Periphery_mm=1
IProbe:Iout  Vout  n6
IProbe:Iin  Vin  n3
IProbe:IDC  VDD  n4
C:C3  Vout  0  C=0.3 pF

analysis HB1 type=hb Tone="RFfreq" ToneUnit=MHz MaxHarm=5 FFTOverSample=1 Tol=1e-6 DriveStepping=IfNecessary GuardHarmonic=0 Lambda=1 MaxIter=100
analysis HB1_sweep_Pin type=parametric_sweep Var=Pin Start=0 Stop=30 Step=1 Inner=HB1
analysis HB1_sweep_RFfreq type=parametric_sweep Var=RFfreq Start=1 Stop=3 Npts=3 Unit=GHz Inner=HB1_sweep_Pin
measure Pin_avail_dBm = Pin
measure Pin_deliv_W = real(0.5*HB1.V("Vin",1)*conj(HB1.I("Iin",1)))
measure Pin_deliv_dBm = 10*log10(Pin_deliv_W*1000)
measure IRL_dB = Pin_deliv_dBm - Pin_avail_dBm; input return loss
measure Pout_W = real(0.5*HB1.V("Vout",1)*conj(HB1.I("Iout",1)))
measure Pout_dBm = 10*log10(Pout_W*1000)
measure Gp_dB = Pout_dBm - Pin_deliv_dBm          ; power
measure Gt_dB = Pout_dBm - Pin_avail_dBm           ; transducer
measure PDC_W = real(HB1.V("VDD",0)*HB1.I("IDC",0))
measure Eff = Pout_W/PDC_W*100
labelednets VDD Vin Vout
```

## Line-by-line walkthrough {#walk}

### 1 · Header comment {#w-header}

```netlist
; netlist.cnl — generated from TestBench "HBTest.csch"
```

Any line starting with `;` is a comment. When circuitRF generates the netlist from a schematic it
stamps a provenance line naming the source test bench. Comments are ignored by the engine.

### 2 · Cell definition (`define … end`) {#w-define}

```netlist
define MyFET (gate drain)
  parameters Periphery_mm=1
  Sv = -0.837
  ...
  SDD:X1  gate  0  drain  0  I[1,0]=_v1/50  I[2,0]=Periphery_mm*(...)
end MyFET
```

A `define` block declares a reusable **cell** — here a GaN FET model named `MyFET` with two ports,
`gate` and `drain`. Inside:

- `parameters Periphery_mm=1` — the cell's **parameter interface** with a default. An instance can
  override it (and `X1` below does). Parameters pass *top-down*: the override is evaluated in the
  parent's scope, then used inside the cell.

- `Sv = -0.837`, `Sc = 0.71`, … — **local variables** (model coefficients) scoped to this cell.
  They feed the device equations.

- `corner <name> <param>=<value> [unit] …` (not in this example) — a **named set of the cell's own
  parameter values**, such as a part's min and max. An instance chooses one with `Corner=<name>`, and the
  corner's values replace the cell's defaults for that instance, so a value the instance sets itself still
  wins. A corner binds only declared parameters; `temp=`, an undeclared name, a second corner of one name and
  the name `nominal` are refused. See [Model libraries › Corners](model-library-format.html#corners).

- `part <number>` — written by extraction into the `define` of a placed library part, so a bench corner's
  `part:<number>=<corner>` and the statistics line's `nominalparts=` can find that part's instances.

- `limits <key>=<value> [unit] …` (not in this example) — the cell's **device limits**: its ratings, or the
  range its model was built for. Every run checks every instance of the cell against them and warns when one
  is exceeded. See [Device limits](#w-limits).

- `SDD:X1 gate 0 drain 0 …` — a **Symbolically-Defined Device**: you write the port currents as
  equations and circuitRF differentiates them automatically for the solver. The four nets are two
  differential ports: port&nbsp;1 = `gate`–`0`, port&nbsp;2 = `drain`–`0`. In the equations, **_v1**
  and **_v2** are those two port voltages.

- `I[1,0]=_v1/50` — the current into port 1 (a simple 50&nbsp;Ω gate input); `I[2,0]=…` — the
  drain current, the GaN *I–V* law scaled by `Periphery_mm`. The index notation is `I[port, weight]`
  — weight `0` is the current itself. (The SDD equation grammar is covered under [Components ›
  SDD](components.html#sdd).)

<div class="callout note">
    <span class="label">Cells vs. the top level</span>
    <p>Everything inside <code>define … end</code> is a <em>template</em>. It isn't simulated until it's
    instanced at the top level (see <code>MyFET:X1</code> below). The lines <em>outside</em> any
    <code>define</code> block are the top-level test bench.</p>
  </div>

### 3 · Global variables {#w-globals}

```netlist
Pin = 0
RFfreq = 2 GHz
```

Top-level **global variables**, usable anywhere a value is expected. They're also **sweepable** —
and both are swept by the analyses below (`Pin` is the drive level, `RFfreq` the fundamental). A
variable may carry a unit (`2 GHz`, `48 V`, `10 dBm`, `50 Ohm`); when it does, that unit wins
wherever the variable is referenced.

<div class="callout note">
    <span class="label">Any unit, not just the scaling ones</span>
    <p>Both kinds work here: the ones that scale a number (<code>GHz</code>, <code>mF</code>,
    <code>pH</code>) and the ones that only name a quantity (<code>V</code>, <code>A</code>,
    <code>W</code>, <code>dBm</code>, <code>Ohm</code>, <code>deg</code>). Before circuitRF 1.0
    <code>VDS = 48 V</code> was a parse error while <code>RFfreq = 2 GHz</code> was fine; the two
    are the same thing now.</p>
    <p>The unit is only ever read off the end of something that is <em>not</em> already a valid
    expression, so an expression whose last token happens to spell a unit is left alone —
    <code>x = 2 * f</code> is a multiplication, not two femtoseconds.</p>
    <p>A unit may also be glued to a number inside the expression — <code>w = 10um + 1mil</code>,
    <code>Vbias = 10V + 100mV</code> — which needs no lift at all. On a component line a value must
    still contain no spaces, so write <code>W=10um+1mil</code>. See
    <a href="units.html#unit-field">Units</a>.</p>
  </div>

### 4 · Components & instances {#w-components}

```netlist
C:C1  Vin  n1  C=1 mF
L:L1  n2  n3  L=1 mH
...
P1Tone:P1  n1  0  Pavl=Pin dBm  Z=50 Ohm  Freq=RFfreq  Phase=0 deg  Z[0]=1 Ohm  Z[2]=30 Ohm
Vdc:V1  n2  0  Vdc=-3.05 V
Vdc:V2  VDD  0  Vdc=48 V
MyFET:X1  n3  Vout  Periphery_mm=1
IProbe:Iout  Vout  n6
...
```

Each line is `Type:Name net1 net2 … key=value …`. The first tokens after the name are the **nets**
the component's pins connect to (order = the component's pin order); the `key=value` tokens are
**parameters**. Nets named `0` are ground. Reading the key lines:

- `C:C1 Vin n1 C=1 mF` — a capacitor between nets `Vin` and `n1`. The large `1 mF` caps and `1 mH`
  chokes here are DC-block / bias-feed elements.

- `P1Tone:P1 …` — the **RF power source** driving the input. `Pavl=Pin dBm` sets the available
  power from the swept `Pin` variable; `Freq=RFfreq` takes the fundamental from `RFfreq`; `Z=50 Ohm`
  is the fundamental source impedance. `Z[0]=1 Ohm` and `Z[2]=30 Ohm` set the source termination at
  the **baseband (DC)** and **2nd-harmonic** zones — harmonic source-pull terminations.

- `Vdc:V1 n2 0 Vdc=-3.05 V` and `Vdc:V2 VDD 0 Vdc=48 V` — the gate and drain DC bias supplies (fed
  to the device through the `L` chokes).

- `MyFET:X1 n3 Vout Periphery_mm=1` — an **instance** of the `MyFET` cell: gate→`n3`,
  drain→`Vout`, with the `Periphery_mm` parameter overridden (here to the same value as the
  default).

- `IProbe:Iout Vout n6` — a 0&nbsp;V series **current probe** (ammeter). Its instance name
  (`Iout`, `Iin`, `IDC`) is how measurements read its branch current, e.g. `I("Iout", 1)` below.

- `VProbe:Vg n3` — a one-terminal **voltage probe**. It stamps nothing: the elaborator reads the one
  net it names and publishes that net's voltage under the probe's own instance name, so `V("Vg")`
  reads it and the trace picker lists it. On a net the schematic never named, extraction has already
  written the probe's name as the NET's name — you will see `VProbe:Vg Vg` — and there is one row in
  the results; on a net a label already named, the probe's name is a second name for it and both
  appear. Its name must not collide with a net name or with another VProbe: either refuses the run. A
  VProbe naming a net nothing else reaches reports nothing and says so.

- `InitC:InitC1 out V=5.5` — net `out` starts a transient analysis at 5.5 V. It stamps nothing, and every other analysis
  ignores it ([InitC](components.html#initc)).

#### A Phased Antenna Array line, and a Phase Shifter's {#w-phased-array}

The [Phased Antenna Array](phased-array.html) is one line. In Feed mode it names one net (`F`); in Elements mode one net per
element, `Rows × Cols` of them, row-major from the top left seen from boresight:

```
PhasedArray:PA1 f Record="results/Patch 5x5.cemr" RecordRows=5 RecordCols=5 RecordDx=25.86 mm RecordDy=25.86 mm Mode=feed Rows=16 Cols=16 dx=25.86 mm dy=25.86 mm Phase=steer(theta0,phi0,f0) Amp=taylor(-25,4) PhaseBits=6 Channel=TxChannel
PhasedArray:ARR e1 e2 e3 e4 Record="results/Patch 1x4.cemr" Mode=elements Rows=1 Cols=4 dx=25.86 mm dy=25.86 mm
PhaseShifter:PS1 s1 0 g1 0 Phase=-steer(theta0,0,f0,x1,0) Bits=6
```

| Key | Value |
|---|---|
| `Record` | The `.cemr` the array is built from, quoted; relative to the netlist |
| `Mode` | `feed` or `elements` |
| `Rows`, `Cols` | Integers; Elements mode takes at most 64 elements, Feed mode 4096 |
| `Lattice` | `rect` or `tri` (every other row offset by half a column) |
| `dx`, `dy` | Column and row pitch, lengths with a unit (`25.86 mm`) or an expression (`0.5*lambda(f0)`) |
| `Level` | `auto`, `isolated`, `embedded` or `exact` |
| `Patterns` | `classes` or `centre` (`embedded` only) |
| `Coupling` | `on` or `off` |
| `Off` | Elements switched off, a quoted list of element numbers: `Off="3,17,200"` |
| `Amp`, `Phase`, `Delay` | Feed mode: each element's amplitude (linear), phase (degrees) and delay (seconds), evaluated once per element with `n`, `row`, `col`, `x`, `y` bound |
| `Amp[n]`, `Phase[n]`, `Delay[n]` | One element's own, in place of the expression above |
| `PhaseBits`, `AttenStep` | Feed mode: phase rounding to 360°/2^bits, amplitude rounding in dB steps; 0 is continuous |
| `Channel` | Feed mode: a two-port cell placed once per element, first port to the beamformer |
| `Z0` | The reference impedance at the elements; blank takes the record's |
| `RecordRows`, `RecordCols`, `RecordDx`, `RecordDy` | The lattice of a record that does not store its ports' positions |
| `Tsky`, `Tground` | Brightness temperatures above and below the horizon, K; `Tsky` may be an expression of the elevation `el` |
| `RxTheta[k]`, `RxPhi[k]`, `RxPd[k]`, `RxFreq[k]`, `RxPol[k]` | Incident wave k: direction (degrees), power density (dBm/m²), frequency, polarization (`theta`, `phi`, `rhcp`, `lhcp` or an angle) |

A Phase Shifter is a four-net two-port (`in, ref, out, ref`) with `Phase` (degrees, the phase it **delays** by: `Phase=90` is
`S21 = −j`), `Bits`, `IL` (dB), `Delay` (a time) and `Z0`. The functions the weights use — `steer`, `steerDelay`, `taylor`,
`chebyshev`, `cosq`, `lambda` — are in [Expressions](expressions.html).

### 5 · Analyses (HB + parametric sweeps) {#w-analyses}

```netlist
analysis HB1 type=hb Tone="RFfreq" ToneUnit=MHz MaxHarm=5 FFTOverSample=1 Tol=1e-6 DriveStepping=IfNecessary GuardHarmonic=0 Lambda=1 MaxIter=100
analysis HB1_sweep_Pin type=parametric_sweep Var=Pin Start=0 Stop=30 Step=1 Inner=HB1
analysis HB1_sweep_RFfreq type=parametric_sweep Var=RFfreq Start=1 Stop=3 Npts=3 Unit=GHz Inner=HB1_sweep_Pin
```

The first line is the harmonic-balance analysis; the next two **wrap** it in swept variables. Each
`analysis` line is `analysis Name type=… key=value …`. The HB settings:

<table class="param-table">
    <thead><tr><th>Setting</th><th>Meaning</th></tr></thead>
    <tbody>
      <tr><td>Tone</td><td>The fundamental tone — here the variable <code>RFfreq</code>.</td></tr>
      <tr><td>ToneUnit</td><td>Unit applied to the tone value when it doesn't carry its own (a unit on the variable wins).</td></tr>
      <tr><td>MaxHarm</td><td>Highest harmonic order kept in the spectrum (5 → DC + 5 harmonics).</td></tr>
      <tr><td>FFTOverSample</td><td>Time-grid oversampling factor for the nonlinear FFT (1 = minimum).</td></tr>
      <tr><td>Tol</td><td>Newton convergence tolerance on the harmonic-balance residual.</td></tr>
      <tr><td>DriveStepping</td><td>Power/source continuation: <code>IfNecessary</code> ramps the drive only when a direct solve won't converge.</td></tr>
      <tr><td>GuardHarmonic</td><td>Extra guard harmonic(s) beyond <code>MaxHarm</code> for aliasing safety (0 = none).</td></tr>
      <tr><td>Lambda</td><td>Newton damping factor (1 = full step).</td></tr>
      <tr><td>MaxIter</td><td>Maximum Newton iterations per solve point.</td></tr>
      <tr><td>ThermalDevices / Rth</td><td>The electrothermal loop: the devices heated by each other's dissipation (<code>"X1 X2"</code>), and the thermal-resistance matrix in °C/W (<code>"52.9 20.5; 20.5 53.2"</code>) or a thermal result's <code>.npy</code> with <code>device=source</code> pairs. Absent, no loop.</td></tr>
      <tr><td>ThermalTol / ThermalMaxIter / ThermalDamping</td><td>The loop's tolerance in K (0.1), its most iterations (20), and its damping in (0, 1] (1).</td></tr>
    </tbody>
    <caption>HB settings are detailed in <a href="simulations.html#harmonic-balance">Simulations › Harmonic Balance</a>.</caption>
  </table>

The two `parametric_sweep` lines compose by `Inner=`: `HB1_sweep_Pin` runs `HB1` at each `Pin`
from 0 to 30 dBm in 1-dB steps (31 points); `HB1_sweep_RFfreq` runs *that whole power sweep* at
each of 3 frequencies from 1 to 3 GHz (`Npts=3`, `Unit=GHz`). The result is a 3-frequency ×
31-power harmonic-balance sweep — frequency is the outer (slow) axis, power the inner.

<div class="callout note">
    <span class="label">Sweeps wrap, they don't replace</span>
    <p>A <code>parametric_sweep</code> never changes the inner analysis; it re-runs it across a variable.
    Nest them with <code>Inner=</code> to sweep more than one variable. The innermost non-sweep analysis
    (<code>HB1</code>) is what each point actually solves.</p>
  </div>

#### What a directive may say {#w-analysis-keys}

`type=` takes one of six tokens, and each one has a fixed set of keys:

| `type=` | Verb that runs it | Keys it must have |
|---|---|---|
| `dc` | `dc` | *(none)* |
| `sparam` | `sparam` | `start`, `stop` |
| `hb` | `hb` | `Tone`, or `Tone[1]` for a multi-tone run |
| `loadpull` | `lp` | `Tone`, `LoadTuner`, `SourceTuner`, `Grid` |
| `loadpull_pursuit` | `lpp` | `Tone`, `LoadTuner`, `SourceTuner` |
| `parametric_sweep` | *(the inner analysis's)* | `Var`, `Inner`, and either `Values` or `Start`+`Stop` |

**A key circuitRF does not recognise is refused, by name, with the legal ones listed** — and so is a
`type=` token it does not recognise. Every missing required key is reported at once rather than one
per run. Before 1.0 an unrecognised key was accepted and thrown away in silence, so a directive could
`check` clean and then run something quite different from what it said.

The schematic editor's own key names are accepted as aliases, since a natural way to write a
directive is to copy them out of a saved `.csch`: an `Lp`/`Lpp`/`Psa` prefix and an
`Expr`/`Name`/`Path` suffix are stripped, so `LpLoadTunerName=` is `LoadTuner=` and `PsaVarName=` is
`Var=`. So are the editor's short type tags — `sp`, `lp`, `lpp`, `sweep`.

#### Frequency units on a `sparam` directive {#w-sparam-unit}

A frequency may state its unit three ways, and they mean the same thing:

```netlist
analysis SP1 type=sparam start=0.5 GHz stop=6 GHz npts=551
analysis SP1 type=sparam start=0.5 stop=6 npts=551 Unit=GHz
analysis SP1 type=sparam start="0.5" startUnit=GHz stop="6" stopUnit=GHz npts=551
```

`Unit=` sets `startUnit`, `stopUnit` and `stepUnit` together; any of the three given individually
wins over it. **A bare number with no unit anywhere is hertz.**

<div class="callout warning">
    <span class="label">Changed in 1.0</span>
    <p><code>Unit=</code> used to be read by <code>parametric_sweep</code> and silently ignored by
    <code>sparam</code>, so the second line above swept <strong>0.5 Hz to 6 Hz</strong>. It reported
    no error at any stage, and the S11 it produced was flat and entirely plausible-looking — the
    terminations' DC reflection coefficient, nine orders of magnitude from the band that was asked
    for. If you have a <code>.cnl</code> written against the old behaviour that deliberately relied
    on the unit being dropped, it will now sweep the band it states.</p>
  </div>

An exported Touchstone file's declared unit follows its data, so a header saying `# GHz` above a
first column reading `5E-10` is no longer possible. A file that was *read* keeps the unit its own
option line declared.

#### Wiring, and how many nets a part takes {#w-net-counts}

The nets on an instance line come before the first `key=value`, and **the count has to match the
part**. A line with the wrong number is refused, naming the type, the instance and both counts:

```
Tuner:T1 is wired to 1 net, and a Tuner takes 2. Add the missing net before the
first 'name=value' on the line.
```

A part's net count is **not** always the pin count its schematic symbol draws — several parts have an
implicit reference terminal. `Port`, `Term` and `Tuner` each take two nets (signal and reference)
where the glyph shows one pin; `SDD` and `Z_Port` take two per port; an ideal system block such as
`Atten` or `Coupler` takes two per RF port. `circuitrf reference components` states the net count for
each part beside its pin count.

<div class="callout warning">
    <span class="label">Changed in 1.0</span>
    <p>A short instance line used to produce either <code>Index was outside the bounds of the
    array</code> — which named nothing — or, on a <code>Tuner</code>, no error at all: the run
    completed, reported <code>ok</code>, and gave a circuit whose bias tee delivered nothing.</p>
  </div>

#### Yes-and-no parameters {#w-booleans}

A parameter that is a switch — `BiasTee`, `RefPin`, `RefNode`, `IncludeCapacitance`, `GroundPlane`,
`OpVars`, and a `ComposedFET`'s `Charge`, `LinearC`, `LinearCgs`, `LinearCdg`, `LinearCds`, `LinearCm`, `GateLag`,
`DrainLag`, `SelfHeating` and `Dispersion`
([Switching parts of the model off](model-composer.html#switches)) — accepts `on`/`true`/`yes`/`1` and `off`/`false`/`no`/`0`, in any case. **Anything else is
refused by name.** Before 1.0 `BiasTee` accepted the literal `on` and nothing else, so `BiasTee=true`
was read as *off* without a word.

### 6 · Measurements {#w-measures}

```netlist
measure Pin_avail_dBm = Pin
measure Pin_deliv_W = real(0.5*HB1.V("Vin",1)*conj(HB1.I("Iin",1)))
measure Pout_W = real(0.5*HB1.V("Vout",1)*conj(HB1.I("Iout",1)))
measure PDC_W = real(HB1.V("VDD",0)*HB1.I("IDC",0))
measure Eff = Pout_W/PDC_W*100
measure IRL_dB = Pin_deliv_dBm - Pin_avail_dBm; input return loss
```

A `measure` line computes a named result from an expression, evaluated at every sweep point.
Expressions use the same engine as everywhere else, plus accessors into the run's data:

- `HB1.V("Vin", 1)` — the voltage at net `Vin` from analysis `HB1`, at **harmonic 1** (the
  fundamental). `HB1.I("Iin", 1)` is the current through probe `Iin` at the fundamental. Harmonic
  `0` is DC — used for `PDC_W`.

- `real(0.5·V·conj(I))` is average power into a port; `Pout_W`/`Pin_deliv_W` apply it at the
  output and input. `Eff` is drain efficiency in percent.

- Measurements can reference *earlier* measurements (`IRL_dB` uses `Pin_deliv_dBm` and
  `Pin_avail_dBm`).

- A trailing `; text` on a measure line is a comment/label (e.g. `; input return loss`).

Results land in the run dataset and plot like any other signal. (Authored on a schematic, these
come from a **MEAS** component — see [Components › MEAS](components.html#meas).)

### 7 · Labeled nets {#w-labeled}

```netlist
labelednets VDD Vin Vout
```

Records which nets the user explicitly named (versus auto-numbered nodes like `n1`). The Data
Display uses this to default its node picker to the meaningful nets, so you see `VDD`, `Vin`, and
`Vout` first rather than every internal node.

### 8 · The netlist's technology {#w-technology}

```netlist
technology "../board/board.ctech"
```

Names the technology the netlist's stackup-bound parts — MLIN and its bends, tees, crosses and tapers,
CPWG, SLIN, GSLIN, CPW, SCLIN, GSCLIN, CPWGCLIN, CPWCLIN, VIA, VIAGND and the MMIC passives — take their substrate from. A line with
[`FieldSolve=yes`](components.html#field-solve) also takes the solder mask over it and, with a `Cutout`, the board under the opened plane. The path is relative to the
`.cnl` (an absolute one is taken as it is). Without the line, they take the workspace's default
technology, found by walking up from the netlist's folder to the nearest `.cws`.

A netlist states it at the top level, at most once. A path that does not lead to a technology file is
an error naming it: the netlist is not run on the workspace default instead. A schematic that names its
own technology writes this line into the netlist it extracts to, and **Create Schematic from Artwork**
names the imported board's technology here, so the recognised lines are computed on the board's own
stackup.

### 9 · Device limits {#w-limits}

```netlist
define npn (c b e)
  parameters Nx=1
  BJT_NPN:Q1 c b e Is=1e-16 Bf=100
  limits Vce_max=4 V Vbe_min=-1.5 V Ic_max=6m*Nx A Pdiss_max=150 mW Tj_max=150
end
npn:X1 out in 0 Nx=2
limits X1 Vce_max=3.3 V          ; this instance's own, over the cell's
```

A `limits` line inside a `define` gives the cell's **device limits**. A run (DC, harmonic balance,
transient or envelope) checks each instance of the cell against them on its converged solution, and warns
when one is exceeded. It never refuses or clamps the run. The same line can state the range a model was
characterised over, so a run that leaves it is reported.

Each key is a quantity followed by `_max` or `_min`:

| Key | Quantity |
|---|---|
| `V<p><q>_max`, `V<p><q>_min` | the voltage of pin p minus pin q, using the cell's own pin names, matched without regard to case: `Vce`, `Vgs`, `Vds`, and `Vca` for a diode |
| `I<p>_max`, `I<p>_min` | the conduction current into pin p: `Ic`, `Id`, `Ig` |
| `Pdiss_max` | the dissipated power, averaged over the run |
| `Tj_max` | the junction temperature, °C |

- A reverse rating is either a `_min` (`Vbe_min=-1.5 V`) or the swapped pin pair (`Veb_max=1.5 V`). A gate
  range is `Vgs_min` with `Vgs_max`.
- The pin-pair spelling is the one compact-model cards use for their safe-operating-area parameters
  (`vce_max`, `vgs_max`). Importing a card turns those into limits (see
  [Model libraries](model-library-format.html#limits)).
- Values are expressions in the cell's own scope, with a unit as on a `corner` line, so `6m*Nx A` follows the
  instance's `Nx`.
- A top-level `limits <instance path> key=value …` overrides the cell's limits for that one instance, key by
  key. Like `technology`, a line `limits = …` is a variable assignment, not this statement.

**What is read.**

- A voltage is the difference of the two pins' node voltages.
- A pin's current is the conduction current the cell's nonlinear devices conduct through it: their port
  currents summed at the pin's net. Where the pin reaches its device through the cell's own resistors and
  inductors (an extrinsic `Rd`, a lead inductance), the sum is taken at the device's net. Displacement
  current, and current in a linear element of the cell that bypasses the devices, is not counted.
- `Pdiss` is Σ v·i over the devices' electrical ports, averaged over the run (time-weighted in transient).
- `Tj` is each device's own temperature (its `Temp`, else the design's `temp`) plus the rise on its thermal
  node, if it has one: a ComposedFET's `t`, or a compiled model's thermal node. It is the hottest device
  of the cell.

**Refused, by name**, when the netlist is read or elaborated, so `check` reports them too:

- a key that is not one of the above, or a `_min` on `Pdiss` or `Tj`;
- a pin the cell does not have, or a pin pair that can be split two ways (rename a pin);
- a `_min` that is not below its `_max`;
- a top-level line that names no cell instance, or one that names a bare primitive. A limit belongs to a
  cell: wrap the device in a `define`, as a model-card cell already is.

**Results.** A run of a netlist with limits adds two cubes on a `limit` axis labelled
`<instance>:<key>` (for example `X1:Vce_max`). Netlists without limits get neither, so their results are
unchanged.

| Cube | Value |
|---|---|
| `LimitPeak` | the maximum for a `_max` limit, the minimum for a `_min` limit, the mean for `Pdiss` |
| `LimitMargin` | `limit − peak` for `_max`, `peak − limit` for `_min`, in the quantity's unit; negative means exceeded |

Both are NaN at a point that did not converge, and over a sweep they gain the sweep's axes. How each
analysis takes its peak is in [Simulations › Device limits](simulations.html#device-limits).

**Warnings.** Each is said once per run for each instance and key, at the first sweep point that shows it:

- an exceeded limit: `X1 (npn): Vce reaches 5.84 V; its limit Vce_max is 4 V (margin -1.84 V), in HB at Pin = 18.`
- a composed model run outside its training data (see [`.cmodel` › Training domain](cmodel.html)):
  `X1 (fet.cmodel) is characterised over Vds 0 V to 125 V; HB reaches Vds 141 V for 3 % of the period at Pin = 18.`
  A DC point is checked against the currents' data only; a model whose charges were trained over a narrower range says
  which part left its data.
- a run whose limits are not checked: a transient run by the external solver, or a device that would not
  evaluate at the solution.

---

<p class="small">See also: <a href="simulations.html">Simulations</a> for the full analysis settings and
  algorithms · <a href="components.html">Components</a> for each part and its parameters ·
  <a href="../new-user-guide/index.html">New User's Guide</a> for a gentler introduction.</p>

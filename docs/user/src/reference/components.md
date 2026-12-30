---
title: Components
slug: reference/components.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Components
lede: Every component in the standard library — its symbol, what it does, and its parameters.
keywords: resistor, capacitor, inductor, transmission line, microstrip, MLIN, CPWG, GCPW, CPW, coplanar waveguide, COAX, coaxial, SLIN, SCLIN, CPWGCLIN, CPWCLIN, GSLIN, GSCLIN, cut-out, defected ground, stripline, via, VIA, VIAGND, part, symbol, library, bead, ferrite, MMIC, MIMCAP, MIM capacitor, SPIRAL, spiral inductor, OSPIRAL, octagonal spiral, TFR, thin-film resistor, AIRBRIDGE, air bridge, CLIN, MCLIN, MCLINN, coupled lines, multiconductor, BCLIN, MBCLIN, MMITER, broadside, coupler, combiner, splitter, power divider, Wilkinson, MWPD, MOD_Source, modulated, LTE, NR, OFDM, pulsed CW, pCW, radar pulse, FSK, GFSK, GMSK, PN9, wireless M-Bus, DBPSK, UNB, LPWAN, CSS, chirp spread spectrum, Bluetooth LE, LoRa, LoRaWAN, Sigfox, MCRC, coupled-resonator filter, edge-coupled filter, parallel-coupled filter, hairpin filter, zig-zag filter, SIR, open-loop filter, cross-coupled filter, ring resonator filter, bandstop filter, spurline, lumped, Realization, MRPAD, attenuator, resistive pad, resistive splitter, MRADIAL, radial stub, butterfly stub, MSHAPE, drawn metal, pad, polygon, MGPD, Gysel, MBPD, Bagley, MTPD, tee divider, MBLC, branch-line, MRRC, rat-race, MCLC, directional coupler, MIDC, Lange, MCBL, balun, Marchand, MSPS, Schiffman, phase shifter, MDLY, delay line, meander, MLAD, ladder, stub filter, stepped-impedance filter, MCLA, interdigital filter, combline filter, pseudo-interdigital, sites, Place Site Parts
---

Symbols are rendered from the live drawing engine, with their connection leads and their pins shown
unconnected — the component as you meet it in the palette, before anything is wired to it. Parameter
tables are read from the component registry, so the defaults, units and on-schematic visibility below
are the as-placed values by construction rather than by transcription.

<div class="callout note">
<span class="label">Reading the tables</span>
<p>The first table is the component's <strong>terminals</strong>: the nets its netlist line takes, in
the order it takes them. That order is what the models themselves read — a diode's anode before its
cathode, a MESFET's gate before its drain — so it is worth checking before hand-writing a
<code>.cnl</code> line; the figure above it shows where those pins sit, not which is which.</p>
<p>Where a terminal has a name it carries it, and where it does not the sentence under the table says
whether the order <em>matters</em> — most two-terminal parts may be wired either way round, and a few
that look symmetric may not. Read that sentence rather than the numbers: a resistor's ends are
interchangeable, an inductor's stop being interchangeable the moment a
<a href="#mutual">Mutual</a> couples it to another, and a taper's two ends are its two widths.</p>
<p>In the parameter table below it, <strong>Name</strong> is the parameter key, as it appears in the editor and in the netlist.
<strong>Default</strong> and <strong>Unit</strong> are the as-placed value. A parameter marked
<em>shown</em> appears as a label on the schematic by default; the rest are available in the parameter
editor. Units accept SI prefixes (<code>pF</code>, <code>nH</code>, <code>GHz</code>,
<code>kΩ</code>).</p>
</div>

## Lumped elements

### Resistor (R) {#resistor}

{{symbol: resistor}}

An ideal, frequency-independent resistor. `R` is the resistance.

{{table: components/Resistor}}

### Inductor (L) {#inductor}

{{symbol: inductor}}

An ideal inductor. `L` is the inductance. Couple two inductors with a [Mutual](#mutual) element.
`IC` is its starting current in a transient analysis (amperes, flowing from pin 1 to pin 2); every
other analysis ignores it. Left blank, the default, the inductor starts at its operating point. It is not shown on the schematic unless you tick its box.

{{table: components/Inductor}}

### Capacitor (C) {#capacitor}

{{symbol: capacitor}}

An ideal, linear capacitor. `C` is the capacitance. For a voltage-dependent capacitance, see
[NonlinearC](#nonlinearc). `IC` is its starting voltage in a transient analysis (pin 1 over pin 2);
every other analysis ignores it. Left blank, the default, the capacitor starts at its operating point. It is not shown on the schematic unless you tick its box. To set
a net's starting voltage instead, use an [InitC](#initc).

{{table: components/Capacitor}}

### Series RLC (SRLC) {#srlc}

{{symbol: srlc}}

A resistance, an inductance and a capacitance **in series**, as one part. `R`, `L` and `C` are the
three values; the branch impedance is `R + jωL + 1/(jωC)`.

This is the shape a real capacitor takes above a few hundred megahertz, which is the usual reason to
place one: a ceramic capacitor's datasheet gives an ESR and an ESL, and those go straight into `R`
and `L`. The part is series-resonant at `1/(2π√(LC))`, where its impedance falls to `R` — below that
frequency it behaves as a capacitor, above it as an inductor. At DC the series capacitance makes the
branch an open circuit.

Its pins sit exactly where a plain [R](#resistor), [L](#inductor) or [C](#capacitor)'s do, so you can
swap one in for another without moving any wires. Its inductance can be coupled with a
[Mutual](#mutual), which names the SRLC instance in place of an inductor.

{{table: components/Srlc}}

### Parallel RLC (PRLC) {#prlc}

{{symbol: prlc}}

The same three values **in parallel** — a tank. `R`, `L` and `C` all sit across the same two nodes,
giving an admittance of `1/R + jωC + 1/(jωL)`.

At the parallel resonance `1/(2π√(LC))` the reactive parts cancel and the part is purely resistive
at `R`, which is what makes it the natural way to enter a measured resonance: `R` sets the peak
impedance, `L` and `C` set where it sits and how sharp it is. At DC the ideal inductor shorts it out.

Pin positions and [Mutual](#mutual) coupling work exactly as they do for the SRLC above.

{{table: components/Prlc}}

### Series RL (SRL) {#srl}

{{symbol: srl}}

A resistance and an inductance **in series**, as one part: `R + jωL`. A real inductor, whose winding
resistance is the `R` — and, unlike the [SRLC](#srlc) you would otherwise place for the same job,
with no third value on the schematic that nobody meant.

There is no series capacitance, so this branch does **not** open at DC: at ω = 0 it is simply `R`,
which is what the physical part measures. Its inductance can be coupled with a [Mutual](#mutual).

{{table: components/Srl}}

### Series RC (SRC) {#src}

{{symbol: src}}

A resistance and a capacitance **in series**: `R + 1/(jωC)`. A real capacitor entered with its ESR,
or a series RC damper across a resonance. At DC the capacitance makes the branch an open circuit.

It carries no inductor, so a [Mutual](#mutual) naming one is refused rather than coupled — the
refusal says so and names the part.

{{table: components/Src}}

### Series LC (SLC) {#slc}

{{symbol: slc}}

An inductance and a capacitance **in series**: `jωL + 1/(jωC)`. The lossless series trap — its
impedance falls to zero at `1/(2π√(LC))`, which in a shunt arm is a notch. Below the resonance it
behaves as a capacitor and above it as an inductor; at DC it is an open circuit.

Its inductance can be coupled with a [Mutual](#mutual).

{{table: components/Slc}}

### Parallel RL (PRL) {#prl}

{{symbol: prl}}

A resistance and an inductance **in parallel**: an admittance of `1/R + 1/(jωL)`. The shunt form of
a lossy coil, and the usual way a damped choke is entered. At DC the ideal inductor shorts it out.

Its inductance can be coupled with a [Mutual](#mutual).

{{table: components/Prl}}

### Parallel RC (PRC) {#prc}

{{symbol: prc}}

A resistance and a capacitance **in parallel**: an admittance of `1/R + jωC`. A leaky capacitor, or
the shunt RC an equivalent circuit puts across a port. At DC the capacitor is an open and the part
is `R`.

This is the one member of the RLC family that adds no branch current to the matrix — and therefore
the one a [Mutual](#mutual) cannot name.

{{table: components/Prc}}

### Parallel LC (PLC) {#plc}

{{symbol: plc}}

An inductance and a capacitance **in parallel**: an admittance of `jωC + 1/(jωL)`. The lossless
tank — its impedance goes to infinity at `1/(2π√(LC))`. For a tank with a finite peak impedance, use
a [PRLC](#prlc) and let `R` set the peak. At DC the ideal inductor shorts it out.

Its inductance can be coupled with a [Mutual](#mutual).

{{table: components/Plc}}

### Ferrite Bead (Bead) {#bead}

{{symbol: bead}}

A two-terminal **linear** element: `Rdc` in series with a parallel `L` / `Rp` / `Cp` tank.

**A bead is not an inductor and not a series RLC.** The number a data sheet gives — "600 Ω at
100 MHz" — is an *impedance*, and the whole point of the part is that most of it is **resistive** at
the frequency it is quoted at. That is what makes a bead absorb rather than reflect, and why it damps
a supply rail where an inductor of the same reactance would ring against the decoupling capacitance.
An inductor's loss is zero and a series RLC's is a constant `R`; a bead's rises from nothing at DC to
a maximum at its ferromagnetic resonance and falls again above it.

Each element stands for a real mechanism:

| Parameter | What it is |
|---|---|
| `Rdc` | The winding's own resistance. It is what the part looks like at DC, and in a power rail it is what sets the drop. |
| `L` | The low-frequency inductance — what the impedance rises along. |
| `Rp` | The **core loss**. It *caps* the impedance: at the parallel resonance the reactive branches cancel and \|Z\| is `Rdc + Rp`, which is the peak a data sheet plots. Nothing else sets that peak, so a bead entered without it has no maximum at all. |
| `Cp` | The parallel (inter-turn) capacitance — what takes the impedance back **down** above resonance. A bead is not a filter above its own resonance, and this is why. |

**Zero means *not modelled* for each of the three parallel elements**, never "a short" or "a zero-ohm
resistor". `Rp = 0` removes the loss branch and leaves an ideal `L`; `Cp = 0` removes the capacitive
branch and the impedance goes on rising; `L = 0` leaves a plain `Rdc`.

**At DC the bead is `Rdc` and nothing else**, because the inductive branch shorts the tank out. That
is both the physics and what a DC operating point needs from this part — a bead in a supply rail must
not open it.

<div class="callout warn">
<span class="label">Saturation is not modelled and cannot be</span>
<p>A bead's inductance falls with DC bias current, sometimes by most of it, and this is a
<b>linear</b> element. The four numbers describe the part at whatever current they were measured at,
which is why a bead chosen from a small-signal impedance curve can behave quite differently in the
rail it was chosen for.</p>
</div>

{{table: components/Bead}}

### Nonlinear Capacitor (NonlinearC) {#nonlinearc}

{{symbol: nonlinear-c}}

A capacitor whose capacitance varies with voltage, C(V), modelled as a polynomial (Taylor) series.
Enter the coefficients directly, or generate them from a C–V curve with the C–V Editor. `C0` is the
constant term; `C1`, `C2`, … are the higher-order coefficients, added in the editor or generated by
the C–V Editor. Full treatment:
[The Nonlinear Capacitor & the C–V Editor](nonlinear-capacitor.html).

{{table: components/NonlinearC}}

### Mutual Inductance (M) {#mutual}

{{symbol: mutual}}

Couples two existing inductors — named by instance — with a mutual inductance, the basis for
transformers and coupled resonators. It has no pins of its own; `Inductor1` and `Inductor2` are the
instance names of the two coupled inductors and `M` is the mutual inductance between them.

Either name may be any part that carries an inductor: an [L](#inductor), an [SRLC](#srlc), a
[PRLC](#prlc), an [SRL](#srl), an [SLC](#slc), a [PRL](#prl) or a [PLC](#plc) — every one of them
holds its inductor current on a branch the coupling can act on, and every one spells its value `L`.
Naming anything else — an [SRC](#src) or a [PRC](#prc) included, since neither has an inductor — is
reported as an error when the design is elaborated.

{{table: components/Mutual}}

### Ideal Transformer (Transformer) {#transformer}

{{symbol: transformer}}

A lossless transformer with turns ratio `N`:1, primary to secondary:

`V(p+) − V(p−) = N · (V(s+) − V(s−))`, and the secondary current is `N` times the primary's, flowing
the other way.

Four pins on the corners — the primary `p+`, `p−` on the left, the secondary `s+`, `s−` on the right —
with the dots on `p+` and `s+`: a voltage rising at one dotted end rises at the other. Seen from the
primary, a load on the secondary looks `N²` times larger, so `N=2` between 50 Ω ports matches a
200 Ω source to a 50 Ω load.

Being ideal, it has no winding inductance and no leakage: it passes DC as readily as RF, at every
frequency, harmonic balance included. For a transformer whose windings have inductance — one that
blocks DC and rolls off at low frequency — use two [inductors](#inductor) and a [Mutual](#mutual).

{{table: components/Transformer}}

### Matching Network (Match) {#match}

{{symbol: match}}

A synthesised bandpass matching network placed as a single two-pin component, ground being the common
return. Its whole design rides in a hidden `Design` parameter, so what it stamps is a property of the
design rather than of the component type: the ladder it contains is the synthesised one **minus**
whatever the two external terminations already supply, since absorbing those reactances is the point.
Edit it in the Match Designer.

**In a netlist written by hand, leave `Design` out** and the line's own parameters are the specification,
both ends resistive: `F1`…`F6` (with units: a bare number is hertz), `Bands` (1, 2 or 3), `Order` (match
points per band), `Response` (`ChebyshevFano`, `ChebyshevTwoEnded`, `Butterworth`, `Bessel`), `Form`
(`Bandpass`, `Lowpass`, `Highpass`), `R1` and `R2`. A ratio the basis ladder cannot reach gets the Norton
transforms, of those the Designer lists, whose values span the least. `circuitrf netlist --flatten` writes
the ladder out as its L and C parts. A dual-band filter between 50 Ω ports:

```
Match:M1 in out Bands=2 F1=1.805 GHz F2=1.88 GHz F3=2.62 GHz F4=2.69 GHz Order=2 R1=50 Ohm R2=50 Ohm
```

A reactive termination needs `Design`, the Designer's JSON, which a netlist may carry as it is.

<div class="callout note">
<span class="label">Match has its own chapter</span>
<p>The synthesis, the Designer's four panes, the Norton-transform rack, the Probe button and a worked
two-stage interstage example are all in <b><a href="match.html">The Match Component</a></b>. Read that
before placing one — this entry is only the component's parameter table.</p>
</div>

{{table: components/Match}}

## Sources

### DC Voltage Source (Vdc) {#vdc}

{{symbol: vdc}}

A fixed DC voltage — gate and drain bias supplies. `Vdc` is the voltage.

{{table: components/Vdc}}

### DC Current Source (Idc) {#idc}

{{symbol: idc}}

A fixed DC current, the counterpart of [Vdc](#vdc). `Idc` is the current, delivered **into** the
**+** pin, where the arrow points. It is constant in every analysis, transient included, and an open
circuit at every frequency other than DC.

{{table: components/Idc}}

### Noise Current Source (Inoise) {#inoise}

{{symbol: inoise}}

A white noise current between its two pins. `I` is the rms density in A/√Hz, so its single-sided density is
`I²` A²/Hz at every frequency. To the signal it is an open circuit: it changes no S-parameter, bias or waveform,
and only the [S-parameter noise analysis](simulations.html#sp-noise) and harmonic-balance noise see it. Its density
does not follow any temperature. Use it for a noise a model's elements do not carry, such as a measured excess
noise, or a noise current element in a netlist written for another simulator. `Noise=no` silences it.

```text
Inoise:N1  g 0  I=2 pA
```

{{table: components/Inoise}}

### Noise Voltage Source (Vnoise) {#vnoise}

{{symbol: vnoise}}

A white noise voltage in series between its two pins. `V` is the rms density in V/√Hz, so its single-sided
density is `V²` V²/Hz at every frequency. To the signal it is a short at DC and at every frequency, so it can be
placed in series with whatever its noise belongs to without changing the circuit. Only the noise analyses see it,
and `Noise=no` silences it. Two of them in a loop with nothing else, or one across an ideal voltage source, make
the circuit unsolvable, as two ideal voltage sources would.

```text
Vnoise:N2  d x  V=3 nV
```

{{table: components/Vnoise}}

### Tone Source (VTone) {#tonesource}

{{symbol: tone-source}}

A single-tone (sinusoidal) voltage source for harmonic balance, with an optional DC offset. `V` is the
tone amplitude, `Freq` the tone frequency, and `Vdc` a DC offset.

In a transient analysis three more keys shape the tone, and every other analysis ignores them:

- `Delay` — the tone starts at this time (seconds), and its phase is counted from it.
- `Ramp` — the tone rises to full amplitude over this time along a raised cosine; 0 (the default) is a
  step.
- `Damping` — the tone decays as e<sup>−Damping·(t − Delay)</sup> after `Delay` (1/s).

The DC offset is not delayed. The same three keys work on [ITone](#currenttonesource),
[P1Tone](#p1tone) and [PnTone](#pntone). A P1Tone or PnTone keeps its available power and source
impedance in a transient run, and its harmonic terminations `Z[k]` too: the run presents each band's
impedance at that band's harmonic, and its note gives the realization's error.

{{table: components/ToneSource}}

### Current Tone Source (ITone) {#currenttonesource}

{{symbol: current-tone-source}}

The current-source dual of [VTone](#tonesource) — a single-tone sinusoidal **current** source with an
optional DC offset. `I` is the tone amplitude, `Freq` the tone frequency, and `Idc` a DC offset. Use
it to drive a node with a known current rather than a known voltage: an ideal current source has
infinite output impedance, so it sets the current through a branch and lets the network decide the
voltage.

**The arrow says which way the current goes.** A positive `I` **delivers** current into pin 1 (the
arrowhead end, the top pin as drawn) and draws it out of pin 2. Note this is the opposite of the
SPICE `I` element, which sinks current from its first node; circuitRF uses one direction convention
for every source it has, and the glyph states it so you never have to remember which.

Like VTone, the **+** button in the parameter editor turns it into a multi-tone source: the scalar
`I`/`Freq` migrate to `I[1]`/`Freq[1]` and each further tone gets its own `Freq[n]`, `I[n]` and
`Phase[n]`.

<div class="callout note">
<span class="label">An ideal current source is an open circuit</span>
<p>It contributes no conductance at all, and none whatsoever at frequencies it is not exciting. A node
driven <b>only</b> by a current source therefore has no DC path to ground and the matrix is singular —
that is the physics of the element, not a defect. Give the node a resistor, a termination or a bias
path and it solves.</p>
</div>

{{table: components/CurrentToneSource}}

### RF Power Source (P1Tone) {#p1tone}

{{symbol: p1tone}}

An RF source specified by **available power** with an internal source impedance — the natural drive
for power-amplifier and loadpull work. It can also serve as an S-parameter port (via `Num`), and
accepts per-harmonic source terminations `Z[k]` for harmonic source-pull.

- `Num` — S-parameter port index, sharing one pool with Term.
- `Pavl` — available power.
- `Z` — fundamental source impedance; `Freq` — fundamental frequency; `Phase` — phase.
- `Z[k]` — per-harmonic source termination: `Z[0]` is baseband/DC, `Z[2]` the second harmonic, and so
  on. Added in the parameter editor.

{{table: components/P1Tone}}

### Multi-Tone RF Power Source (PnTone) {#pntone}

{{symbol: pntone}}

The multi-tone sibling of [P1Tone](#p1tone) — an available-power RF source that injects **several
carriers at once from a single component**, the natural drive for two-tone intermodulation work. A
freshly placed PnTone is already a **two-tone source** (tones 1 and 2, at 1.99 and 2.01 GHz); the
**+** and **−** buttons in the editor add and remove tones. Each tone has its own `Freq[i]`,
`Pavl[i]` and `Phase[i]`; all tones share one source impedance `Z` and the same per-band terminations
`Z[k]`, where each mixing product is terminated by the band its frequency falls in.

Unlike P1Tone, PnTone is *not* an S-parameter port — it has no `Num`. The tones a PnTone drives must
match the tones declared on the [Harmonic Balance analysis](simulations.html#two-tone): the analysis
owns the mixing grid, and the source just supplies power at those frequencies.

{{table: components/PnTone}}

### Modulated RF Source (MOD_Source) {#modsource}

{{symbol: modsource}}

A **modulated** RF source — LTE, NR (with their uplinks and test models), CW, a pulsed-CW train or radar waveform, FMCW, FSK (wireless M-Bus, Bluetooth, DECT, Z-Wave, Wi-SUN, LMR), DBPSK (Sigfox), chirp spread spectrum (LoRa), a single PSK, QAM or APSK carrier, Wi-Fi, WCDMA, 802.11b, 802.15.4, GNSS, broadcast OFDM, analog and avionics carriers, tones and noise, or an imported I/Q waveform — for the
[Envelope analysis](simulations.html#envelope): ACLR/ACPR, EVM-style error, CCDF, AM-AM/AM-PM and
two-carrier intermodulation with real signals rather than tones. One MOD_Source holds any number of
**carriers** around its centre frequency `Fc`; `Pavg` is the total average available power behind the
source impedance `Z`.

- `Carrier[i]` — one carrier, written as a description string, e.g.
  `"NR;BW=20MHz;SCS=30kHz;Mod=64QAM;Off=-200MHz;P=0;Seed=1"`: the standard (`LTE`, `NR`, `CW`, `FILE`),
  channel bandwidth, NR subcarrier spacing (`15`, `30` or `60kHz` with the FR1 bandwidths; `120kHz` with
  FR2's 50, 100, 200 and 400 MHz, and 200 MHz at `60kHz`: see [NR in FR2](signal-designer.html#nr-fr2)),
  modulation, offset from `Fc`, relative power (dB) and the random-data seed. A `CW` carrier also takes
  `Phase=`, its starting phase in degrees (0 when absent; see [N tones](signal-designer.html#tones)). `BW`, `SCS` and `Off` take `Hz`, `kHz`, `MHz` or `GHz`; a bare number is in Hz. A
  `FILE` carrier plays a two-column I/Q text file, `File=` its path and `Fs=` its sample rate (taken from
  the file's `# sample_rate_hz` header when absent). A `PCW` carrier is a pulse train,
  `"PCW;PRI=100us;PW=50us;Rise=0.5us;Fall=0.5us;Delay=10us;Off=0;P=0"`: the pulse repetition interval,
  the width (50 % to 50 %), the 10–90 % edge times and the off-time before the rising edge (centred in
  the PRI when absent); `Chirp=` adds a linear-FM sweep of that bandwidth over the width, up for a positive
  value and down for a negative one (absent: a plain pulse). Its time fields take `s`, `ms`, `us` (or `µs`) or `ns`; a bare number is in
  seconds. A `PCW` carrier must be the source's only carrier, and **`Pavg` is then the pulse-top power**,
  not the record average: see [Pulsed CW](signal-designer.html#pulse). An `FSK` carrier is binary
  continuous-phase FSK, `"FSK;Rb=100kbps;Dev=45kHz;BT=0.5;Data=PN9;Off=0;P=0"`: the bit rate (`bps`,
  `kbps` or `Mbps`), the peak deviation, the Gaussian filter's BT (absent: no filter) and the data — `PN9`,
  `PN15` or a fixed pattern such as `10110100`, one period of which is the record. It too must be the
  source's only carrier: see [FSK](signal-designer.html#fsk). A `DBPSK` carrier, `"DBPSK;Rb=100bps;Data=PN9;Off=0;P=0"`,
  takes the same `Rb` and `Data` (the Sigfox uplink: [DBPSK](signal-designer.html#dbpsk)), and a `CSS` carrier,
  `"CSS;SF=7;BW=125kHz;Off=0;P=0"`, a spreading factor and a chirp bandwidth (LoRa: [CSS](signal-designer.html#css));
  each must be the source's only carrier. An `SC` carrier is one root-raised-cosine-shaped carrier of PSK, QAM or
  APSK symbols, `"SC;Rs=10Msps;Mod=16APSK;RollOff=0.2;Rings=2.85;Phases=45,15;Data=PN15;Preamble=64;PilotBlock=36/1440;Off=0;P=0"`:
  the symbol rate, the modulation (`BPSK`, `QPSK`, `8PSK`, `16QAM`, `64QAM`, `256QAM`, `16APSK`, `32APSK`), the
  roll-off, APSK's ring radii and phases, the data (`PN9`, `PN15`, `PN23` or a pattern), known symbols, and
  optionally `Span=` (the filter in symbols) and `Symbols=` (the data symbols in the record). It must be the
  source's only carrier, and unlike the others with a record of their own it can be clipped: see
  [A single carrier](signal-designer.html#sc).

  The keys below are each written only when stated, so a carrier without them is what it was. Each standard after
  `PCW` must be the source's only carrier.
  - `LTE` and `NR` options: `Link=UL` (LTE SC-FDMA, NR PUSCH), `DFTs=1` and `Pi2BPSK=1` (NR DFT-s-OFDM),
    `RbStart=`, `RbCount=`, `TM=` (`NR-FR1-TM1.1` … `E-TM3.3`), `TDD=` (`DDDSU:10,2`, or `TM`) and `CellId=`:
    see [LTE and NR options](signal-designer.html#ofdm-options).
  - `SC`: `Pulse=` (`RRC`, `RC`, `Gaussian`, `Rect`, `HalfSine`, `LinearGMSK`), `BT=`, `Rotation=` (degrees),
    `Differential=1`, `OffsetQ=1`, `FrameData=`, `Guard=` and `Ramp=` (symbols), and `Mod=SOQPSK-TG`:
    see [SC pulses, rotation and bursts](signal-designer.html#sc-options).
  - `FSK`: `Levels=` (2, 4, 8), `Mapping=`, `Pulse=` (`NRZ`, `RC`, `RRC`, `C4FM`, `LREC`, `LRC`), `RollOff=`,
    `PulseLength=`, `Manchester=1` and `Preset=` (`Bluetooth EDR 2 Mb/s`, `DECT`, …): see
    [FSK levels, pulses and packets](signal-designer.html#fsk-options).
  - `PCW`: `Code=` (`Barker:13`, `P3:64`, `ZadoffChu:63:5`, …), `ChipSmoothing=`, `Fm=` (`Linear`, `Tangent`,
    `Sine`) and `FmParam=`, `Gaussian=1`, and a train's `PRIs=`, `Jitter=`, `Pulses=`, `Dwell=`, `Step=`,
    `Steps=` and `Pair=`; `FMCW` takes `BW=` (the sweep), `Ramp=`, `Idle=` and `Triangle=1`:
    `"FMCW;BW=250MHz;Ramp=50us;Idle=12.5us;Off=0;P=0"`. See [Radar waveforms](signal-designer.html#radar).
  - `WLAN`, one IEEE 802.11 packet and its gap: `Std=` (`a`, `n`, `ac`, `ax`, `be`), `BW=`, `MCS=`, `GI=`,
    `Symbols=`, `Idle=`, `Oversample=` and `Window=`, e.g.
    `"WLAN;Std=ax;BW=80MHz;MCS=11;GI=0.8us;Symbols=4;Idle=16us;Oversample=4;Off=0;P=0;Seed=1"`. **`Pavg` is
    the packet power**: see [Wi-Fi](signal-designer.html#wlan).
  - `WCDMA`: `Model=` (`Tm1x64` … `Tm6`, `Uplink12k2`) and `Code=` (the scrambling code, 0 to 7); `WLAN11B`:
    `Rb=` (1, 2, 5.5 or 11 Mbps) and `PSDU=` (bytes); `OQPSK154`: `PSDU=`. See
    [WCDMA, 802.11b and 802.15.4](signal-designer.html#dsss).
  - `GNSS`: `Signal=` (`L1CA`, `L5`, `E1`, `B1I`), `Sats=` (`PRN@Doppler@code phase@power`, comma-separated),
    `CN0=` (dB-Hz; absent: no noise) and `Record=`:
    `"GNSS;Signal=L1CA;Sats=1@1.8kHz@12@0dB,5@-2kHz@300@-3dB;CN0=45;Record=20ms;Off=0;P=0;Seed=1"`. See
    [GNSS](signal-designer.html#gnss).
  - `ANALOG`: `Kind=` (`AM`, `DSBSC`, `USB`, `LSB`, `FM`, `PM`, `VOR`, `LOC`, `GS`), `Tones=`
    (`frequency@level@phase`, comma-separated), `NoiseBW=`, `Depth=`, `Dev=`, `Index=`, `PeakPhase=`, `Bearing=`,
    `DDM=`, `SDM=`, `Ident=` and `Record=`: see [Analog and avionics](signal-designer.html#analog).
  - `TONES`: `N=`, `Spacing=`, `Phase=` (`Zero`, `Newman`, `Schroeder`, `Random`), `Powers=`, `Notch=`
    (`centre/width`), `NotchTones=`, `NoiseBW=`, `NoiseDb=` and `Record=`:
    `"TONES;N=100;Spacing=100kHz;Phase=Random;Notch=0/1MHz;Off=0;P=0;Seed=1"`. See
    [Tones and noise](signal-designer.html#tones-noise).
  - `OFDM`, a numerology of its own: `Preset=` (`DVB-T 2K`, `DVB-T 8K`, `DVB-T2 8K PP2`, `ISDB-T mode 3`,
    `DAB mode I`, `WiMAX 10 MHz PUSC`, `NB-IoT UL`) and `Symbols=`; the NB-IoT uplink also takes `SCS=`, `NbTones=`,
    `FirstTone=`, `Pi2BPSK=`, `Slots=` and `CellId=`. See [OFDM numerologies](signal-designer.html#ofdm-options).
- `Record` — periodic record length (s), whole 0.5 ms slots. `Clip` — target PAPR (dB) for
  clip-and-filter; absent means **unclipped** (the natural OFDM PAPR, about 11–12 dB).
  `Shaping` — out-of-channel spectral floor (dBc), or `off`.

Select the source and press **Design signal…** in the inspector to open the
[Signal Designer](signal-designer.html): the carriers and presets, or a custom I/Q file of your own, with
the spectrum, the CCDF and the EVM of the signal before you simulate it.

In a harmonic-balance or loadpull run a MOD_Source is a CW tone at `Fc` carrying `Pavg` — the signal's
average power, or for a pulsed-CW source the pulse-top power, the steady state of a pulse that never ends;
in an S-parameter run it is the passive impedance `Z`.

In a native [transient run](transient.html#modulated) it plays its signal on its carrier over a window of its record,
picked by `RecordStart` (where in the record the run starts, default 0 s) and softened by `Ramp` (a raised-cosine rise
over that time, default 0 s). Every other analysis ignores both.

{{table: components/ModSource}}

### Waveform sources {#waveform-sources}

Sources for a transient analysis (`type=tran`), one type per waveform, each in a voltage (`V_`) and a
current (`I_`) form. A voltage type's waveform is the voltage at **+** relative to **−**; a current type
delivers its value into **+**, as the arrow shows. Every value can be an expression.

In every analysis other than transient — DC, S-parameter, harmonic balance, loadpull, envelope — a
waveform source is a constant: its `Dc` value, or, when `Dc` is not set, the waveform's value at
t = 0. A voltage type is then a short at every frequency but DC and a current type an open, exactly as
[Vdc](#vdc) and [Idc](#idc) are. An [envelope](simulations.html#envelope) run and `circuitrf check` warn when that leaves a
changing waveform out, a 50 Hz supply for one. To see a slow supply's effect on a carrier, run harmonic balance at the carrier
with the supply as a Vdc, in a [parametric sweep](simulations.html#parametric-sweep) over its values.

Each corner of a waveform (a pulse's edges, a PWL vertex, an exponential's start) is a time the
transient analysis lands a step on exactly, so an edge is never smeared across a step.

### Pulse (V_Pulse, I_Pulse) {#vpulse}

{{symbol: v-pulse}}

`V1` until `Delay`, a straight rise over `Rise` to `V2`, held for `Width`, a straight fall over `Fall`
back to `V1`, repeating every `Period` (blank: one pulse). A blank `Width` holds `V2` for the rest of
the run. The current form says `I1` and `I2`.

{{table: components/VPulse}}

### Current pulse (I_Pulse) {#ipulse}

{{symbol: i-pulse}}

{{table: components/IPulse}}

### Piecewise linear (V_PWL, I_PWL) {#vpwl}

{{symbol: v-pwl}}

Straight lines through time-value pairs, given either as `Points="0 0, 1n 1, 5n 1, 6n 0"` or as
`File=`, a file of two columns (time, value) separated by a comma or whitespace, with `#` starting a
comment — not both. Times must increase; a file line that breaks this is refused by its number.
Before the first time the first value holds, after the last the last. `Repeat=yes` repeats the points
with a period of the last time minus the first. A `File` path is relative to the workspace and is
archived with it.

{{table: components/VPwl}}

### Current PWL (I_PWL) {#ipwl}

{{symbol: i-pwl}}

{{table: components/IPwl}}

### Exponential (V_Exp, I_Exp) {#vexp}

{{symbol: v-exp}}

`V1` until `Delay1`, then an exponential rise towards `V2` with time constant `Tau1`; from `Delay2`
(blank: never) an exponential return towards `V1` with time constant `Tau2` (blank: `Tau1`).

{{table: components/VExp}}

### Current exponential (I_Exp) {#iexp}

{{symbol: i-exp}}

{{table: components/IExp}}

### Frequency-modulated sine (V_SFFM, I_SFFM) {#vsffm}

{{symbol: v-sffm}}

`Offset + Amplitude·sin(2π·Carrier·t + ModIndex·sin(2π·Signal·t))`. The automatic step bound counts
the carrier and its modulation sidebands.

{{table: components/VSffm}}

### Current SFFM (I_SFFM) {#isffm}

{{symbol: i-sffm}}

{{table: components/ISffm}}

### Expression (V_Expr, I_Expr) {#vexpr}

{{symbol: v-expr}}

Any expression in `time` — the simulated time in seconds — and the globals:
`Expr="1 - exp(-time/1u)"`. An expression has no corners to report, so the transient analysis's
`MaxStep` sets how finely it is followed.

`time` is read only where a transient analysis evaluates it: here, and in an
[SDD](#sdd)'s equations. Anywhere else — a resistor's value, a global — it is refused by name, except
as one side of a comparison, which every steady-state analysis reads with all time elapsed:
`time > 0` is true and `time < 1n` false.

{{table: components/VExpr}}

### Current expression (I_Expr) {#iexpr}

{{symbol: i-expr}}

{{table: components/IExpr}}

### Voltage-Controlled Switch (VSwitch) {#vswitch}

{{symbol: vswitch}}

A resistance between **p** and **n** set by the voltage between **ctrl+** and **ctrl−**, which draw no
current: `Roff` at and beyond `Voff`, `Ron` at and beyond `Von`, and in between a smooth, monotone
transition — the conductance's logarithm follows a cubic, so the conductance and its slope are
continuous everywhere. A `Von` below `Voff` is inverse logic.

It works in every analysis. DC, harmonic balance and envelope runs evaluate it as the nonlinear
device it is (the smooth transition is what keeps a harmonic-balance spectrum finite); an S-parameter
run linearises it at its bias, so a switch biased on is `Ron` in series.

In a transient analysis two more keys apply:

- `Hyst` — hysteresis in volts. Off, the switch does not turn fully on until `Hyst/2` past `Von`; on,
  it does not turn fully off until `Hyst/2` past `Voff`. Every other analysis ignores it, with a note.
- `TransitionPoints` — at least this many accepted steps across a full crossing of the transition
  (default 8). The step is limited while the control voltage crosses; no step is forced to land on
  the crossing.

`Switch` is a different component: the ideal SPST/SPDT [system block](system-components.html), set by
its `State`.

{{table: components/VSwitch}}

### Voltage-Controlled Current Source (VCCS) {#vccs}

{{symbol: vccs}}

An ideal transconductance: the current it delivers is `G` times the voltage across a separate,
purely-sensing control pair, optionally delayed by `T`.

`I = G · e^(−jωT) · (V(ctrl+) − V(ctrl−))`

Four terminals in two pairs — the **output** pair (`out+` top, `out−` bottom) carries the current, and
the **control** pair (`ctrl+`, `ctrl−`, on the left) senses the controlling voltage. The control pair
draws **no current at all**, which is what makes the source ideal and what makes the device
unilateral: nothing travels backwards through it. `G` is the transconductance, in siemens.

**`T` is a time delay** (hidden until you set it; 0 is no delay). It multiplies the gain by
`e^(−jωT)`: unit magnitude, and a phase lag that grows in proportion to frequency, so the source has a
constant group delay of `T`. A positive `T` lags. DC is unaffected, since `e^0 = 1`. `T` is the
only source of phase: `G` itself is a real number.

**The arrow says which way the current goes**, and it points **down**: a positive `G` and a positive
control voltage draw current in at `out+` and out at `out−`. That is the SPICE `G` element's own
direction, and the way a small-signal transconductance is drawn in a device model — the controlled
source sinks drain current from the drain node. So a VCCS across a grounded load resistor is
**inverting**, and a 50 Ω, `G` = 10 mS stage measures S21 = −0.25.

Note the VCCS's arrow points the **opposite** way to [ITone](#currenttonesource)'s. That is not an
inconsistency to squint past: ITone is an independent source and *delivers* current to its arrow pin,
while the VCCS is a controlled source drawn the way controlled sources are drawn. Read each symbol's
own arrow.

<div class="callout note">
<span class="label">It works in every analysis, harmonic balance included</span>
<p>The VCCS is a <b>linear</b> device, so it is stamped into the matrix at every frequency the
simulator solves at: DC, S-parameters, and <b>every retained harmonic of a harmonic-balance run</b>,
plus everything built on those (parametric sweeps, loadpull, loadpull-pursuit). In HB it lives in the
linear partition alongside the resistors and lines, and each harmonic sees its own delay phase,
<code>e^(−jkω₀T)</code>. Apart from that delay, an ideal transconductance has no frequency
dependence and no compression. If you need either, the device you want is an
<a href="sdd.html">SDD</a>, whose equations can state them. The same is true of
<a href="#currenttonesource">ITone</a>.</p>
</div>

{{table: components/Vccs}}

### Voltage-Controlled Voltage Source (VCVS) {#vcvs}

{{symbol: vcvs}}

An ideal voltage gain: the voltage it holds across its output pair is `E` times the voltage across a
separate, purely-sensing control pair, optionally delayed by `T`.

`V(out+) − V(out−) = E · e^(−jωT) · (V(ctrl+) − V(ctrl−))`

Four terminals in two pairs, laid out exactly as the [VCCS](#vccs)'s are — the **output** pair
(`out+` top, `out−` bottom) and the **control** pair (`ctrl+`, `ctrl−`, on the left), which draws
**no current at all**. `E` is a voltage ratio and carries no unit.

`T` is a time delay, exactly as on the [VCCS](#vccs): the gain becomes `E · e^(−jωT)`, and `E`
itself is a real number.

The two tiles differ in one thing: what the diamond carries. The VCCS's arrow points at the current
it delivers; the VCVS has a **± pair** down its axis instead, because there is no current direction
to point at. A VCVS states a *potential difference* and whatever current the rest of the circuit
draws through it flows — including none, if nothing is connected across the output pair. That is the
ideal source's own behaviour, not a limitation.

Being ideal, its output impedance is **zero**: it holds `E` times the control voltage no matter what
it is loaded with. Put a series resistor after it if you want a source with an impedance.

<div class="callout note">
<span class="label">It works in every analysis, harmonic balance included</span>
<p>Like the VCCS, the VCVS is a <b>linear</b> device stamped at every frequency the simulator solves
at, harmonic balance included, with each harmonic seeing its own delay phase. It carries a
branch-current unknown of its own where the VCCS carries none — a relation <i>between</i> node
voltages is not something admittances can express — but nothing about that is visible from outside.
For a gain that varies with frequency in any other way, or with drive or bias, the device you want
is an <a href="sdd.html">SDD</a>.</p>
</div>

<div class="callout note">
<span class="label">An ideal current source is an open circuit</span>
<p>The output pair gets no conductance of its own, so — exactly as with ITone — an output node with
nothing else attached to it has no DC path to ground and the matrix is singular. Load it.</p>
</div>

{{table: components/Vcvs}}

### Current-Controlled Current Source (CCCS) {#cccs}

{{symbol: cccs}}

An ideal current gain, the SPICE `F` element: the current it delivers is `F` times the current through a named
[IProbe](#iprobe).

`I = F · I(probe)`

Two terminals — the **output** pair, `out+` at the top and `out−` at the bottom — and a `Probe` parameter naming the
IProbe whose current controls it, by instance name, as a [Mutual](#mutual) names its inductors: `Probe="IP1"`. The probe is
placed in the branch the control is measured in; its current flows from its first net to its second, and a positive `F` with a
positive probe current draws current **in** at `out+` and **out** at `out−`, the [VCCS](#vccs)'s direction, so a CCCS across a
grounded load is inverting too. `F` is a current ratio and carries no unit.

A `Probe` that names nothing, or names a part that is not an IProbe, is refused when the circuit is built, with its name. The
source and its probe stand in one place in the hierarchy: the probe is a sibling of the source.

<div class="callout note">
<span class="label">It is linear, and noiseless</span>
<p>Like the VCCS the CCCS is a <b>linear</b> device, stamped at every frequency the simulator solves at (DC, S-parameters, AC,
harmonic balance, and transient), and carries no noise of its own. A source that is a constant times one branch current in a
SPICE netlist you import — an <code>F</code> or <code>H</code> element, or a behavioural source of that form — is read as a
CCCS or CCVS rather than an equation-defined device.</p>
</div>

{{table: components/Cccs}}

### Current-Controlled Voltage Source (CCVS) {#ccvs}

{{symbol: ccvs}}

An ideal transresistance, the SPICE `H` element: the voltage it holds across its output pair is `H` ohms times the current
through a named [IProbe](#iprobe).

`V(out+) − V(out−) = H · I(probe)`

The terminals and the `Probe` parameter are the [CCCS](#cccs)'s. Like the [VCVS](#vcvs) it carries a branch-current unknown of
its own, since a relation between a voltage and a current is not something admittances can express; and its output impedance is
zero. `H` is in ohms.

{{table: components/Ccvs}}

### Operational Amplifier (OpAmp) {#opamp}

{{symbol: opamp}}

A triangle with the inverting input `in−` above the non-inverting input `in+`, and the output `out`
at its point, referenced to ground.

With `A=0`, the default, it is **ideal** — infinite open-loop gain. Its inputs draw no current and are
held at the same voltage, and the output delivers whatever current that takes, so the feedback network
alone sets the gain: an inverting stage with `Rin` and `Rf` has a gain of exactly `−Rf/Rin`.

A non-zero `A` makes it a finite-gain amplifier, `V(out) = A · (V(in+) − V(in−))`, with an output
resistance `Rout` behind it. As `A` grows, the answers converge on the ideal ones. `Rout` acts only
with a finite `A`.

It is linear and the same at every frequency: there is no bandwidth, slew rate or output swing limit,
so an op-amp left without negative feedback has an output nothing bounds. For a gain that rolls off,
put the roll-off in the circuit around it.

{{table: components/OpAmp}}

### Operational Amplifier with supply pins (OpAmp5) {#opamp5}

{{symbol: opamp5}}

The same op-amp with its supply pins drawn, `V+` above and `V−` below, for schematics that wire the
supplies. They carry no current and change nothing: the op-amp behaves exactly as the three-pin tile
does. A supply pin left connected to nothing is a node nothing sets, so connect both, or place the
three-pin [OpAmp](#opamp) instead.

The supply pins are cosmetic only.

{{table: components/OpAmp5}}

## Terminals & ports

### Ground (GND) {#ground}

{{symbol: ground}}

The global reference node (net `0`). No parameters.

### Term {#term}

{{symbol: term}}

An S-parameter port: a numbered, reference-impedance termination where the simulator excites and
measures. `Num` is the port index, auto-assigned at placement; `Z` is the reference impedance. See
[Pins, Ports & Terms](pins-ports-terms.html) for how it differs from a Pin.

**Outside S-parameters a Term is a load of `Z`** to its reference: its resistance (the real part of `Z`)
in a DC run, and `Z` at every harmonic in a harmonic-balance or loadpull run. A bias or a current returning
through it flows, as it would through the instrument it stands for. Put a DC block in front of a Term on a
biased node, exactly as on a bench. A Term inside a cell is ignored in every analysis.

{{table: components/Term}}

### Grounded Term (TermG) {#termg}

{{symbol: termg}}

A [Term](#term) whose second port is permanently grounded, presenting as a one-port. It is a packaging
convenience rather than a parallel model: it uses Term's own engine component and glyph exactly, with
the ground symbol drawn at Term's port-2 location, so a schematic that swaps Term + GND for a TermG is
electrically identical.

{{table: components/TermG}}

### Pin {#pin}

{{symbol: pin}}

A cell's interface terminal — connectivity only, no electrical model. Pins on a cell's symbol are how
the cell connects to the parent that instances it. `Num` is the interface port index, auto-assigned;
`Name` is an optional label, and extraction uses `P{Num}` when it is blank. An optional `Polarity` of
`Plus` or `Minus`, set in the editor, forms a differential pair sharing one `Num`.

{{table: components/Pin}}

### Current Probe (IProbe) {#iprobe}

{{symbol: iprobe}}

A 0 V series ammeter placed in a branch to read its current. Its instance name — `Iout`, say — is how
measurements reference that current: `I("Iout", 1)`. No parameters.

{{table: components/IProbe}}

### Voltage Probe (VProbe) {#vprobe}

{{symbol: vprobe}}

A one-terminal voltage probe. Drop it anywhere on a wire and that net is reported under the probe's
instance name — `Vout`, say. That name is what the trace picker lists and what a measurement
expression reads: `V("Vout")`.

It is a label, not a part. It has one terminal, so it cannot bridge two nets; the elaborator builds no
model for it, so it stamps nothing; and a design simulates identically with every VProbe deleted.
Placing one can never change an answer — it can only add a name to it.

**On an unnamed wire the probe's name becomes the net's name.** There is one row in the results, called
`Vout`, and no `n7` beside it — the automatic name was never a name anyone chose, and two rows for one
point in the circuit is one row too many.

**On a wire you have already labelled, both names appear.** The label is not overwritten: a wire
labelled `n_drain` with a `Vout` probe on it shows up twice — as `n_drain` and as `Vout` — carrying the
same voltage. The probe is an *alias* there, and either name plots and measures the same node.

Two rules keep the names unambiguous, and breaking either refuses the run rather than reporting:

- Two VProbes may not share a name.
- A VProbe may not share a name with a net.

A VProbe that touches nothing is reported in the Messages panel and drops out of the results, rather
than reporting a plausible number for a point you never probed. So is one placed on ground, which is
0 V by definition.

**It is the one component you can drag off a wire.** Every other symbol takes its wires with it when
you move it, because moving the picture must never re-wire the circuit. A probe has nothing to
re-wire, so dragging it leaves the drawing exactly as it was and puts the probe wherever you dropped
it — pick it up, look somewhere else, run again, with no repair work in between. Rotating it behaves
the same way, and a wire dragged out from under a probe simply leaves it behind.

Select the probe **and** its wire together and they move as one, so the probe stays on the net.

{{table: components/VProbe}}

### Initial Condition (InitC) {#initc}

{{symbol: initc}}

Sets the voltage a net starts at in a [transient analysis](transient.html#initial). Drop it anywhere on a wire, as you would a
[VProbe](#vprobe), and set `V`: a number, or an expression of the design's variables or the cell's parameters. The net is
held at that voltage, over ground, while the operating point is solved, and released at t = 0.

It builds no model, and every other analysis ignores it. It does not name its net. Inside a cell it applies to every instance
of the cell. To leave it out of a run, disable it.

- If the transient analysis's own `IC` names the same net, the analysis wins, so two analyses can start differently.
- Two InitCs on one net with different voltages stop the transient run, and so does one that disagrees with the `IC` of a
  capacitor from that net to ground.
- One that touches nothing, or sits on ground, sets nothing and is reported in the Messages panel.

For a voltage between two nets, set `IC` on the [capacitor](#capacitor) between them. For a starting current, set `IC` on the
[inductor](#inductor).

{{table: components/InitC}}

### Stability Probe (WSProbe) {#wsprobe}

{{symbol: wsprobe}}

A stability probe, placed *in* a node so that it splits the node into a generator-side terminal (`G`)
and a load-side terminal (`L`). It implements T. A. Winslow, *General Circuit Analysis Using The
WSProbe* (2023); every quantity below is that document's, under its own name.

Electrically it is an [IProbe](#iprobe) — a 0 V short — and it is placed the same way: drop it onto
the wire whose node you want to look at, and circuitRF deletes the stretch of wire between its two
pins so the probe breaks into the run instead of being shorted by it. It perturbs nothing, so a
design simulates identically with every WSProbe deleted. It takes no parameters.

**The letters are the orientation.** `G` is the generator-side terminal and `L` the load-side one:
`ZG` looks out of `G`, `ZL` out of `L`. Rotating or mirroring the symbol moves the drawing and never
the pin order, so swapping the two means swapping the wires — which swaps every `G`/`L`-labelled
output and negates nothing else.

**What it produces is not a number but a matrix.** An S-parameter run with any WSProbe in it writes a
`wsp` cube — 2N x 2N for N probes — and six named outputs per probe: `H0` and `Y0`, the driving-point
impedance and admittance; `ZG` and `ZL`, the bidirectional impedances; `LG`, the bilateral loop gain;
and `F = 1 - LG`. Two stability margins, `SM_Y0` and `SM_H0`, come with them. Everything else the
document derives — every other loop gain, the reduced two-port at the probe, the probe-pair blocks,
the global loop gains over a set of probes — is post-processing of that one matrix, and is available
in the Data Display's trace card and in a `measure` line.

**Reading a node for stability is two plots, not one.** Plot `1/H0` and `1/Y0` on a polar chart and
look for a clockwise crossing of the negative real axis; the trace card reports the frequencies it
finds, or `none`. Both must be checked, because a zero can hide the pole in one of them but never in
both — a series resonance shows in `1/Y0` alone and a parallel one in `1/H0` alone.

**The stability margin is a distance, and the search is the detector.** `SM_Y0` and `SM_H0` are
unitless numbers in `[0, 1]`, shown in dB (`20*log10`), and the trace card prints each one's minimum
beside the crossing search that pairs with it. A node with positive resistance on both sides can never
read below **-12 dB**, so anything under that line certifies negative resistance on one side; the run
reports any probe whose margin falls below the analysis' `MarginThreshold` (default -15 dB) as worth
looking at. That report is a note, not a warning: a low margin is somewhere to look, not a failure.

**[The WSProbe has its own chapter](wsprobe.html)** — every quantity with its equation, the probe
pairs, the global loop gains, the stability envelope, the probe under harmonic balance, the NDF, and
an appendix on stability analysis itself.

{{table: components/WSProbe}}

### Oscillator Probe (OscProbe) {#oscprobe}

{{symbol: oscprobe}}

The marker an [oscillator analysis](simulations.html#oscillator) needs: it says where in the circuit the oscillation is
looked for. Place exactly one, where the oscillation is strong:

- **`Mode=series`** (the default): in the oscillator's loop, the way an [IProbe](#iprobe) is placed. Drop it onto a wire
  and it breaks into the wire.
- **`Mode=shunt`**: across the resonator, often from the tank's live side to ground.

In every other analysis it does nothing: a short in series, an open in shunt. So a design runs the same with it as without
it.

Under the oscillator analysis it holds a generator at the oscillation frequency only. In shunt it is a voltage generator,
and the analysis finds the amplitude and frequency at which it draws no current. In series it is a current generator, and
the analysis finds where it holds no voltage. Either way the generator does no work at the answer, so the circuit is
oscillating on its own. Its two terminals are interchangeable.

In depth: [Simulations › Oscillator](simulations.html#oscillator), and its [phase noise](simulations.html#oscillator-phase-noise).

{{table: components/OscProbe}}

### Tuner / SourceTuner / LoadTuner {#tuner}

<div class="symbol-row">
{{symbol: tuner}}
{{symbol: source-tuner}}
{{symbol: load-tuner}}
</div>

A programmable RF termination. The three variants are the *same* engine component with different
glyphs and net ordering — match the symbol to its role. **SourceTuner** sits on the source side,
**LoadTuner** on the load side.

- `Z[1]` — the fundamental termination. Required, and it accepts complex literals such as `50+j*10`.
  Add `Z[2]`, … in the editor, or `G[k]` to give a reflection coefficient instead.
- `Zdefault` — the catch-all termination for harmonics not otherwise specified, and the impedance the
  tuner presents at DC.
- `Z0` — the reference impedance for any `G[k]` entry.
- `BiasTee` — `on` or `off`, chosen from a picker. `on` builds the internal bias-tee and DC supply,
  which the loadpull directive requires. With it `off` the tuner is RF-only: there is no DC path
  through it to the reference node.
- `Vbias` — the DC bias at the DUT-facing port when the bias-tee is on.
- `ShowBias` — `true` or `false`, chosen from a picker. Display only: it draws the bias-tee on the
  glyph and never reaches the engine, so the extracted netlist is identical either way.

{{table: components/Tuner}}

#### Which analyses a tuner works in {#tuner-analyses}

All five that terminate a circuit: {{anchor: simulations#dc|DC}}, {{anchor: simulations#s-parameters|S-parameters}},
{{anchor: simulations#harmonic-balance|harmonic balance}}, {{anchor: simulations#loadpull|loadpull}} and
{{anchor: simulations#loadpull-pursuit|loadpull pursuit}}. It is an ordinary linear component, so a
parametric sweep wrapping any of them sweeps it like anything else.

#### How its frequency response is defined {#tuner-frequency}

**A tuner is not a fitted network.** It presents the impedance you declared, exactly, with no
interpolation between entries and no roll-off. Which entry it presents depends on the analysis:

| Analysis | What the tuner presents |
|---|---|
| DC | `Zdefault` — but behind the ideal DC-block capacitor, so with `BiasTee=on` the DC seen at the pin is the supply through the choke, and with `BiasTee=off` the pin is open at DC. |
| S-parameters | **`Z[1]`, flat across the whole frequency sweep.** There is no harmonic structure outside harmonic balance, so the declared fundamental is the only value in play — `Z[2]`, `Z[3]`, … are ignored. |
| Harmonic balance | `Z[k]` at harmonic *k*, where *k* is the analysis fundamental's *k*-th multiple. Anything not declared falls back to `Zdefault`, as does any frequency that is not on the harmonic grid. |
| Loadpull / pursuit | The same per-harmonic rule, except that the harmonic being tuned takes its value from the grid point under test rather than from `Z[k]`. |

So the answer to "what does `Z[2]` do in an S-parameter run?" is *nothing*: declare the band you care
about in `Z[1]`, and use several S-parameter analyses if you want several terminations.

#### In loadpull and pursuit, the SourceTuner is also the RF generator {#tuner-drive}

A loadpull run needs a drive as well as terminations, and the **SourceTuner supplies it**: the
loadpull and pursuit engines assign it the source role, which stamps a single-tone RF generator inside
it, behind the impedance it presents. The generator is calibrated to *available* power —
|V<sub>s</sub>| = √(8·P<sub>avl</sub>·Re Z<sub>1</sub>) — so the power you ask for and the impedance the
DUT is driven from stay consistent as either one moves across the sweep.

**Two tones.** A [two-tone loadpull](simulations.html#lp-two-tone) stamps the generator at both tones,
`Tone` ∓ `ToneSpacing`/2, each at the per-tone |V<sub>s</sub>| and in phase. Every tuner still measures its bands from
`Tone`, so both carriers and their IM3 products see `Z[1]` (or the grid point), and the difference frequency between
the tones is band 0 and sees **`Zdefault`**: that is the baseband termination, which sets how far the lower and upper
IM3 differ.

**The drive level is not a tuner parameter.** There is no `Pavl` row on the component, because the
sweep over drive belongs to the run, not to the part. The ladder is set in the analysis: **Pin start
(dBm)**, **Pin max (dBm)** and **Pin step (dB)** in the Loadpull and Loadpull Pursuit setup, walked
upward from the start until compression is reached or the cap stops it.

<div class="callout note">
<span class="label">Outside loadpull, a SourceTuner does not drive</span>
<p>The source role is assigned by the loadpull and pursuit engines only. Place a SourceTuner on a plain
harmonic-balance testbench and it behaves as a passive termination like the other two glyphs — put a
{{anchor: components#p1tone|P1Tone}} or a tone source on the bench for the drive.</p>
</div>

## Transmission lines

### Ideal Transmission Line (TLIN) {#tline}

{{symbol: tline}}

An ideal transmission line of characteristic impedance `Z`, stated one of two ways:

- **Electrical** (the default): electrical length `E` at a reference frequency `F`. Optional loss `A`
  is the total in dB at `F`, scaling in proportion to frequency.
- **Physical**: length `L` with effective permittivity `Eeff` (default 1, an air line), so the
  electrical length is θ(f) = 2π·f·L·√Eeff / c₀ with no reference frequency needed. Loss is per unit
  length: `Ac` (conductor, scaling as √f) and `Ad` (dielectric, scaling as f), both in dB/m at `F` and
  both 0 by default.

A line states `E` or `L`, never both; `Eeff` below 1, `A` together with `L`, and `Ac` or `Ad` without
`F` are refused. In the parameters dialog, **Use physical length** / **Use electrical length** switches
form, converting at `F` (or at 1 GHz when there is none) so the line does not change; the new `L` is
written in the technology's length unit. For a physical-form line, `circuitrf explain` reports the
electrical length it resolves to at `F`.

```
TLIN:TL1 a b Z=50 Ohm L=25 mm Eeff=3.2 Ac=4 Ad=2 F=2 GHz
```

**Loss and phase.** A line's loss comes with the phase a physical loss has, in every analysis. The
conductor term (`Ac`) adds an internal reactance equal to its loss. The dielectric term (`A` or `Ad`)
makes the line slightly slower below `F` and slightly faster above it, as a material with a flat loss
tangent is. At `F` the line is exactly as stated.

In a transient analysis a lossless line is exact: each end sees `Z` in series with the wave that left
the other end one delay earlier, and an edge crossing the line lands on a step. A lossy line runs as
that delay plus a rational fit of the rest of its response. The run's note gives the fit's departure
from the line up to the run's highest frequency (half the inverse of the largest step). A line that
cannot be fitted within 10⁻³ there is refused by name, with its error.

{{table: components/Tline}}

### Coupled Line (CLIN) {#cline}

{{symbol: cline}}

An ideal, lossless pair of coupled transmission lines over a common ground, specified by its even-mode
impedance `Ze`, odd-mode impedance `Zo` and electrical length `E` at a reference frequency `F`. Like
TLIN it has no substrate and no layout; it is the four-port to reach for when designing a coupler or a
coupled-line filter section before committing to a geometry.

- **Match.** All four ports are matched to `Z0` when `Ze · Zo = Z0²`; the default 69.37 Ω / 36.04 Ω
  pair is matched to 50 Ω.
- **Coupling.** At a quarter wave (`E = 90°` at `F`) the coupled-port voltage is
  `(Ze − Zo) / (Ze + Zo)` — about −10 dB for the defaults.
- **Inhomogeneous media.** `Eo` is the odd mode's electrical length. Left blank, both modes share
  `E`, which is the homogeneous (stripline) case with ideal isolation. Set it shorter than `E` to model
  a medium such as microstrip, where the odd mode travels faster and the directivity is finite.

In a transient analysis the pair runs exactly, as its even and odd modes, each a delay of its own.
The physical coupled lines (MCLIN, BCLIN, MBCLIN) have loss and dispersion and are refused there by
name.

{{table: components/CLine}}

### Broadside-Coupled Stripline (BCLIN) {#bcline}

{{symbol: bcline}}

A pair of strips on two adjacent conductor layers, one above the other, between two ground planes in
one dielectric — the offset broadside-coupled stripline used for tight (3 dB and closer) couplers. Its
pins are CLIN's: 1 and 2 are strip A (the upper one), 3 and 4 strip B, with 3 beside 1.

- **Geometry.** `W` is the strip width (both strips), `O` the lateral offset between their centres
  (0 puts one directly over the other) and `L` the length. The cross-section — `Hs` between the strips'
  facing surfaces ([zero or less](#bcline-hs) for strips beside each other), `Ha` from strip A up to its ground, `Hb` from strip B down to its ground, the
  thickness `T` and `Er` — starts **empty**, which means *from the stackup*: `LayerA` (default: the first
  signal conductor with another signal conductor directly beneath it and a ground plane above and below)
  and `LayerB` (the next conductor down) are resolved on the technology, every layer between two surfaces
  counting toward their spacing. Typing a value into one of those rows overrides the stackup for that row
  only; with no technology the run says which rows take their standalone defaults.
- <a id="bcline-hs"></a>**Strips beside each other.** `Hs` is measured from strip B's top up to strip A's bottom. With `O` greater than `W` it can be zero or
  negative: `Hs` = −`T` puts both strips at one height, which is [SCLIN](#sclin) with `S` = `O` − `W`, and less than that puts A lower than B. `Ha` is still
  from A's top and `Hb` from B's bottom. Strips that would overlap are refused. The artwork is drawn on `LayerA` and `LayerB` whatever `Hs` is.
- **Physics.** The cross-section is solved by circuitRF's own 2D quasi-static field solver (finite
  differences on a graded grid, thick strips, the two grounds), once per geometry. Both modes travel at
  c/√εr; the even- and odd-mode impedances follow from the capacitance matrix. An asymmetric stack
  (`Ha` ≠ `Hb`, unequal thicknesses) is described by the symmetric average of the two strips, and the run
  says so when they differ by more than 5 %.
- **Loss.** Conductor loss is integrated over the solved surface-charge distribution (both strips and
  both grounds), dielectric loss is exact for the homogeneous medium.

{{table: components/BCLine}}

### Microstrip Line (MLIN) {#mlin}

{{symbol: mlin}}

A physical microstrip line on the current technology's substrate: `W` is the conductor width and `L`
the length. Unlike TLIN, its impedance and loss follow from the geometry and the substrate rather than
being stated. The parameters dialog shows the **Z0** (and εeff) the current `W` gives on the resolved
substrate; type a Z0 there instead and `W` is set to the width that gives it, as one undoable edit.

The length can be stated electrically instead, as `E` at `F` in place of `L`, exactly as a TLIN's is:
**Use electrical length** in the parameters dialog converts the current `L` at the line's own εeff, and
**Use physical length** converts it back, so switching never changes the line a run simulates. CPWG and
SLIN have the same button. Layout always draws the physical length.

**Loss and phase.** The substrate's `Er` and `TanD` are the values at 1 GHz. A loss tangent that stays
the same over many decades comes with a permittivity that falls slowly as frequency rises, so MLIN, CPWG
and SLIN lines are slightly slower below 1 GHz and slightly faster above it. A long line on a lossy
board, such as 25 mm on FR4 with `TanD` 0.02, gains about 7° less phase at 10 GHz than a constant `Er`
would give. The conductor loss also brings the metal's internal inductance, which adds a little phase.
Neither changes the Z0 or εeff the dialog reports. In a transient analysis these lines run as a delay
plus a rational fit, as a lossy [TLIN](#tline) does.

**Temperature.** Every DC, harmonic-balance, envelope and loadpull run reports **`TraceTemp`** (°C, axis
`trace`): the line's hottest place, and **`TraceTempAt`**, its distance from pin 1. The board's thermal
conductivity comes from the technology's dielectric material; set `Kth` (W/(m·K)) on a part to override it. A
line with neither reports none. `TempBase` (°C) is the plane under the board, by default the run's ambient
temperature. Heat is the copper loss, skin effect and roughness included, plus half the dielectric
loss, at DC and every harmonic, the current taken along the line so a standing wave's peak is found. It leaves
the trace only down through the board to the plane, spread under the edges; the copper's resistance rises with
temperature, and a trace that cannot settle reads NaN with a warning. An envelope run reports the temperature
under the record's average heat.

For example, 0.5 mm of 35 µm copper on a 0.5 mm board of `Kth=0.6` over an 85 °C plate rises 40 K at 5.9 A DC.

[MBEND](#mbend), [MMITER](#mmiter) and [MCURVE](#mcurve) report it too, with the current crowding at the inside corner, the copper a
chamfer removes and the heat the copper spreads along itself. On a 50 Ω line of 35 µm copper on 0.5 mm laminate at RF, a square corner
rises about as much as its line, a half chamfer 10 % more and one of `M=0.65` about 25 % more. The line beside a bend does not include the bend's
extra heat, so the two temperatures can step where they meet.

It ignores heat carried along the copper and lost to air, so it reads high (safe) near a cooler pad or a
via. Use a [3D thermal run](thermal.html) when the line is shorter than a few millimetres, sits near a
die, a via fence or another hot line, or when the board is not uniform under it.

**Width steps.** Where two microstrip parts of different widths meet end to end, a run adds the step between
them: a series inductance on the narrow side and a capacitance to ground at the step. Two MLINs, an MLIN and an
MTEE's arm, an MTAPER's end and an MCROSS all get one, and a line between two others of other widths gets one at
each end. There is no step part to place. Untick **Step** on either part (`Step=no`) to leave that step out. Three
or more microstrip parts on one node are a junction and get no step; use an MTEE or MCROSS there. Two joined parts
on different substrates get no step, and a warning names them. The planned parts (MLAD, the couplers, the
resonators) include the steps between their own sections.

The step from a narrow line `W2` to a wide line `W1` is a series inductance on the narrow side, then a capacitance
to ground at the step:

```text
C = Coe(W1) − Coe(W2)                            Coe(W) = Δl(W)·√εeff(W) / (c·Z0(W))
L = L′(W2)·(W1 − W2)·(0.0555 + 0.1125·W2/W1)     L′(W)  = Z0(W)·√εeff(W) / c
```

Z0 and εeff are each line's static values from the MLIN model, and Δl(W) is the open-end length below. `C` is the
wide line's open end less the part of it the narrow line covers; it has no fitted constants. `L` is circuitRF's own
fit to its planar EM solver: 15 steps of 2:1 to 12:1 on four boards (0.51 mm εr 3.66, 0.635 mm εr 9.9, 1.52 mm εr
4.4, 0.1 mm εr 12.9), with the narrow line 0.3 to 2.1 substrate heights wide. Each step was taken out of its EM run by
removing EM runs of its two lines, so the solver's own line error cancels. With EM's lines either side, the model
agrees with EM to 0.007 in S to 2.5 GHz on the first two boards (the step alone moves S by up to 0.13 there), 0.022
on the thick one, and 0.006 to 10 GHz on the last. Above 12:1 it is evaluated the same way and the run says so.

**Open ends.** A microstrip part's pin with nothing connected to it is an open end, and a run adds the fringing
capacitance past the strip's end there. Draw an open stub at its physical length; the end is not part of `L`. Untick
**Open end** on the part (`OpenEnd=no`) to leave it out, for example on a stub already lengthened by hand. An MTEE's or
MCROSS's free pin gets one only where its arm has line past the junction. For a shorted stub, end the line on a
[VIAGND](#viagnd), which adds the via's inductance, or on a ground for an ideal short.

The open end is the capacitance `Coe(W)` above: the charge on a length Δl of the line, where Δl is the Kirschning,
Jansen and Koster closed form, with u = `W`/`H` and the line's static εeff:

```text
Δl/H = ξ1·ξ3·ξ5 / ξ4
ξ1 = 0.434907 · (εeff^0.81 + 0.26)/(εeff^0.81 − 0.189) · (u^0.8544 + 0.236)/(u^0.8544 + 0.87)
ξ2 = 1 + u^0.371 / (2.358·εr + 1)
ξ3 = 1 + 0.5274·atan(0.084·u^(1.9413/ξ2)) / εeff^0.9236
ξ4 = 1 + 0.0377·atan(0.067·u^1.456)·(6 − 5·exp(0.036·(1 − εr)))
ξ5 = 1 − 0.218·exp(−7.5·u)
```

It holds for 0.01 ≤ u ≤ 100 and εr ≤ 128; outside that the run says so. It needs no fit: against the planar EM
solver it is within about 6 % on four boards, and an open 42 mil stub on the board above agrees with EM to 0.014 in
S11 with it, 0.029 without.

{{table: components/Mlin}}

**References**

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Accurate model for open end effect of microstrip lines,"
> *Electronics Letters*, vol. 17, no. 3, pp. 123–125, February 1981.
> DOI [10.1049/el:19810088](https://doi.org/10.1049/el:19810088). The open-end length Δl, used for open ends and
> for the width step's capacitance.

### Grounded Coplanar Waveguide (CPWG) {#cpwg}

{{symbol: cpwg}}

A coplanar waveguide over a ground plane: a strip of width `W` with ground copper on the same layer a
gap `G` from each edge, and a plane under the substrate. The substrate and the backing plane come from
the technology, as an MLIN's do; the gap is the line's own. When the coplanar ground is far from the
strip the line is a microstrip, and CPWG gives the same answer an MLIN would. The parameters dialog shows
the **Z0** and εeff at the top frequency of the schematic's S-parameter sweep, and a Z0 typed there sets
`W`. Against a 2-D field solve its Z0 is within about 2 % over the gaps and widths PCB and MMIC lines
use. **Update Layout from Schematic** draws the strip, and a ground strip as wide as the strip on each side
of it; the vias that tie those grounds to the plane are yours to add.

{{table: components/Cpwg}}

### Stripline (SLIN) {#slin}

{{symbol: slin}}

A strip of width `W` buried between two ground planes, centred or offset. The planes are the nearest
ground-designated conductors above and below `SignalLayer`, and the dielectric between them sets the two
heights, εr and the loss — when that dielectric is several layers of different εr, the line uses their
thickness-weighted mean and says so. A layer without a plane on each side cannot carry a stripline, and
the line is refused rather than simulated as something else. The parameters dialog shows its **Z0**; a
Z0 typed there sets `W`. **Update Layout from Schematic** draws the strip on `SignalLayer`.

{{table: components/Slin}}

### Stripline with Coplanar Grounds (GSLIN) {#gslin}

{{symbol: gslin}}

An SLIN with ground copper on its own layer, a gap `G` from each edge: the usual line on the inner layer of a board whose copper is
poured. With `G` wider than the distance to the planes it is an SLIN. The planes and the dielectric come from the technology, as an SLIN's
do, and the parameters dialog shows the **Z0**; a Z0 typed there sets `W`. The formula is within about 5 % of the
field solver on ordinary boards; tick [Field solver](#field-solve) for the last few per cent.

The side grounds and both planes are taken as one ground. **Update Layout from Schematic** draws the strip and a ground strip on each side;
the vias that tie them to the planes are yours to add.

{{table: components/Gslin}}

### Coplanar Waveguide, No Ground Below (CPW) {#cpw}

{{symbol: cpw}}

A strip of width `W` with ground copper on the same layer a gap `G` from each edge, and no plane under it. The board is every
dielectric below `SignalLayer`. When the technology has a ground plane down there, the run reminds you to keep it clear along
the line; if it stays, use CPWG. The parameters dialog shows the **Z0**, and a Z0 typed there sets `W`.

The two side grounds are taken to be at one potential. Bridge them near bends and junctions, or the line also carries a mode
the model leaves out.

{{table: components/Cpw}}

### Coaxial Line (COAX) {#coax}

{{symbol: coax}}

A coaxial line from its diameters: `Di` is the inner conductor's, `Do` the inside of the outer one. The dielectric is the
part's own, since a cable is not on the board's technology, and it has no layout. The defaults are a 50 Ω semi-rigid line. The outer
conductor is ground at both ends. Above the frequency where a second mode can travel, the run says so.

- `Offset` is how far the inner conductor is off centre. It lowers the impedance and raises the loss.
- `Dielectric` and `Conductor` take a material by name, in place of `Er`, `TanD` and `Sigma`. The names are the workspace technology's, or
  those of the `.cmat` file in `MaterialLibrary`. A name found in neither stops the run. State the name or the number, not both.
- **Place in 3D**, in the [Line Calculator](line-calculator.html#place-3d), draws the cable.

{{table: components/Coax}}

### Coupled Stripline, Side by Side (SCLIN) {#sclin}

{{symbol: sclin}}

Two strips of width `W` a gap `S` apart on one layer, between two ground planes. The pins are CLIN's: 1 and 2 are one strip, 3
and 4 the other, with 3 beside 1. The planes and the dielectric come from the technology, as an SLIN's do. For strips one above
the other, use [BCLIN](#bcline).

Even and odd modes come from circuitRF's 2D field solver, once per geometry. **Update Layout from Schematic** draws both strips.
To size a pair for a differential impedance, use the [Line Calculator](line-calculator.html).

{{table: components/Sclin}}

### Coupled Grounded Coplanar (CPWGCLIN) {#cpwgclin}

{{symbol: cpwgclin}}

The same pair on an outer layer, with ground copper a gap `G` beyond each strip and a plane under the board. The substrate
comes from the technology, as a CPWG's does. Each new geometry takes about a second to solve, so a sweep of `W`, `S` or `G` is slower
than one of an MCLIN. **Update Layout from Schematic** draws the strips and a ground strip on each side; the vias that tie those
grounds to the plane are yours to add.

{{table: components/Cpwgclin}}

### Coupled Coplanar, No Ground Below (CPWCLIN) {#cpwclin}

{{symbol: cpwclin}}

CPWGCLIN with no plane under the board: two strips a gap `S` apart, with ground copper a gap `G` beyond each. The substrate comes from
the technology, as a CPW's does. Keep other conductors clear of the area below it, and bridge the two side grounds near bends and junctions.

{{table: components/Cpwclin}}

### Coupled Stripline with Coplanar Grounds (GSCLIN) {#gsclin}

{{symbol: gsclin}}

An SCLIN with ground copper a gap `G` beyond each strip, as GSLIN has. Even and odd modes come from the 2D field solver, once per geometry.

{{table: components/Gsclin}}

### Solving a line with its solder mask, etch and cut-outs {#field-solve}

MLIN, CPWG, CPW, SLIN, GSLIN, MCLIN, SCLIN, GSCLIN, CPWGCLIN, CPWCLIN, BCLIN and MBCLIN each simulate by a formula, or by a 2D field solve of their cross-section. Tick
**Field solver** in the parameters dialog (`FieldSolve=yes`) for the field solve. It takes in what the formulas leave out:

| Parameter | Meaning | From |
|---|---|---|
| `MaskH`, `MaskEr`, `MaskTanD` | A solder mask, which follows the metal: thickness, εr, tan δ | The technology, when the dielectric over the line's conductor is thinner than 60 µm |
| `CoverH`, `CoverEr`, `CoverTanD` | A flat dielectric over the metal | The technology, when it is thicker |
| `Etch` | How much narrower the metal is at its top than at its foot, both sides together. `W` is the width at the foot. | You. The row appears with the tick. |
| `Cutout` | The width of an [opening in the plane](#cutout) under the line, on MLIN, MCLIN, CPWG and CPWGCLIN | You, as `Etch` |

State any mask or cover value on the part and it takes all of them from the part; `MaskH=0` is a bare board. `Er` and `TanD` hold at
1 GHz, as they do for the formulas. The Z0 in the dialog is then the field solve's too, and a Z0 typed there sets `W` by it.

- The solve is quasi-static, so a microstrip's dispersion is not in it. The run says when the board is thick enough against the
  wavelength for that to matter; use the formula there. Between two planes there is no such limit.
- A cross-section is solved once, in a few milliseconds to half a second, and reused for every frequency and every part with the same
  dimensions. Sweeping or tuning `W`, `S`, `G`, `Etch` or `Cutout` solves each new value; `L` costs nothing.
- Width steps, open ends and the drawn artwork are the same either way.
- A stacked pair on an open board (MBCLIN) keeps its two unlike strips; its formula averages them. The solder mask goes over the upper strip.
  MBCLIN with a stated `Ha`, a cover above it, has no field solve and says so.
- A transient run takes a single line, and refuses a pair, as it does with the formula.

[Tools ▸ Line Calculator](line-calculator.html) is the same solver. Its **Place Component** ticks the box for you when you solve with the
field solver.

#### A line over an opening in its plane {#cutout}

Opening the plane under a line raises its impedance, or lets it be wider for the same one: a wide pad or a coupler's strips over a thin
dielectric. `Cutout` is the opening's width, centred under the line and as long as the line. The return current then runs along the
opening's edges and on the next plane down.

- What is under the plane comes from the technology: the dielectric as far as the next ground plane, or to the bottom of the board when there
  is none. State `CutoutH`, `CutoutEr`, `CutoutTanD` and `CutoutPlane` (1 or 0) to give your own.
- The next plane is taken to be tied to the opened one along the line. On the board, vias do that.
- Update Layout from Schematic cuts the opening out of the [ground it pours](pcells.html), and pours the next plane under it. In a plane you
  drew yourself, cut it yourself; the message names the line.
- [`TraceTemp`](#mlin) allows for the opening: the heat goes out to its edges and down to the next plane, so the line runs hotter.

### Swapping one line type for another {#swap-line-type}

Right-click a line and choose **Swap Line Type**, or choose the type from the type field at the top of its parameters dialog. It
turns into another type in place. With several lines selected, the context menu swaps all of them as one undo step; a line that
cannot be swapped is named in **Messages** and the rest still swap.

| | Swaps among |
|---|---|
| Single lines | MLIN, CPWG, CPW, SLIN, GSLIN, COAX, TLIN |
| Pairs side by side | MCLIN, CPWGCLIN, CPWCLIN, SCLIN, GSCLIN |

The instance name, its wiring and its position stay the same, and so do `W`, `S` and `L` &mdash; the impedance
follows from the new line type, and the parameters dialog shows it.

- **To a coplanar type**, the gap is the one measured off the artwork when the line came from
  [Create Schematic from Artwork](artwork-to-schematic.html); otherwise the line's earlier `G`, if it had one;
  otherwise you are asked for it.
- **To TLIN**, `Z` and the angle `E` are what the old line has at the top frequency of the schematic's S-parameter
  sweep, with its loss as `Ac` and `Ad`.
- **From TLIN**, `W` is the line's earlier width when it had one, and otherwise the width that gives `Z` at
  that frequency (Messages says when it was worked out this way). An electrical-form TLIN's `E` becomes a
  length.
- **To or from COAX**, the impedance is what stays: a cable has no width, so `Do`, or `W`, is worked out for the line's own Z0.
- **To a stripline**, the signal layer needs a plane above and below it; on any other layer the swap is refused and
  the line is left as it was.

Nothing is lost: a parameter the new type does not have (CPWG's `G`, a TLIN's `Z`, a layer choice) is kept
with the component, so swapping straight back gives the original line exactly. Each type but COAX takes its substrate
from the technology. An MBEND, MTEE, MCROSS or MTAPER next to a swapped line stays a microstrip
discontinuity, and Messages says so.

### Coupled Microstrip Lines (MCLIN) {#mcline}

{{symbol: mcline}}

A symmetric pair of edge-coupled microstrip lines on the technology's substrate: strip width `W`,
edge-to-edge gap `S` and length `L`. Its pins are CLIN's (1/2 line A, 3/4 line B, 3 beside 1), so a CLIN
in a schematic can be replaced by one without rewiring.

The even- and odd-mode impedances and effective permittivities come from the Kirschning–Jansen
coupled-microstrip equations, with their frequency dispersion and a correction for the strips'
thickness; the two modes keep their own εeff, so the odd mode is faster and the isolation of a coupler
is finite, as on a real board. Conductor, roughness and dielectric loss are MLIN's, per mode. The
published range is W/h and S/h from 0.1 to 10 and εr up to 18; outside it the result is still computed
and the run says it is an extrapolation. On placement `W` starts at the workspace's 50 Ω width and `S`
at the same value.

**Temperature.** It reports `TraceTemp` as an [MLIN](#mlin) does, for its hotter strip. Each strip is a trace with
its own current, warmed also by the other strip's heat through the board. Heat crossing the gap in the copper or the air
is not modelled.

{{table: components/MCLine}}

### N Coupled Microstrip Lines (MCLINN) {#mclinen}

{{symbol: mclinen}}

`N` edge-coupled microstrip strips on the technology's substrate, all of length `L`. Every strip is `W` wide and every
gap `S` unless it states its own: `W[k]` for strip k (strip 1 is the top one) and `S[k]` for the gap below it. In the
Component Parameters window, **+** adds the next strip's pair, starting as `W` and `S`, and **−** removes the last.
Terminals 1 to `N` are the strips' near ends and `N` + 1 to 2`N` their far ends, so strip k runs from k to `N` + k, and
the symbol grows with `N`. Two strips are MCLIN's pair with its pins in that order, not CLIN's.

**Every strip couples to every other.** A strip in an interdigital or combline filter couples to both neighbours at once
and, more weakly, to the strips beyond them, which no chain of coupled pairs can describe. circuitRF solves the
cross-section itself: its 2D field solver gives the strips' capacitance matrix with the substrate and without it, the
second gives the inductance matrix (L = μ₀ε₀·C₀⁻¹), and the line's `N` modes are the eigenvectors of L·C, each with its
own impedance and its own εeff. The terminal network is those modes recombined, the multiconductor-line method of
Tripathi and Lee, in the modal form of Paul's book. Conductor and roughness loss are MLIN's per strip, dielectric loss
its filling-factor form.

**Its limits.** The solve is quasi-static, done once per geometry: there is no dispersion, so each mode keeps its
static εeff and impedance at every frequency, and past a cross-section a tenth of a wavelength across the run says so.
The solver is within about 0.5 % for strips with thickness; strips with `T` = 0 come out up to about 1.2 % low in
impedance, and the run says that too. Against MCLIN on 20 mil RO4350B at 1 GHz, two 1.1 mm strips 0.2 mm apart have
their even and odd impedances within 1.2 % and their S-parameters within 0.008. On placement `W` starts at the
workspace's 50 Ω width and `S` at the same value, as MCLIN's.

It reports `TraceTemp` as [MCLIN](#mcline) does, for its hottest strip, each strip warmed by all the others.

{{table: components/MCLineN}}

**References**

> V. K. Tripathi and H. Lee, "Spectral-Domain Computation of Characteristic Impedances and Multiport Parameters of
> Multiple Coupled Microstrip Lines," *IEEE Transactions on Microwave Theory and Techniques*, vol. 37, no. 1,
> pp. 215–221, January 1989. DOI [10.1109/22.20041](https://doi.org/10.1109/22.20041). The multiport parameters of N
> coupled microstrip lines from their modes.

> C. R. Paul, *Analysis of Multiconductor Transmission Lines*, 2nd ed., Wiley-IEEE Press, 2007.
> DOI [10.1109/9780470547212](https://doi.org/10.1109/9780470547212). The modal decomposition of L·C and the 2N-port
> it gives.

### Broadside-Coupled Microstrip (MBCLIN) {#mbcline}

{{symbol: mbcline}}

BCLIN's broadside pair without the upper ground: strip B is buried in the dielectric `Hb` above the
ground plane, strip A sits `Hs` above it — on the top surface by default (`Hd` empty), or buried too when
`Hd` or the stackup puts dielectric over it — and there is air above. Its pins are CLIN's.

Because the medium is not uniform, the field solver runs twice — with the dielectric and with air — and
each mode gets its own impedance and its own εeff; as with MCLIN the modes travel at different speeds,
which limits the directivity. The two strips are never symmetric here (they sit at different heights),
so the pair is always described by the symmetric average of the two, and the run says how far apart
they are. The cross-section rows and `LayerA`/`LayerB` follow the stackup exactly as BCLIN's do, with the
one ground plane below strip B.

`Hs` can be zero or negative here [as in BCLIN](#bcline-hs), with `O` greater than `W`: at −`T` the pair is [MCLIN](#mclin) with `S` = `O` − `W`. With `Hd`
empty, the dielectric then ends at the bottom of the higher strip.

{{table: components/MBCLine}}

### Microstrip Bend (MBEND) {#mbend}

{{symbol: mbend}}

A right-angle microstrip bend of width `W`, optionally mitred, modelled with its discontinuity rather
than as an ideal corner.

{{table: components/MBend}}

### Microstrip Curve (MCURVE) {#mcurve}

{{symbol: mcurve}}

A radiused (curved) microstrip bend: width `W`, turn `Angle` (counter-clockwise positive, as MBEND's)
and `Radius`, the **centre-line** radius. Where MBEND is a corner with a discontinuity, a curve has no
corner — it is modelled as the line it nearly is, an MLIN of the same width over the effective length
(R − 0.2·W)·|Angle|. The electrical path is a little shorter than the drawn centre line because the
current favours the inner edge.

That rule is published for Radius between 3W and 7W. Outside it the result is still computed and the
run says it is an extrapolation; below 2W a bend is more than a change of length and the run tells you
to EM-simulate it. A radius below W/2 cannot be drawn and is refused. The reference planes are the two
ends of the arc, so an MCURVE butts straight onto an MLIN with no overlap to subtract. In layout it is
drawn with true arc edges, which EM, DRC and the exporters flatten to the technology's own tolerance.

It reports `TraceTemp` as an [MLIN](#mlin) does, along the drawn arc, with its current crowded to the inside edge.

{{table: components/MCurve}}

### Microstrip Mitred Bend (MMITER) {#mmiter}

{{symbol: mmiter}}

A chamfered (mitred) microstrip corner: width `W`, turn `Angle` (counter-clockwise positive, as MBEND's,
anywhere up to 120°) and miter `M`. `M` is the fraction of the corner's outer-to-inner diagonal that
is cut away, measured from the outer corner — the Douville–James definition — so at 90° `M = 0.5` runs
the cut corner to corner across the W×W corner square, and larger values cut deeper. On placement `M`
starts at the Douville–James optimum for the workspace's 50 Ω line, which is the cut that best cancels
the corner's reflection on a right-angle bend; at other angles that same fraction is a reasonable
starting point rather than an optimum.

Electrically the bend is the line it is drawn as — an MLIN of the corner's own centre-line length —
plus a small correction for what the corner does that a straight line would not. That correction comes
from a table characterised with circuitRF's own planar EM over W/h, εr, angle and miter, and is
interpolated in between, so any angle and miter inside the range work, not only 45° and 90°.

The pins sit where the strip is full width again: at 90° with `M` up to 0.5 these are the edges of the
W×W corner square (MBEND's planes); a deeper chamfer moves them out a little, and the extra line is part
of the part. Draw the MLINs either side from the pins. W/h between 0.35 and 7 and εr between 2.2 and 13
are characterised; outside that the result is still computed and the run says it is an extrapolation.
An angle past 120° or a miter deeper than the table covers (0.6 at 45° and below, 0.8 from 90°) is
refused. Conductor thickness enters through the line part only.

{{table: components/MMiter}}

### Microstrip Gap (MGAP) {#mgap}

{{symbol: mgap}}

The end-to-end gap between two microstrip lines of the same width: `W` is the width of the line on each
side and `S` the gap, edge to edge, from one line's end to the other's. Use it wherever a gap is part of
the design — the coupling between the resonators of a gap-coupled filter, an end-coupled feed, or a DC
break in a line — so that the gap is a value you can see, sweep and optimise rather than a distance two
lines happen to be apart. The two terminals are interchangeable.

Electrically the gap is a series capacitance across it and a shunt capacitance from each line end to
ground, from closed-form fits that are stated over 0.5 ≤ W/h ≤ 2, 0.1 ≤ S/W ≤ 1 and 2.5 ≤ εr ≤ 15.
Outside that range the result is still computed and the run says it is an extrapolation. The
capacitances do not change with frequency and carry no loss. Checked against circuitRF's own
electrostatic EM solve on a 0.508 mm, εr 3.66 substrate: up to W/h = 1 the gap's |S21| is within
0.5 dB and its phase within 0.5°; at W/h = 2 the closed form reads the series capacitance 8–14 % low
(|S21| up to 1.3 dB low), and at W/h = 2 with S = W — both ratios at the edge of the range — it reads
it 43 % low, 4.9 dB in |S21|. Where the gap is the design, check it by EM there. `S` must be greater
than zero: a gap of zero is two lines touching, and the simulation refuses it.

In the layout, MGAP draws **no copper**. Its layout is its two pins, `S` apart and each `W` wide, and
the lines placed on either side are the metal — so when the layout is updated from the schematic, the
two line ends land exactly `S` apart. Its two pins are on different nets, so LVS reads the gap as a
designed break, not an open.

{{table: components/MGap}}

### Microstrip T-Junction (MTEE) {#mtee}

{{symbol: mtee}}

A three-port microstrip T-junction. `W1`, `W2` and `W3` are the widths of the three arms, and `L1`,
`L2` and `L3` their lengths from the junction's centre to each pin — the shape the layout draws.

The arms are simulated as microstrip lines, with the junction model between them. The through arms carry
all of `L1` and `L2` and meet at the branch's centre line; the branch carries `L3 − max(W1, W2)/2` and
starts at the through line's edge. When the branch reaches no further than the through line's edge, the tee is
a straight line with pin 3 on it, and it simulates as exactly that — two lines of `L1` and `L2` meeting
at pin 3 — so with pin 3 open it gives the same answer as an MLIN of `L1 + L2`. Any longer branch
brings the junction model in.

A tee with no `L` values (from a file saved before they existed) has its pins at the edges of the copper
the arms share, and the run says its arms are not simulated.

{{table: components/MTee}}

### Microstrip Cross-Junction (MCROSS) {#mcross}

{{symbol: mcross}}

A four-port microstrip cross-junction, with a width (`W1`–`W4`) and a length from the centre
(`L1`–`L4`) per arm. Pins are numbered as on the [MTEE](#mtee): 1 left, 2 right, 3 down, 4 up.

The arms are simulated as microstrip lines with the junction model between them, as for the
[MTEE](#mtee): arms 1 and 2 carry `L − max(W3, W4)/2` of line, arms 3 and 4 `L − max(W1, W2)/2`. When
arms 3 and 4 both stop at the edge of arms 1 and 2, the cross is a straight line — the lines of `L1` and
`L2` with pins 3 and 4 on it — and with those pins open it equals an MLIN of `L1 + L2`. The same holds
the other way round. A cross with no `L` values simulates the junction alone, and says so.

A design saved before 2026-12-18 numbered the arms 1 right, 2 up, 3 left, 4 down. Its crosses keep their
connections, but an unequal `W` or `L` now applies to a different arm.

{{table: components/MCross}}

### Linear Microstrip Taper (MTAPER) {#mtaper}

{{symbol: mtaper}}

A linearly tapered microstrip line running from width `W1` to width `W2` over length `L`.

It reports `TraceTemp` as an [MLIN](#mlin) does; the hottest place is usually at the narrow end.

{{table: components/Mtaper}}

### Klopfenstein Taper (MKLOPF) {#mklopf}

{{symbol: mklopf}}

A Klopfenstein-taper microstrip line — the taper profile that gives the shortest line for a stated
in-band ripple. Specify the two impedances (or the two widths), the maximum reflection `GammaMax`, and
either a length or a 3 dB corner frequency.

It reports `TraceTemp` as [MTAPER](#mtaper) does.

{{table: components/Mklopf}}

### Radial Stub (MRADIAL) {#mradial}

{{symbol: mradial}}

An open stub shaped as a fan: a sector of microstrip whose narrow end is as wide as the line it hangs from (`W`), whose
open arc is `Ro` from the sector's apex, and which opens through `Angle`. With `Sides` = 2 it is a butterfly, a second
sector back to back with the first on the same node. Use it where an open stub has to be a short over a band: the RF
ground at the end of a bias line, or a shunt stub of a low-pass or band-stop filter. Its one terminal is the shunt node,
the middle of the narrow end; hang it on a tee's branch or on the end of a line. It returns through the ground plane.

**How it works.** Between the sector and the plane the wave spreads out from the apex as a cylindrical wave, so the
stub is a line whose impedance falls as the sector widens. Open at the arc, its input impedance is the radial line's
closed form, in Bessel functions of the wave across the sector. It is a short at its first resonance, and because it
widens, that comes at a shorter length than a straight stub's quarter wave, with a broader null. On 20 mil RO4350B, a
60° stub with `W` = 1.1 mm and `Ro` = 8 mm shorts at 3.86 GHz, where its length past the narrow end is two thirds of a
straight line's quarter wave; shunted across a 50 Ω line it holds |S21| below −20 dB from 3.64 to 4.08 GHz.

**What circuitRF computes**, at each frequency:

- the radius at which the sector is as wide as its feed, r_i = `W` / (2·sin(`Angle`/2)). The copper starts there;
- the effective permittivity: the microstrip line model's, dispersion included, for a line as wide as the sector's
  chord at its mean radius;
- the effective radius: the arc moved out by that line's open-end length, the fringing past an open end;
- conductor and dielectric loss, that line's own, carried in the wave.

A butterfly is its two sectors in parallel.

**Limits.** The closed form carries one radial wave. Once the arc is about a guided wavelength long, a feed at the
middle excites the sector's next mode, which it does not carry; the run says so. The microstrip line model's range
applies to the equivalent line and is reported for it: a very wide or very short sector is outside it. The junction
where the feed meets the narrow end is not modelled, and neither is the fringing along the sector's two straight edges:
the impedance level is the sector's own arc width. That moves the stub's slope near its resonance more than where the
resonance falls. A butterfly's two sectors do not see each other in the model.

**In the layout** the stub is one outline: the narrow end on the pin, facing the feed, and the arc a true arc. A
butterfly's pin is between its two sectors and faces across them, so on the end of a line its wings spread to either
side of the line. `Angle` is in degrees, up to 180°; a `Ro` that does not reach past r_i is refused.

It reports `TraceTemp` as an [MLIN](#mlin) does, from its RF current; the hottest place is the narrow end.

{{table: components/MRadial}}

**References**

> S. L. March, "Analyzing Lossy Radial-Line Stubs," *IEEE Transactions on Microwave Theory and Techniques*, vol. 33,
> no. 3, pp. 269–271, March 1985. DOI [10.1109/TMTT.1985.1132997](https://doi.org/10.1109/TMTT.1985.1132997). The
> radial-line closed form and the equivalent line's width.

> F. Giannini, R. Sorrentino and J. Vrba, "Planar Circuit Analysis of Microstrip Radial Stub," *IEEE Transactions on
> Microwave Theory and Techniques*, vol. 32, no. 12, pp. 1652–1655, December 1984.
> DOI [10.1109/TMTT.1984.1132907](https://doi.org/10.1109/TMTT.1984.1132907). The stub as a planar circuit.

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Accurate model for open end effect of microstrip lines,"
> *Electronics Letters*, vol. 17, no. 3, pp. 123–125, February 1981.
> DOI [10.1049/el:19810088](https://doi.org/10.1049/el:19810088). The open-end length the arc is moved out by.

### Drawn Metal (MSHAPE) {#mshape}

{{symbol: mshape}}

Copper you draw: a pad, a launch, a flag, any shape no line model covers. With `Form = "polygon"` it is the closed
outline through its corners; with `Form = "path"` it is a centreline of width `W` through them. The corners are the rows
`X[1]`, `Y[1]`, `X[2]`, `Y[2]`, … and the pins the rows `PinX[k]`, `PinY[k]`, `PinW[k]` (the pin's width) and `PinDir[k]`
(the way it faces, in degrees), all in the part's own frame, the origin where the layout puts the part. Every row is an
expression, so a corner can follow a parameter (`X[2] = Lpad`). It is placed with a 100 µm square and one pin in the
middle of its left edge; **+** in the parameter editor adds a corner, and a pin is added as its four rows.

There is one terminal per `PinX[k]` row, numbered by k, and pin k is port k. In the layout the shape is drawn on
`SignalLayer` (empty: the technology's top conductor) with a pin of `PinW[k]` at each pin.

`Model` says what a circuit simulation does with it. `Model = "open"` leaves its terminals open, which is what a pad at
the end of a line is to a first approximation. `Model = "short"` makes its terminals one node, an ideal junction or the
star pad where several parts meet. `Model = "none"` gives it no circuit model at all: a schematic that holds
one can only be simulated by EM, so a run by circuit models is refused naming it and an optimisation uses `em=direct`.
Write the two words quoted in a netlist, as `Form="polygon"` and `Model="open"`.

It is the drawn copper of the [PCell Designer](pcell-designer.html#mshape), where **Stretch by Parameter** ties corners
to a parameter and a placed copy of the cell shows a drag handle for it. In LVS it is a conductor, as a line is.

{{table: components/MShape}}

### Via (VIA) {#via}

{{symbol: via}}

A plated via changing layers: terminal A lands on `FromLayer`, B on `ToLayer`. Its inductance,
resistance and capacitance are computed from the technology's stackup — the barrel length, the drill it
belongs to, the ground planes it passes and any stub where the drill runs on — so none of them is typed.
Every row may be left empty to follow the technology; the parameter dialog shows the L, R and C that
result. The formulas, where they hold and how they compare with a 3D solve are in
[Vias](vias.html).

{{table: components/Via}}

### Via to Ground (VIAGND) {#viagnd}

{{symbol: via-gnd}}

A via from a pad down to a ground plane — the return of a shunt part, with the pad's capacitance across
it. One pin, on `FromLayer`; the far end is `GroundLayer`. See [Vias](vias.html#shunt) for what it
replaces.

{{table: components/ViaGnd}}

### Bump (BUMP) {#bump}

{{symbol: bump}}

The solder bump, copper pillar or ball that joins a die mounted face down to what it stands on: a series
resistance, and an inductance if you give one. The symbol is a side view: the die on top, the bumps, and the
board below, hatched. The top pin is the die side. Its size and
metal come from the bump type it names, from the technology's **Bumps** tab.

**`L` is zero unless you type one.** Draw the lines on the die and on the board to the center of the bump, and the line models
already hold about as much inductance as the joint has: for a 75 µm pillar 60 µm high between ground bumps 150 µm away, a 3D
solve puts the joint 4 pH *below* the two lines. For the inductance and capacitance of the real arrangement use [BUMPS](#bumps).

`N` is the number of identical bumps in parallel **on one net**: the resistance and inductance are one
bump's divided by `N`. The symbol shows one, two or three bumps for `N` of 1, 2, and 3 or more; the
number itself is printed under it.

**An array of bumps is one `BUMP` for each net it touches**, not one for each bump and not a part with
many pins. A 3 × 3 array on one ground pad is a single `BUMP` with `N = 9`; with the middle bump on an RF pad
it is two, `N = 8` and `N = 1`. **Update Schematic from Layout** makes them and sets `N`.

A die needs no `BUMP` at all: without one its bumps join the nets directly, and LVS says so. See
[Flip Chip, Bumps and Stacks](flip-chip.html).

{{table: components/Bump}}

### Bumps under a Die (BUMPS) {#bumps}

{{symbol: bumps}}

Every bump under one die: the resistance, the coupled inductance and the capacitance of the whole joint, from where the bumps
are. It has two pins for each net, the die's above and the board's below.

1. Place a `BUMPS` in a schematic whose layout has the die mounted on its bumps.
2. Run **Update Schematic from Layout**. It fills `Map`, `Type` and the pins. With more than one die, set `Part` to the one it is under first.
3. Wire the upper pins to the die and the lower ones to the board. **Wire the ground net on both sides**: its bumps are the return.

`Map` is also yours to write: `RF:0,0;GND:-150,0;GND:150,0` is a signal between two grounds, in µm. A third number is that bump's own
diameter. A run warns when the saved layout's bumps are no longer those in the map; `WarnUnsynced` turns that off. LVS compares it as a
`BUMP` on each net, and reports a pin wired to another pin of the die.

**What it assumes.** Lines end under the bumps' centers, and are 1.1 bump diameters wide unless `LineW` says otherwise. `Er` is the
underfill's, 1 for none.

**How good it is.** Compared with 3D solves of bumps in a row, with metal of no loss, in air, at 40 GHz for a 75 µm bump and in proportion for
other sizes, the reflection agrees to a VSWR of 1.011 between the two answers; leaving the joint out gives up to 1.12. That covers a height of 0.35 to
1.8 diameters, a pitch of 1.33 to 3.5 and a line width of 0.6 to 2. Outside it the run warns. Two neighboring signals couple by about
1 pH more in the part than in the solve, for a 75 µm bump: small, but do not read crosstalk through the bumps from it. An underfill, a two-dimensional
array and a ground plane closer than a diameter are extensions of the same formulas, not compared with a solve.

{{table: components/Bumps}}

### Test Point Pad (TESTPAD) {#testpad}

{{symbol: testpad}}

A round test-point pad on an RF line: a pad of diameter `D` on `PadLayer` — by default the lowest signal
conductor, the board's far side — fed either through a via at its centre from `ViaFrom` (`Feed = Via`) or
by a short stub leaving it on one side (`N`, `E`, `S` or `W`, `FeedW` wide). Terminal 1 is the feed — the
via on `ViaFrom`, or the stub's end — and terminal 2 is the pad centre. Leave terminal 2 open for a test
point that is not in use, or continue it to a connector.

The pad loads the line with its capacitance to the nearest plane and the via's inductance, and the two
resonate. The model is an estimate: the pad's capacitance to the nearest plane on each side, as a disc over a
plane, with the dielectrics between combined in series; the via's inductance over its length, with the barrel's
capacitance to each plane it passes. Every inner conductor counts as a plane under the pad unless `ClearLayers`
names it. Messages gives the values and the resonance once per run. Rows that do not apply to the chosen `Feed`
are greyed out in the parameter dialog: `FeedW` through a via, and `ViaFrom`, `Drill`, `InnerPadD` and
`AntipadD` for a side-fed pad.

**Unused pads on the via.** Board CAD usually keeps a pad on every conductor a via passes, joined to nothing,
and each adds capacitance across its antipad. Set `InnerPadD` to their diameter and the model counts them
(and the layout draws them) on every conductor between `ViaFrom` and `PadLayer` that `ClearLayers` does not
name; `AntipadD` is the clearance round the via in each plane (empty: the technology's). Messages gives their
share separately. Removing unused pads at manufacture removes it.

**Cut-outs.** `ClearLayers` names the conductors whose plane gets a round cut-out `ClearD` across under the
pad; the parameter dialog lists the technology's conductors to tick. Where the nearest plane is cut, the pad faces
it over the ring outside the hole and the next plane through the hole, so its capacitance falls as `ClearD`
grows and settles once the hole is a little wider than the pad. `ClearD = 0`, or one no wider than the via's
`AntipadD`, cuts nothing: those planes are modelled as ordinary planes, and Messages says so. In a plane the via
passes, its barrel sees the larger of `ClearD` and `AntipadD`. Cut-outs are not drawn as shapes: a ground pour drawn by Update Layout or Draw Ground Pour cuts them, as it
cuts a via's antipad. On a board whose planes are drawn artwork, right-click the placed pad and choose
[Cut Clearances into Planes](layout-editor.html#cut-clearances).

**An EM port at the centre.** With `Centre = Port` the layout carries an EM port at the pad's centre, an
internal port to ground numbered `PortNum` (empty: the next free number). An EM setup of the board picks it
up from inside the placed part — in 3D as a sheet from the pad to the nearest plane with metal there, through
any cut-out — so the pad can be solved with and without each cut-out before a board is built. See
[Ports a component carries](em-3d.html#component-ports).

{{table: components/TestPad}}

### GSG Probe Pad (GSGPAD) {#gsgpad}

{{symbol: gsgpad}}

A ground-signal-ground probe pad and the microstrip line leaving it, for an RF probe landing on a die or a
board. The signal pad sits between two ground pads at `Pitch` — centre to centre, the probe's own pitch — each
ground pad holding `NVia` vias to the plane in a row along it, and a line `W` wide and `L` long leaves the
signal pad. Terminal 1 is where the probe's signal tip lands, the middle of the signal pad; terminal 2 is the
line's far end. Put the measurement port on terminal 1. In the layout the probe approaches from the side away
from the line.

The model is MLIN: half the signal pad, `PadW` wide and `PadL/2` long, then the line, cascaded. The ground pads
are ideal ground at the probe's tip, which is where a calibrated probe puts its reference; their vias are drawn
but are not part of the circuit. It is a microstrip, never a coplanar line: the ground pads stop at the signal
pad and do not run along the line. The vias are a [Via to Ground](#viagnd)'s, landing on the plane under the
line — on a die, backside vias — with the technology's drill and pad; a ground pad grows longer when its row
of vias needs the room. `NVia = 0` draws no vias, for ground pads grounded some other way.

`W` is set to the 50 Ω width when the part is placed on a technology. `Pitch`, `PadW` and `PadL` are in µm and
are the probe's, so no technology changes them.

{{table: components/GsgPad}}

### Bond Pad (BONDPAD) {#bondpad}

{{symbol: bondpad}}

A rectangle of metal, `W` × `L`, for a bond wire to land on. The symbol follows its shape: `L` runs across, `W` up, and one
side is drawn at most three times a square pad's. Its one terminal is the pad's centre, in the schematic
and in the layout.

**Opening.** With `Opening = Yes` the layout also draws the opening that cuts the covers away over the pad, `Inset`
inside its edge, on each cover's **Opened by** layer in the technology. A cover with no such layer is named in the
placement's messages. `No` leaves the pad covered: it is still a [pad](flip-chip.html#pads), and a bump on it gets a warning.

**StackTo** names a conductor below to draw the pad on too, joined to it over the whole pad by the technology's via
between the two, as a die's bond pad is built. Empty: one metal.

**Wires stay on it.** A [wBond](wbond.html#bond-pads) or 3D wire whose end lands on a bond pad is stuck to it: move the
pad, or the die it is in, and the wire goes with it. The [Passivated Pad](../examples/index.html#ex-passivated-pad) example shows
both.

The model is MLIN: two open stubs `L/2` long from the centre, each with its open end's capacitance. `W` and `L` are in
µm and are kept as placed: no technology resizes them.

{{table: components/BondPad}}

### Package (Package) {#package}

{{symbol: package}}

A device package: what connects a die to the board. Choose its type in `Package`; the symbol, the leads' values and the
land pattern follow it.

Each lead has two pins. The **outside** pin is the board's. The **inside** pin, named with an `i` (`1i`, `G1i`), is where
the bond wire lands. The filled lead at the bottom is the exposed pad or flange, with two pins as well: put the die's ground
on the inside one and the board's ground on the outside one. Draw the die and its wires in the open middle.

Pins are numbered counter-clockwise from the top left. Power packages name theirs: `G` gate, `D` drain, `V` video, `S` the flange.

Each lead is a small inductance with a capacitance to the pad, **estimated** from the package's typical dimensions. Type
`L` or `C` to set every lead, or add `L[k]` and `C[k]` with **+** for pin *k* alone. `0` removes it. A package with no
exposed pad has no capacitance until you state one. Coupling between leads is not included.

**Update Layout** places the land pattern of a surface-mount package, joined at its outside pins. `Density` sets how much
solder its lands allow.

**Flange thickness.** A DFN or QFN is made from one sheet of copper, usually 8 mil (0.2 mm) thick. You can
change the thickness in `Flange`: 8, 10 or 20 mil. *Typical* follows the type. After **Update Layout** the pad and contacts have that thickness in 3D, and a die or a
bond wire stands on top of it.

**Bias leads.** Types with two extra bias or video leads (`-2` in the name) come with those leads bent to run beside the drain. Set `BiasLeads` to *Straight* to
take them out of the package's two ends instead. It changes the land pattern and the 3D body, not `L` and `C`.

**What you draw inside is not on the board.** Every part you can reach from the inside pins, without crossing the package or
ground, is inside it. Update Layout leaves those parts out and says how many, and LVS does the same. A part wired to the inside
*and* to the board is reported with its net: only the leads join the two.

**Bond wires.** Wire a [wBond](#wbond) to the inside pins. In the layout each lead and the pad show a thin outline, the spot a
wire can land on. A foot drawn or dragged near one snaps to it and takes its height, and the status bar names it: *PKG1 G1i*. A
foot can go anywhere else too; turn off geometry snap to place it by hand. To bond to a die, place the die's cell in the layout
over the pad. LVS then compares those wires and that die.

<div class="callout note">
<span class="label">Typical dimensions</span>
<p>Check your part's own drawing. Power packages (TO-248, TO-288, OM-1230 and ceramic) vary most between makers.</p>
</div>

**In a board cutout.** Packages with straight leads go through a hole in the board onto a carrier. Their land pattern draws the
hole and a land for each lead. The flange `S` has no land, because the carrier grounds it: put it on ground. **Update Layout**
says how deep the carrier's pocket is, and warns when the board is too thick for the flange to reach it.

**In 3D.** A layout placed in a 3D view shows its packages' bodies. Under **Package bodies** in its properties: *Shown* draws
them and leaves them out of a solve, *In solve* solves them too, *Hidden* does neither. With *In solve*, set `L` and `C` to 0 on
the schematic, or the leads count twice.

Bond wires stand on the body's own leads and pad. Solving them needs *In solve*.

**Dies.** A die placed in the layout inside a package stands on the pad or flange in 3D, with the thickness its own technology states.
Where two dies overlap, the one in front stands on the other: **Edit ▸ Bring to Front** and **Send to Back** in the layout editor set
which. A package with no pad under the die leaves it at the board's height.

{{table: components/Package}}

### Wirebond (wBond) {#wbond}

{{symbol: wbond}}

A wirebond design placed as a single component. Its symbol is **generated from the design it carries**
— two pins per wire array plus a `REF` pin — so both the pin count and the pin names are properties of
that design rather than of the component type. The wires themselves are drawn in the **layout** view,
not here.

<div class="callout note">
<span class="label">wBond has its own chapter</span>
<p>The geometry, loop height and span, the inductance and capacitance models, the 3D kernel, DXF
interchange and Touchstone export are in <b><a href="wbond.html">wBond</a></b>. The two parameters
most often left wrong — <code>IncludeCapacitance</code> and <code>er</code> — are explained there.</p>
</div>

**Landing**, one row an array in the parameters, says what each end of its wires stands on. Set **Die or chip** for feet on a die or a chip capacitor: the current's
path down through the part is then counted, which is a tenth to a quarter of a short row's inductance and most of the coupling between a gate and a drain row.
Set **Line or lead** for the others. *Not stated* adds nothing. [What it does, with numbers](wbond.html#landing).

{{table: components/WBond}}

## Dividers and couplers {#dividers}

Each part here is one RF topology, placed as one component and stated by what you specify rather than by its geometry:
the port impedance and the centre frequency, a coupler's coupling, a delay line's electrical length or a pad's
attenuation. There are twelve: the Wilkinson divider, the branch-line and rat-race hybrids, the Gysel, Bagley polygon
and tee dividers, the coupled-line coupler, the interdigitated coupler, the coupled-line balun, the Schiffman phase
shifter, the delay line, and the resistive attenuator and splitter.
circuitRF works out the lines on the workspace technology's substrate, the same way every time, and the layout draws
exactly the pieces the circuit model simulates, so the schematic, the layout, LVS and EM all read the same few numbers.
The parameters panel shows what the specs come out to — the widths, gaps and lengths, and a ring's radius — as values
you read, not type. A lumped part the topology needs, such as a Wilkinson divider's
isolation resistor, is not inside the component: it is an ordinary part on two of its pins, with its own land pattern,
so it reaches the layout, LVS and the bill of materials as itself.

<a id="sites"></a>**Sites.** A lumped part a component needs has a *site*: a pair of its pins (a series site) or one pin to
ground (a shunt site), filled by an ordinary part — on a board an SMT resistor, inductor or capacitor, on a die a TFR,
MIMCAP or SPIRAL, and for a ground or a crossover a VIAGND, a bond wire or an AIRBRIDGE. The parameters panel lists
every site with the value the design wants there and, where the part sets it, the span between its pins. **Place Site
Parts**, on the component's context menu and under that list, puts a part of that value on each empty site, wired to its
pins, as one step you can undo; it leaves a jumper (a bond wire or air bridge) and a balun's load for you. The Gysel
divider's resistors, the coupled-line rat-race's vias and the coupled-line coupler's capacitors and jumpers have no
site: place them by hand, as on any pin. Where the span is a parameter (`Gap` on MWPD, MCBL, MLAD and MRPAD, and on
MBLC and MRRC when lumped), it is a length by default; give the component a `Footprint`, in the same
spelling a resistor's takes, and the span becomes that land's instead, for the run, the layout and LVS alike. The part on
the site must then have the same footprint: **Update Layout from Schematic** reports one that does not fit, and LVS
names the site and both footprints. A coupled array's sites are to ground and have no span, so its `Footprint` only
chooses its capacitors' land.

<a id="lumped"></a>**Lumped realisations.** The Wilkinson divider, the two hybrids and the balun also come lumped:
`Realization` = `Lumped` replaces each quarter-wave line by the inductors and capacitors that equal it at `F`, and every
one of them, with the divider's resistor, is a site. The component's own copper is then only the short lines that join
the sites, one `Z0` line width wide, laid out so that every series site's two pins face each other across `Gap` (or the
`Footprint`'s span) and every part to ground stands on a pin of its own, named `G…`. Its terminals are the ports and the
sites' pins, and the parameters panel lists every value. Choose it below about a tenth of the frequency where a quarter
wave fits comfortably, or on a die, where a quarter wave is too long to draw: it is a few millimetres across where the
lines would be centimetres. The values are exact at `F` with the joining lines left out; the lines are in the model,
and on 20 mil RO4350B at 500 MHz, with 0402 spans, they leave every port's match and the isolation below −15 dB and the
split within 0.5 dB of 3 dB. The branch-line, with four parts at each corner, is the most affected: −19.7 dB, and
2.86 and 3.38 dB. Its band is
narrower than the lines': like them it is exact at `F` only, and its lumped elements depart from the lines' behaviour
away from it. On a die, put a TFR, SPIRAL or MIMCAP on each site; the parts are not sized for the values for you yet.

### Wilkinson Divider (MWPD) {#mwpd}

{{symbol: mwpd}}

An in-phase two-way power divider on microstrip. Power into terminal 1 divides equally between terminals 2 and 3, which
leave in phase, matched and isolated from each other at the centre frequency `F`; `K` makes the split unequal and `N` adds
sections for a wider band ([below](#mwpd-unequal)). It works the other way
round as a combiner. `R2` and `R3` are the ends of the two arms beside outputs 2 and 3: place a resistor of 2·`Z0` on
them (dropped on the symbol's R2–R3 pins it needs no wire) and give it a land pattern. **Design ▸ Update Layout from
Schematic** lays the resistor across the gap the ring closes on and puts each port on its own pin.

**How it works.** The input meets two arms, each a line of √2·`Z0` a quarter of a wavelength long at `F`. A quarter-wave
line turns the `Z0` load at its far end into (√2·`Z0`)²/`Z0` = 2·`Z0` at the input, and the two arms side by side are
`Z0` again, so the input is matched. Driven from an output, the divider is easiest seen as two halves: with both outputs
driven alike nothing flows through the resistor, and with them driven opposite the resistor's midpoint is a virtual
ground, so each output sees half of it, `Z0`, through its arm — matched, and the power that would have crossed to the
other output is spent in the resistor instead. At `F` the ideal divider has S11 = S22 = S33 = 0, S23 = 0 and
|S21| = |S31| = 1/√2, −3.01 dB.

**What circuitRF derives.** Every number below is recomputed from `Z0` and `F` on the technology's substrate, by the one
function the model and the layout share:

- the arm width, for √2·`Z0`, and the port line's width, for `Z0`, each from the microstrip line model's own impedance at
  `F`;
- the quarter wavelength, `c₀ / (4·F·√εeff)`, with εeff the arm's effective permittivity at `F`, including dispersion;
- the ring. The arms leave an input tee, turn 180° and come back facing each other across `Gap`; each ends in an output tee
  whose branch is terminal 2 or 3. A quarter wave is measured between the tees' reference planes: the straight run on the
  input tee plus the bend's effective length, π·(R − 0.2·W), which fixes the bend's centre-line radius R;
- the isolation resistance, 2·`Z0`, which the readout states. The resistor itself is yours.

Each terminal is one port-line width of `Z0` line beyond its tee, so a port lands on a line rather than in a junction's
fringing field.

**The model** is the MTEE and MCURVE parts the layout draws, stamped together and reduced to the five terminals. It
therefore has their limits, and says so in Messages: MTEE's junction formulas are calibrated on alumina (εr 9.9) and on
W/h from 0.5 to 2, and MCURVE's length rule is stated for bend radii of 3 to 7 widths. A ring at low frequency is larger
than that, where the bend's correction is a few per cent of a length that is right to first order. A specification the
substrate cannot build is refused by name: an impedance no width reaches, or a quarter wave too short to make a ring
(too high an `F`, or too wide a `Gap`).

**The divider is narrowband.** Its match and isolation are exact at `F` only. On the example board (20 mil RO4350B,
2.4 GHz) the circuit model keeps |S11| and |S23| below −20 dB from about 2.0 to 2.8 GHz.

**In EM.** Name the resistor as a component port. The ring joins `R2` to `R3` the long way round, so the resistor's two
pads lie on one piece of copper and its port closes a loop ([A part across a loop](em-setup.html#component-port-loop)).
At RF that is an ordinary port, and closing it with the 100 Ω gives the isolation. The run warns that the port's 0 Hz row
reads the ring's copper. The [Dividers and Couplers](../examples/dividers-and-couplers/index.html) example runs it on
Planar MoM, EMerge and Palace.

`Gap` is the span of the resistor's pins, 1.35 mm for an 0402 at nominal density. Change it with the land pattern, or
let the land pattern set it:

| Parameter | What it is |
|---|---|
| `Footprint` | Optional. The resistor's land, `smt:<case>[@density]` or a cell, as a resistor's own `Footprint` is spelt. When set, every resistor site's span is that land's (where a line meets each pad's outer edge) and `Gap` is not used; the resistors on R2–R3 (and R2_k–R3_k) must have the same footprint ([Sites](#sites)). |

#### Unequal split: `K` {#mwpd-unequal}

`K` sets how the power divides: port 3 takes K² times what port 2 takes. `K` = 1 is the equal split; `K` = 1.4142 sends
twice the power to port 3, 3.01 dB more; a `K` below 1 favours port 2 the same way.

**How it works.** The resistor must carry nothing when the divider is driven from terminal 1, so the two arms' far ends
have to sit at the same voltage while delivering different powers. A power P into a resistance R is V²/R, so the two ends
are made to look like different resistances: K·`Z0` at port 2's end and `Z0`/K at port 3's. With P3 = K²·P2 the two
voltages are then equal. Each arm is a quarter wave that turns its end's resistance into what the input needs to divide
in that ratio, which gives arms of `Z0`·√(K(1 + K²)) to port 2 and `Z0`·√((1 + K²)/K³) to port 3, and each output then
needs a quarter-wave transformer of `Z0`·√K or `Z0`/√K to bring its end back to `Z0`. Driven from the outputs, the
isolation resistor that matches them and spends the cross-coupled power is `Z0`·(K + 1/K), 2·`Z0` at K = 1.

**What circuitRF derives** on top of the equal split: the two arms' impedances and widths, the two transformers', each
line's quarter wave, and the resistor. The two arms have different effective permittivities, so their quarter waves are
different lengths; both curve on one radius, so the input tee's two straight runs differ instead and the resistor's gap
sits a little off the input's line. Each transformer is the branch of its output tee, and the terminal is at its end.

**Limits.** Port 2's arm grows as K^1.5: on 20 mil RO4350B, `K` = 2 already asks for a 158 Ω line, and `K` = 4 for
412 Ω, which no width reaches; a split the board cannot draw is refused (`device.wilkinson.split-unrealisable`), naming
the line. The
unequal split is one section only. At `K` = 1 the transformers would be `Z0` lines that change nothing, so the equal split
leaves them out; a `K` just off 1 puts them in, so its outputs are a quarter wave further from the junction, 90° later.

#### Broadband: `N` sections {#mwpd-sections}

`N` = 2 to 7 cascades that many quarter-wave sections, each with its own isolation resistor, to divide over a band rather
than at one frequency. `Band` is the band's upper edge over its lower, f2/f1, centred on `F` (2, an octave, by default).
The part grows two terminals per section: resistor 1 goes on `R2`–`R3` at the outputs as before, and resistor k on
`R2_k`–`R3_k`, counted from the outputs inward; the readout lists every section and every resistor's value. Dropped on
the symbol's pins, each resistor needs no wire.

**How it works.** Driven from terminal 1, both halves carry the same signal and no resistor carries current, so each half
is simply a chain of quarter waves from 2·`Z0` (half of the input) down to `Z0` (an output). One quarter wave can match
that at one frequency; N of them can keep the reflection small across a band. circuitRF makes it equal-ripple (Chebyshev)
from f1 = 2F/(1 + Band) to f2 = 2F·Band/(1 + Band), with the section impedances symmetric about √2·`Z0`
(z_k·z_(N+1−k) = 2·`Z0`²), so its reflection is exactly zero at N frequencies inside the band. Driven from the outputs
in antiphase, the input junction is a virtual ground and each resistor's midpoint is ground too, so each half is a
shorted chain of the same sections with half of each resistor across it at every junction. The resistors are solved so
that this half is exactly matched at those same N frequencies (N equations, N resistors); there every port is matched
and the outputs are isolated. The one-section divider is the N = 1 case of the same rule.

For an octave, the sections and resistors, from the outputs inward, in units of `Z0`:

| N | Sections | Resistors |
|---|---|---|
| 1 | 1.4142 | 2 |
| 2 | 1.2196, 1.6399 | 4.8428, 1.9539 |
| 3 | 1.1130, 1.4142, 1.7970 | 10.468, 3.9009, 1.9410 |
| 4 | 1.0591, 1.2572, 1.5908, 1.8883 | 21.380, 6.5989, 3.6670, 1.9667 |
| 7 | 1.0089, 1.0568, 1.1863, 1.4142, 1.6859, 1.8924, 1.9823 | 161.45, 29.964, 11.677, 7.0555, 5.2838, 3.8258, 2.0029 |

Two and three sections are solved by a bisection on the first section's impedance; four to seven by the same two
conditions for any N, solved together (a Gauss–Newton step on the transformer's reflection, Newton's method on the
resistors), started from a 10:1 band where the solution is easy to find and carried to the band asked for in 5 % steps.
The general solve gives the two- and three-section numbers too, to eleven places. The resistor at the outputs grows
quickly with N: at an octave it is 21·`Z0` for four sections and 161·`Z0` for seven, where it does little, and the one
nearest the input stays near 2·`Z0`.

**Layout.** The ring is the section next to the input. Each further section is a pair of straight lines run on from the
ring's output tees, one each side of the gap's centre line, with a tee at every junction whose short branch reaches the
gap's edge, so every resistor lands across the gap at its own junction as the first one does on the ring.

**Limits.** The pair of lines run side by side about `Gap` apart, and the model treats them as separate lines: their
coupling to each other is not in it. EM includes it; on the example board the EM isolation follows the model's to a few
dB, so there it is small, but a narrow `Gap` on a thick substrate couples more. The tees at the junctions are MTEE's
model, with its limits. `N` sets the number of terminals, so it must be a plain number, not an expression or a swept
variable; above 7, a `Band` not above 1 (or under 1.1 with four or more sections, where the resistors' equations become
dependent), or a `K` other than 1 with more than one section is refused by name.

On the example board, the two-section divider keeps |S11| below −20 dB from 1.31 to 3.22 GHz and |S23| from 1.31 to
3.36 GHz, a 2.5:1 band, where one section does from 1.98 to 2.85 GHz and from 1.92 to 2.77 GHz, 1.4:1. It pays for it with
a quarter wave more line, 0.09 dB more loss at `F`, and a shallower null at `F` itself (|S11| −26 dB rather than −48).

#### Corners: `Corner` {#mwpd-corner}

`Corner` says how the ring turns. `Curve`, the default, is the 180° bends described above. `Miter` and `Square` draw
the ring as a rectangle instead: each arm rises from the input tee, turns 90°, runs across, turns again and comes back
to its output tee. A `Miter` corner is an [MMITER](#mmiter) at its usual chamfer, the Douville–James optimum for the
arm's W/h; a `Square` corner is an [MBEND](#mbend) with no chamfer.

**What circuitRF derives.** A corner has an electrical length of its own, and circuitRF takes it from the corner's own
model at `F` on the substrate (its phase between two lines of the arm's impedance) and shortens the straight runs by it,
so each arm is still a quarter wave at `F` between the tees' reference planes, corners included. On the example board
at 2.4 GHz a mitred corner stands for 0.57 mm of the arm; left in, the two corners would make each arm 6 % long and lift
|S11| at `F` from −52 dB to −30 dB. The rectangle is as tall as the curved ring, so its two arms stay a ring's width
apart: the model does not include coupling between them, and a flatter rectangle would run them side by side. Both arms
span one width between the tees; with `K` ≠ 1 the arm that needs more line takes up the difference in its rise and
fall, so the gap stays on the input's line. Every `K` and `N` works with either corner,
and the parameters panel shows each arm's runs and what one corner stands for.

**When to choose it.** Choose a corner when the layout wants a rectilinear outline: to sit on a placement grid, to run
lines alongside it, or to pack several parts close together. Prefer `Miter`: on the example board the mitred divider is
matched and isolated at `F` as well as the curved one (|S11| −52 dB against −48, |S23| −36 dB for both), while square
corners reflect, from the excess capacitance an unchamfered corner carries, and hold |S11| at −29 dB. Use `Square`
where the board's rules or its fabrication call for edges on the grid alone.

#### Lumped: `Realization` {#mwpd-lumped}

`Realization` = `Lumped` makes the [lumped divider](#lumped): each √2·`Z0` arm becomes a network that equals the quarter
wave at `F`, and `Arm` chooses which:

- `Pi`, the default: a series inductor L = √2·`Z0`/ω between two capacitors to ground of C = 1/(ω·√2·`Z0`), with ω = 2π·`F`.
  The two arms' capacitors at the input add, so the input has one of 2·C on `G1` and each output one of C, on `G2` and
  `G3`. The arms' inductors go across `L1a`–`L1b` and `L2a`–`L2b`;
- `Tee`: two series inductors of the same L about one capacitor to ground of the same C: `L1a`–`L1b` and `L2a`–`L2b` on the
  arm to 2 with its capacitor on `G1`, `L3a`–`L3b` and `L4a`–`L4b` on the arm to 3 with its capacitor on `G2`.

The isolation resistor, 2·`Z0`, stays on `R2`–`R3`, across the gap between the outputs' junctions. A π uses two inductors
where a T uses four, so it is the usual choice where inductors are the lossy parts. The lumped divider is the equal split
in one section: `K` other than 1 or `N` other than 1 with `Lumped` is refused.

| Parameter | What it is |
|---|---|
| `Realization` | `Distributed` (the default): the quarter-wave ring above. `Lumped`: the lumped divider; the terminals become 1, 2, 3, `R2`, `R3`, the inductors' pins and the `G` pins. |
| `Arm` | With `Lumped`: `Pi` or `Tee`, what stands in for each arm. |

#### More than two ways {#mwpd-nway}

Wilkinson's paper divides N ways at once: N quarter-wave arms of √N·`Z0` from the input, and a resistor of `Z0` from each
arm's end to one common point. MWPD does not draw it, because for three ways or more it cannot be drawn on one layer.
Every output's line has to leave the divider for its port, so count the board's edge as one more node: the input, the
resistors' common point and the edge are each joined to every one of the outputs. With three outputs that is the
three-by-three "utility" graph, which no drawing in a plane makes without a crossing; a real N-way divider needs an air
bridge, a second layer or a resistor laid over a line. The two-way divider's version of that graph is planar, which is
why its ring closes across one gap.

The planar answer is a tree of two-way dividers: 4 ways is three MWPDs, and the
[Dividers and Couplers](../examples/dividers-and-couplers/index.html) example draws one. Three equal ways is an
unequal MWPD with `K` = 1.4142, which sends a third to port 2 and two thirds to port 3, followed by an equal MWPD on
port 3, and on port 2 a line as long as that divider if the three outputs must be in phase.

{{table: components/Mwpd}}

**References**

> E. J. Wilkinson, "An N-Way Hybrid Power Divider," *IRE Transactions on Microwave Theory and Techniques*, vol. 8,
> no. 1, pp. 116–118, January 1960. DOI [10.1109/TMTT.1960.1124668](https://doi.org/10.1109/TMTT.1960.1124668).

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012, §7.3. A book, with no DOI:
> [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

> L. I. Parad and R. L. Moynihan, "Split-Tee Power Divider," *IEEE Transactions on Microwave Theory and Techniques*,
> vol. 13, no. 1, pp. 91–95, January 1965. DOI [10.1109/TMTT.1965.1125934](https://doi.org/10.1109/TMTT.1965.1125934).
> The unequal split.

> S. B. Cohn, "A Class of Broadband Three-Port TEM-Mode Hybrids," *IEEE Transactions on Microwave Theory and
> Techniques*, vol. 16, no. 2, pp. 110–116, February 1968.
> DOI [10.1109/TMTT.1968.1126617](https://doi.org/10.1109/TMTT.1968.1126617). The multi-section divider.

> R. J. P. Douville and D. S. James, "Experimental Study of Symmetric Microstrip Bends and Their Compensation," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 26, no. 3, pp. 175–182, March 1978.
> DOI [10.1109/TMTT.1978.1129340](https://doi.org/10.1109/TMTT.1978.1129340). The mitred corner's chamfer.

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Measurement and Computer-Aided Modeling of Microstrip
> Discontinuities by an Improved Resonator Method," *1983 IEEE MTT-S International Microwave Symposium Digest*,
> pp. 495–497. DOI [10.1109/MWSYM.1983.1130959](https://doi.org/10.1109/MWSYM.1983.1130959). The square corner's model.

> E. Hammerstad and Ø. Jensen, "Accurate Models for Microstrip Computer-Aided Design," *1980 IEEE MTT-S International
> Microwave Symposium Digest*, pp. 407–409. DOI [10.1109/MWSYM.1980.1124303](https://doi.org/10.1109/MWSYM.1980.1124303).

> M. Kirschning and R. H. Jansen, "Accurate model for effective dielectric constant of microstrip with validity up to
> millimetre-wave frequencies," *Electronics Letters*, vol. 18, no. 6, pp. 272–273, 1982.
> DOI [10.1049/el:19820186](https://doi.org/10.1049/el:19820186).

The lumped divider's arms are each line's π or T equivalent at one frequency, a textbook result (Pozar, above), with
Wilkinson's resistor.

### Branch-Line Hybrid (MBLC) {#mblc}

{{symbol: mblc}}

A 3 dB quadrature (90°) hybrid on microstrip, in one to four sections. Two through lines, 1–2 and 4–3, are joined by
quarter-wave shunt arms. Power into terminal 1 divides equally between terminal 2 (through) and terminal 3 (coupled),
which leave a quarter period apart, 3 behind 2; terminal 4 is isolated and every terminal is matched at the centre
frequency `F`. The coupler is symmetric, so any terminal can be the input, with the other three taking the same roles
around the ring.

**How it works.** The coupler is a mirror image of itself across the line midway between the two through lines, so a
drive at terminal 1 can be split into an even half (1 and 4 driven alike) and an odd half (driven opposite). In the even
half the midline is an open circuit, in the odd half a short, and each shunt arm becomes an eighth-wave stub, open or
shorted, on a single through line. Each half is then a two-port that can be solved on its own, and the four
S-parameters are the halves' sums and differences: S11 and S41 come from the two reflections, S21 and S31 from the two
transmissions. With one section — series arms of `Z0`/√2 and shunt arms of `Z0`, all a quarter wave long — both halves
are matched at `F`, and they transmit with equal magnitude and a quarter period apart: S11 = S41 = 0, S21 = −j/√2 and
S31 = −1/√2, so |S21| = |S31| = −3.01 dB with 3 lagging 2 by 90°.

Two sections, three shunt arms, give a wider band. Normalise each arm's admittance to the ports' (t for the series arms,
a for the two outer shunt arms, b for the middle one): the halves are matched and the fourth terminal isolated when
b = 2·a·t² / (1 + a²), and the split is 3 dB when b / t² = 1/√2. circuitRF keeps the series arms at `Z0` (t = 1), which
gives a = √2 − 1 and b = 1/√2: outer shunt arms of (1 + √2)·`Z0` and a middle one of √2·`Z0`, 120.7 Ω and 70.7 Ω in a
50 Ω system. At `F` it is matched, isolated and split 3 dB, the through port now half a period behind the input and
3 again a quarter period behind 2.

Three and four sections keep the series arms at `Z0` too, and solve the shunt arms from the same two conditions at `F`.
At `F` each half is a chain of quarter waves with an eighth-wave open (or shorted) stub at every junction, and its ABCD
matrix has A = D; the half is matched when B = C, and the split is 3 dB in quadrature when |B| = 1/√2. Three sections,
four shunt arms a, b, b, a, have a closed form: b = √(1 − 1/√2) and a = √2·b·(√(1 + 1/√2) − 1), shunt arms of
4.26·`Z0` and 1.85·`Z0`, 213 Ω and 92.4 Ω in a 50 Ω system. Four sections, five shunt arms, leave one value free once
both conditions hold; circuitRF sets the middle arm so the match is flat at `F` as well as exact, which gives shunt arms
of 7.40·`Z0`, 2.55·`Z0` and 1.99·`Z0` from the outside in.

**The outer arms are the limit.** Each section added widens the band and raises the outer arms' impedance. 213 Ω on
20 mil RO4350B is a line 1.3 µm wide, which the line model accepts and no board draws, and whose conductor loss takes
1 dB of the split; on 60 mil PTFE (εr 2.2) it is 70 µm, and there the three-section coupler is matched and isolated to
−43 dB at `F`. Four sections' 7.40·`Z0` is 370 Ω in a 50 Ω system, outside the line model on both boards and refused
by name; in a 35 Ω system on the PTFE board it is 259 Ω and 11 µm wide.

**What circuitRF derives** from `Z0`, `F` and `N` on the technology's substrate, by the one function the model and the
layout share:

- each arm's width, from the microstrip line model's own impedance at `F`, and the ports' `Z0` width;
- each arm's length, a quarter of a guide wavelength at `F`, `c₀ / (4·F·√εeff)` with εeff the arm's own effective
  permittivity at `F`, including dispersion, measured between the reference planes of the two MTEEs it joins: a through
  arm from half the branch's width, a shunt arm from half the wider through arm's;
- with two sections, one span for all three shunt arms, since both through lines are straight: each shunt arm takes the
  mean of the arms' quarter waves, about 1.5 % from its own on the example board.

Each terminal is one port-line width of `Z0` line beyond its tee, in line with the through line, and each tee carries one
port-line width of its shunt arm before the arm's own line begins, so the circuit model includes the junction. The
parameters panel shows each arm's width, impedance and length.

**The model** is the MTEE and MLIN parts the layout draws, stamped together and reduced to the four terminals, with their
limits, which it reports in Messages: MTEE's junction formulas are calibrated on alumina (εr 9.9), on W/h from 0.5 to 2
and on a branch of 25 to 100 Ω, and the two-section coupler's 120.7 Ω outer arms are outside the last. The junctions'
own reactance moves the best match a little below `F`: 2.36 GHz for `F` = 2.4 GHz on the example board, where |S11| is
still −30 dB at `F`. A specification the substrate cannot build is refused by name: an impedance no width reaches, an arm
too short to leave each tee its stub (a high `F`), or `N` other than 1 to 4.

**The coupler is narrowband.** On the example board (20 mil RO4350B, 2.4 GHz) the circuit model keeps |S11| and |S41|
below −20 dB from 2.24 to 2.49 GHz with one section, and from 2.08 to 2.64 GHz with two. The
[Dividers and Couplers](../examples/dividers-and-couplers/index.html) example runs the one-section coupler on Planar MoM,
EMerge and Palace.

**Lumped.** `Realization` = `Lumped` makes the [lumped coupler](#lumped) (Vogel): each arm a π at `F`, a series inductor
of the arm's impedance over ω between two capacitors to ground. The series arms' inductors, `Z0`/(√2·ω), go across
`L1a`–`L1b` (1 to 2) and `L3a`–`L3b` (4 to 3), the shunt arms', `Z0`/ω, across `L2a`–`L2b` (2 to 3) and `L4a`–`L4b`
(1 to 4), and each corner's two capacitors add to one of (1 + √2)/(ω·`Z0`) on `G1` to `G4`. One section only.

| Parameter | What it is |
|---|---|
| `Realization` | `Distributed` (the default): the quarter-wave arms above. `Lumped`: the lumped coupler. |
| `Gap` | With `Lumped`: each series site's span, 1.35 mm by default, an 0402's. A `Footprint` sets it to that land's span ([Sites](#sites)). |

{{table: components/Mblc}}

**References**

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012, §7.5, the quadrature (90°) hybrid. A book, with no DOI:
> [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

> J. Reed and G. J. Wheeler, "A Method of Analysis of Symmetrical Four-Port Networks," *IRE Transactions on Microwave
> Theory and Techniques*, vol. 4, no. 4, pp. 246–252, October 1956.
> DOI [10.1109/TMTT.1956.1125071](https://doi.org/10.1109/TMTT.1956.1125071). The even- and odd-mode method.

> R. Levy and L. F. Lind, "Synthesis of Symmetrical Branch-Guide Directional Couplers," *IEEE Transactions on Microwave
> Theory and Techniques*, vol. 16, no. 2, pp. 80–89, February 1968.
> DOI [10.1109/TMTT.1968.1126612](https://doi.org/10.1109/TMTT.1968.1126612).

> M. Muraguchi, T. Yukitake and Y. Naito, "Optimum Design of 3-dB Branch-Line Couplers Using Microstrip Lines," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 31, no. 8, pp. 674–678, August 1983.
> DOI [10.1109/TMTT.1983.1131568](https://doi.org/10.1109/TMTT.1983.1131568).
> These two are the synthesis of multi-section branch-line couplers that the two- to four-section designs follow. The
> arm impedances used here, with series arms of `Z0`, come from the even/odd conditions under **How it works**, not from
> a table in either paper, and the circuit model checks them: matched, isolated and split 3 dB at `F`.

> R. W. Vogel, "Analysis and Design of Lumped- and Lumped-Distributed-Element Directional Couplers for MIC and MMIC
> Applications," *IEEE Transactions on Microwave Theory and Techniques*, vol. 40, no. 2, pp. 253–262, February 1992.
> DOI [10.1109/22.120097](https://doi.org/10.1109/22.120097). The lumped coupler.

> E. Hammerstad and Ø. Jensen, "Accurate Models for Microstrip Computer-Aided Design," *1980 IEEE MTT-S International
> Microwave Symposium Digest*, pp. 407–409. DOI [10.1109/MWSYM.1980.1124303](https://doi.org/10.1109/MWSYM.1980.1124303).

> M. Kirschning and R. H. Jansen, "Accurate model for effective dielectric constant of microstrip with validity up to
> millimetre-wave frequencies," *Electronics Letters*, vol. 18, no. 6, pp. 272–273, 1982.
> DOI [10.1049/el:19820186](https://doi.org/10.1049/el:19820186).

### Rat-Race Hybrid (MRRC) {#mrrc}

{{symbol: mrrc}}

A 3 dB 180° hybrid on microstrip: a ring with four terminals on it. Terminal 1 is the sum (Σ) port and terminal 4 the
difference (Δ) port; 2 and 3 are the outputs. Power into 1 divides equally between 2 and 3, in phase, and 4 is isolated;
power into 4 divides equally between 2 and 3, half a period apart, and 1 is isolated. Driven at 2 and 3 together it
works the other way round, delivering their sum at 1 and their difference at 4. 2 and 3 are isolated from each other.

**How it works.** The ring is a line of √2·`Z0`, one and a half guide wavelengths round, with the terminals in the order
2, 1, 3, 4 spaced a quarter, a quarter, a quarter and three quarters of a wavelength apart. Seen from terminal 1, each
output is a quarter wave away one way round the ring and five quarters the other, so the two paths arrive in phase and
add; terminal 4 is half a wave away one way and a whole wave the other, so they cancel. From terminal 4 the two outputs
are a quarter wave and three quarters away by their shorter paths, so they leave half a period apart. Each quarter-wave
path of √2·`Z0` turns a `Z0` load into 2·`Z0`, and two of them side by side are `Z0` again, so every terminal is matched.
The same result follows from splitting the ring into even and odd halves about its line of symmetry, as for the
branch-line hybrid. At `F` the ideal hybrid has S21 = S31 = −j/√2, S24 = −S34 = j/√2, and S11, S44, S41 and S23 zero.

**What circuitRF derives** from `Z0` and `F` on the technology's substrate, by the one function the model and the layout
share:

- the ring's width, for √2·`Z0`, and the ports' `Z0` width, from the microstrip line model's own impedance at `F`;
- the quarter wavelength, `c₀ / (4·F·√εeff)` with the ring's effective permittivity at `F`, and every spacing measured
  between the reference planes of the MTEEs on the ring;
- the ring's shape. Its pieces turn only in quarter turns, so the terminals cannot sit 60° apart on a circle: the ring is
  two straight runs joined by two 180° bends, terminals 2, 1 and 3 on one run with their lines leaving the same way and
  terminal 4 on the other. Closing it with one tee on one run against three on the other fixes the bends:
  π·(R − 0.2·W) = λg/4 − W0, with W the ring's width, W0 the ports' and R the bends' centre-line radius.

Each terminal is one port-line width of `Z0` line beyond its tee. The parameters panel shows the widths, the quarter
wavelength and the bends' radius.

**Corners.** `Corner` = `Miter` or `Square` turns each end of the ring on two 90° corners, an MMITER at its usual
chamfer or an MBEND with none, with a straight side between them, so the ring is a rectangle
([as the divider's](#mwpd-corner)). Each end is still λg/4 − W0 of line: the two corners at their own electrical length
at `F`, taken from the corner's model, plus the side, which is that much shorter. On the example board |S11|, |S44|,
|S41| and |S23| stay below −49 dB at `F` with mitred corners (−49 to −51 dB with the bends) and below −42 dB with
square ones.
Choose it for the same reasons as the divider's, `Miter` first.

<a id="mrrc-meander"></a>**Folded: `Meander`.** `Meander` = k, an odd number of turns, folds the three-quarter-wave arm
inside the ring, a compact rat-race in the line of Eccleston and Ong's, who shortened the arms with artificial lines,
and He and Wang's, who meandered them. The three quarter-wave arms make a C: 2 to 1 along the top, 1 to 3 a U-turn, 3 to
4 along the bottom. The long arm closes the C from the inside: a half-turn back in from terminal 4's tee, a meander of k
turns between the top and bottom runs, laid by the same function as a [delay line's](#mdly), and a half-turn out to
terminal 2's tee. Its half-turns' own electrical length at `F` comes out of the meander, so it is still three quarters
of a wavelength, and every turn of it has the same radius, which puts its legs as far from one another as from the runs.
The ring is no taller and about a quarter wave narrower: on the example board the copper, feeds included, is 29.87 ×
13.57 mm with one turn, against 53.11 × 14.24 mm for the curved ring, 54 % of its area, and at `F` the outputs are the
curved ring's to 0.002 dB, the match and the isolation below −49 dB in both, and the in-phase and antiphase outputs
within 0.02° of 0° and 180°, about 0.2° closer than the curved ring's: the folded arm is sized by the line's causal phase
at `F`, the curved ring by its effective permittivity alone. The folded legs are
separate lines in the model, uncoupled to each other and to the runs beside them; the turns are curves only, so `Corner`
must be `Curve`. `Meander` = 0, the default, is the ring above, unchanged.

<a id="mrrc-coupled-line"></a>**Coupled-line: `Form`.** `Form` = `CoupledLine` makes the compact rat-race of March
([10.1109/TMTT.1968.1126693](https://doi.org/10.1109/TMTT.1968.1126693)). The three-quarter-wave arm becomes a coupled
pair a quarter wave long with two diagonal far ends grounded: at `F` that is a 270° line of 2·Ze·Zo/(Ze − Zo), so with
that set to √2·`Z0` it takes the long arm's place at a third of its length, and the ring is a square of the three
quarter-wave arms and the section. `Coupling` (10 dB by default) sets the section's other degree of freedom, March's own
being 3 dB. The section lies along the bottom: terminal 4's tee on one strip's near end, terminal 2's on the other's
far end, and **the two grounded ends are terminals `G2` and `G4`**, G2 inside the ring beside terminal 2's tee and G4
below terminal 4. Place a via to ground (VIAGND) on each, as on the [balun's](#mcbl). The arms go around the other three
sides with a corner each, a quarter-turn curve or an MMITER or MBEND by `Corner`, counted at its own electrical length.

**Not every board builds it.** Whatever the coupling, the section needs 1/Zo − 1/Ze = √2/`Z0`, 0.028 S at 50 Ω. At the
narrowest gap the coupled-line model covers (S/h = 0.1) edge coupling reaches about 0.033 S on 100 µm GaAs, 0.028 S on
25 mil alumina and 0.022 S on 20 mil RO4350B: so a 50 Ω ring builds on GaAs (a 10 dB section of 227 µm strips 11 µm apart
at 10 GHz), and on that board from about 65 Ω up; otherwise the part says so by name, giving the admittance it needs.
At `F` on GaAs, with ideal vias, the match is −52 dB at Σ and −40 dB at Δ, the isolation −49 and −41 dB, and the outputs
within 1.5° of in phase and of 180°. `Meander` must be 0 with this form; `Realization` = `Lumped` takes precedence.

**The model** is the MTEE, MLIN and MCURVE parts the layout draws, stamped together and reduced to the four terminals,
with their limits, which it reports in Messages: MTEE's junction formulas are calibrated on alumina (εr 9.9) and on W/h
from 0.5 to 2, and MCURVE's length rule is stated for bend radii of 3 to 7 widths, a smaller ring than most. A
specification the substrate cannot build is refused by name: an impedance no width reaches, or a quarter wave too short
to leave the bends a radius of one ring width (too high an `F`).

**The hybrid is narrowband.** On the example board (20 mil RO4350B, 2.4 GHz) the circuit model keeps |S11|, |S44|, |S41|
and |S23| below −20 dB from 2.04 to 2.71 GHz. The [Dividers and Couplers](../examples/dividers-and-couplers/index.html)
example runs it on Planar MoM, EMerge and Palace.

**Lumped.** `Realization` = `Lumped` makes the [lumped hybrid](#lumped). The three quarter-wave spacings, 2 to 1, 1 to 3
and 3 to 4, are each a π at `F`: an inductor of √2·`Z0`/ω across `L1a`–`L1b`, `L2a`–`L2b` and `L3a`–`L3b`. The
three-quarter-wave spacing, 4 to 2, is its high-pass dual, which turns the phase the other way, +90° where the line turns
−270°: a capacitor of 1/(ω·√2·`Z0`) across `C1a`–`C1b`. At 1 and at 3 two π ends meet, and their capacitors add to one of
√2/(ω·`Z0`) on `G1` and `G3`. At 2 and at 4 a π's capacitor meets the high-pass section's inductor to ground; the two
resonate at `F`, an open circuit there, and are left out. `Corner` does not apply.

| Parameter | What it is |
|---|---|
| `Realization` | `Distributed` (the default): the ring above. `Lumped`: the lumped hybrid. |
| `Gap` | With `Lumped`: each series site's span, 1.35 mm by default, an 0402's. A `Footprint` sets it to that land's span ([Sites](#sites)). |

{{table: components/Mrrc}}

**References**

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012, §7.8, the 180° hybrid and its ring form. A book, with no
> DOI: [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

> J. Reed and G. J. Wheeler, "A Method of Analysis of Symmetrical Four-Port Networks," *IRE Transactions on Microwave
> Theory and Techniques*, vol. 4, no. 4, pp. 246–252, October 1956.
> DOI [10.1109/TMTT.1956.1125071](https://doi.org/10.1109/TMTT.1956.1125071).

> E. Hammerstad and Ø. Jensen, "Accurate Models for Microstrip Computer-Aided Design," *1980 IEEE MTT-S International
> Microwave Symposium Digest*, pp. 407–409. DOI [10.1109/MWSYM.1980.1124303](https://doi.org/10.1109/MWSYM.1980.1124303).

> M. Kirschning and R. H. Jansen, "Accurate model for effective dielectric constant of microstrip with validity up to
> millimetre-wave frequencies," *Electronics Letters*, vol. 18, no. 6, pp. 272–273, 1982.
> DOI [10.1049/el:19820186](https://doi.org/10.1049/el:19820186).

> K. W. Eccleston and S. H. M. Ong, "Compact Planar Microstripline Branch-Line and Rat-Race Couplers," *IEEE Transactions
> on Microwave Theory and Techniques*, vol. 51, no. 10, pp. 2119–2125, October 2003.
> DOI [10.1109/TMTT.2003.817442](https://doi.org/10.1109/TMTT.2003.817442). Compact rings from artificial lines.

> J. He and B.-Z. Wang, "Compact rat-race ring coupler with meander high-impedance transmission line and port impedance
> matching," *The Journal of Engineering*, vol. 2015, no. 8, pp. 252–254, August 2015.
> DOI [10.1049/joe.2015.0102](https://doi.org/10.1049/joe.2015.0102). A rat-race with meandered arms.

> S. March, "A Wideband Stripline Hybrid Ring," *IEEE Transactions on Microwave Theory and Techniques*, vol. 16, no. 6,
> p. 361, June 1968. DOI [10.1109/TMTT.1968.1126693](https://doi.org/10.1109/TMTT.1968.1126693). The coupled-line ring.

### Gysel Divider (MGPD) {#mgpd}

{{symbol: mgpd}}

An in-phase two-way power divider on microstrip whose isolation resistors go to ground. Power into terminal 1 divides
equally between terminals 2 and 3, in phase, matched and isolated from each other at the centre frequency `F`. `R2` and
`R3` are the isolation nodes beside outputs 2 and 3: **the resistors are not part of the part**. Place a resistor of
`Z0` from each to a via to ground (VIAGND); **Design ▸ Update Layout from Schematic** puts each resistor on its pin and
its via beside the resistor's far pad. Because each resistor has one end grounded, it can be as large as the power it
has to take, sit on its own heat sink, or be a termination off the board on a connector: that is what the divider is
for, combining amplifiers whose imbalance would overheat a Wilkinson's floating resistor.

**How it works.** The ring runs 1, 2, `R2`, `R3`, 3 and back to 1: a quarter wave of √2·`Z0` from the input to each
output, a quarter wave of `Z0` from each output to its isolation node, and a half wave of `Z0`/√2 between the two
isolation nodes. Split it into halves about the line through terminal 1 and the half wave's middle. Driven alike, the
outputs see an open at the half wave's middle; a quarter wave from it each isolation node is a short, so its resistor
carries nothing, and a quarter wave further the isolation arm is an open at the output. Each output then sees only its
input arm, which turns the input's 2·`Z0` half into `Z0`. Driven opposite, terminal 1 and the half wave's middle are
virtual grounds: the input arm and the half line are shorted quarter waves, opens at the output and at the isolation
node, and the output sees its resistor through the isolation arm, `Z0`²/R, which is `Z0` when R = `Z0`. Matched in both
halves, every terminal is matched and the outputs are isolated at `F`. The half wave's impedance does not enter at `F`:
it sets the band, and a lower one widens it (on ideal lines |S11|, |S22| and |S23| stay under −20 dB over ±9 % of `F`
with `Z0`, ±11 % with `Z0`/√2, ±12 % with `Z0`/2); circuitRF takes `Z0`/√2, whose width stays within about twice the
port line's.

**What circuitRF derives** from `Z0` and `F` on the technology's substrate, by the one function the model and the layout
share: the three lines' widths, from the microstrip line model's own impedance at `F`, and their quarter waves in each
line's own effective permittivity at `F`, every spacing measured between the reference planes of the tees on the ring;
and the ring's shape. As the rat-race's, it is two straight runs joined by two 180° bends: 2, 1 and 3 on the upper run
with their lines leaving upward, `R2` and `R3` on the lower run with theirs downward and the half wave between them; each
isolation arm goes round a bend, and the lower run carries the difference in length as a short line at each end.
`Corner` = `Miter` or `Square` turns each end on two 90° corners instead, as [the divider's](#mwpd-corner), the
corners' own electrical length taken out of the side between them. Each terminal is one port-line width of `Z0` line
beyond its tee; at `R2` and `R3` that line is matched by the `Z0` resistor at its end, so it changes nothing.

**The model** is the MTEE, MLIN and MCURVE (or MMITER and MBEND) parts the layout draws, stamped together and reduced to
the five terminals, with their limits, which it reports in Messages. On the example board (20 mil RO4350B, 2.4 GHz) with
50 Ω on `R2` and `R3`, |S11|, |S22| and |S23| are −50, −59 and −52 dB at `F`, the split −3.15 dB each, and all three stay
under −20 dB from 2.11 to 2.65 GHz, with any `Corner`. A specification the substrate cannot build is refused by name: an
impedance no width reaches, or a quarter wave too short to leave the bends a radius of one line width (too high an
`F`).

{{table: components/Mgpd}}

**References**

> U. H. Gysel, "A New N-Way Power Divider/Combiner Suitable for High-Power Applications," *MTT-S International Microwave
> Symposium Digest*, vol. 75, pp. 116–118, 1975. DOI [10.1109/MWSYM.1975.1123301](https://doi.org/10.1109/MWSYM.1975.1123301).
> The topology. The line impedances and resistor used here are derived above from the even and odd halves, and the
> circuit model checks them.

> J. Reed and G. J. Wheeler, "A Method of Analysis of Symmetrical Four-Port Networks," *IRE Transactions on Microwave
> Theory and Techniques*, vol. 4, no. 4, pp. 246–252, October 1956.
> DOI [10.1109/TMTT.1956.1125071](https://doi.org/10.1109/TMTT.1956.1125071). The even- and odd-mode method.

### Bagley Polygon Divider (MBPD) {#mbpd}

{{symbol: mbpd}}

A lossless N-way divider on microstrip with no resistors, for an odd number of outputs, 3 by default. Power into
terminal 1 divides equally among terminals 2 to N + 1, which `N` sets: the pin count follows it. The outputs alternate in
phase: 2, 4, 6 … leave a quarter period behind the input and 3, 5 … half a period from those. Only the input is matched;
the outputs see each other and are not isolated, so it suits feeding equal loads, such as an antenna array's elements,
where a sign can be taken up by the element's orientation or a half-wave line.

**How it works.** The outputs are the corners of a polygon whose sides are half-wave lines of `Z0`, and the input feeds
the middle of the one side that closes it, a quarter wave from the first corner and from the last. A half-wave line repeats
the voltage at one end at the other, inverted, so every corner has the same amplitude and neighbouring corners are
opposite; `N` must be odd so the two ways round from the input agree at every corner. Equal voltages into equal loads
take equal power. The input arms then only have to match: the corners' currents add up to N·V/(2·`Z0`) at the first and
last corners, which a quarter wave of Z_a turns into Z_a²·N/(4·`Z0`) at the input, `Z0` when Z_a = 2·`Z0`/√N: 57.7 Ω for
three ways in a 50 Ω system. The sides' impedance does not enter at `F`; `Z0` gives the widest input match at three
ways (on ideal lines, |S11| under −20 dB over ±17 % of `F`).

**What circuitRF derives** from `Z0`, `F` and `N` on the technology's substrate, by the one function the model and the
layout share: the input arms' and the sides' widths and quarter waves at `F`, every spacing measured between the
reference planes of the tees on the ring, and the ring's shape. It is laid out as the Gysel's: the input on the upper run
between its two nearest corners, the far corners on the lower run, and the side that crosses from one run to the other
round each bend, so the runs come out nearly equal. `Corner` turns the ends on 90° corners, as the divider's does.

**The model** is the MTEE, MLIN and MCURVE (or corner) parts the layout draws, stamped together and reduced to the
terminals. On the example board (20 mil RO4350B, 2.4 GHz) the three-way divider's |S11| is −46 dB at `F` and stays
under −20 dB from 1.95 to 2.73 GHz, and each output takes −4.9 dB; five ways with square corners, −38 dB at `F` and each
output −7.0 dB. A specification the substrate cannot build is refused by name, as is an even `N` or one above 9.

{{table: components/Mbpd}}

**References**

> I. Sakagami, T. Wuren, M. Fujii and M. Tahara, "Compact Multi-Way Power Dividers Similar to the Bagley Polygon,"
> *2007 IEEE/MTT-S International Microwave Symposium*, pp. 419–422, June 2007.
> DOI [10.1109/MWSYM.2007.380477](https://doi.org/10.1109/MWSYM.2007.380477). The analysis of the polygon divider;
> G. Bagley's original design was never published.

### Tee Divider (MTPD) {#mtpd}

{{symbol: mtpd}}

The simplest divider: one tee junction whose two arms are quarter-wave transformers to the outputs. Power into terminal 1
divides between terminals 2 and 3, in phase, port 3 taking `K`² times what port 2 takes. Only the input is matched;
the outputs see each other and are not isolated, as nothing dissipates what one reflects. Choose it where the outputs
are well matched loads and isolation does not matter, or as the junction of a corporate feed.

**How it works.** At the junction the two arms are in parallel, and each must look like the resistance that takes its
share of the power: `Z0`·(1 + K²) towards port 2 and `Z0`·(1 + K²)/K² towards port 3, which together are `Z0`. A
quarter wave of Z_t turns the output's `Z0` into Z_t²/`Z0`, so the transformers are `Z0`·√(1 + K²) to port 2 and
`Z0`·√(1 + K²)/K to port 3: √2·`Z0` each for the equal split.

**What circuitRF derives** from `Z0`, `F` and `K` on the technology's substrate: each transformer's width and its quarter
wave at `F`, from the junction's reference plane to its terminal. The part is that one MTEE: the input on its branch,
one port-line width of `Z0` line from the junction, and the transformers its two through arms.

**The model** is MTEE's, with its limits. On the example board (20 mil RO4350B, 2.4 GHz) |S11| is −29 dB at `F`, the
junction's own reactance moving the best match a little low, and stays under −20 dB from 1.85 to 2.67 GHz; the outputs
see each other at −6 dB.

{{table: components/Mtpd}}

**References**

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012, §7.2, the lossless T-junction divider, and §5.4, the
> quarter-wave transformer. A textbook, with no DOI:
> [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

### Coupled-Line Coupler (MCLC) {#mclc}

{{symbol: mclc}}

A single-section backward-wave directional coupler on microstrip: two edge-coupled strips a quarter wavelength long at
`F`. Power into terminal 1 goes on to the through port, terminal 2, and a fraction of it, `Coupling` dB down, appears at
the coupled port, terminal 3, beside the input; the isolated port, terminal 4, ideally gets none. The coupled wave leaves
90° ahead of the through wave. Its pins are MCLIN's, so the part is an MCLIN whose `W`, `S` and `L` are chosen for you.

**How it works.** A symmetric pair carries two modes: the even mode, both strips at one voltage, and the odd mode, the
strips at opposite voltages, each a line of its own impedance, Ze and Zo. With Ze·Zo = Z0² every port is matched at
every frequency, and at the quarter wave the coupled voltage is c = (Ze − Zo)/(Ze + Zo). So a coupling of C dB, with
c = 10^(−C/20), asks for Ze = Z0·√((1 + c)/(1 − c)) and Zo = Z0·√((1 − c)/(1 + c)).

**What circuitRF derives.** The strip width and gap whose even and odd impedances at `F` are those two, found from the
coupled-line model itself (the Kirschning–Jansen equations MCLIN uses), and the length, `c₀ / (4·F·√εeff)` with εeff
the mean of the two modes' effective permittivities at `F`. The search covers the model's published range, W/h and S/h
from 0.1 to 10: a coupling that would need a narrower gap, or a wider one, is refused by name.

**Microstrip's limit is directivity.** The odd mode has more of its field in the air and travels faster than the even
mode, so the strips cannot be a quarter wave for both. Coupling and match hold at `F`; the isolated port picks up the
difference. On the example board (20 mil RO4350B, 2.4 GHz) the circuit model gives about 11 dB of directivity at 10 dB
coupling and under 5 dB at 20 dB. Tight coupling needs narrow gaps there: 10 dB needs 115 µm, 8 dB 65 µm.

**In EM** the coupling lives in that narrow gap, and the mesh has to resolve it: the
[Dividers and Couplers](../examples/dividers-and-couplers/index.html) example runs the 10 dB coupler on Planar MoM with
its edge mesh on (within 0.25 dB of the model at `F`) and on EMerge and Palace with refined meshes; their coarsest presets
read the coupling several dB too strong.

#### Options: sections, broadside, tandem, compensation {#mclc-options}

Each option is off by default, and with all of them off the coupler is the single section above, to the last digit.
They are one at a time: the coupler refuses two together by name.

| Option | What it builds | Choose it for | Source |
|---|---|---|---|
| `Sections` = 3, 5, 7 or 9, with `Band` | That many quarter-wave pairs in a row, the middle one tightest, so the coupling ripples equally about `Coupling` over `Band` (f2/f1, centred on `F`) | A flat coupling over an octave or more | Cristal and Young, [10.1109/TMTT.1965.1126050](https://doi.org/10.1109/TMTT.1965.1126050) |
| `Broadside` = 1 | One pair on two conductors, one over the other: BCLIN's stripline pair on a stack with a ground above and below, MBCLIN's otherwise | Tight coupling, 3 dB included, that no edge gap reaches | the models of [BCLIN](#bcline) and [MBCLIN](#mbcline) |
| `Tandem` = 1 | Two identical couplers, each of the weaker coupling that adds up to `Coupling`, joined so their couplings add | A broadband 3 dB hybrid from two buildable couplers of 8.34 dB | Shelton, Wolfe and Van Wagoner, *Microwaves*, April 1965 (no DOI); Carpenter, [10.1109/GMTT.1971.1122878](https://doi.org/10.1109/GMTT.1971.1122878) |
| `Compensation` = `Capacitive` | The pair re-synthesised so a capacitor across each coupled end equalises the two modes at `F`; the readout gives its value | Directivity, with a part on 1–3 and on 2–4 | Dydyk, [10.1109/MWSYM.1990.99647](https://doi.org/10.1109/MWSYM.1990.99647), [10.1109/22.769332](https://doi.org/10.1109/22.769332) |
| `Compensation` = `Inductive` | A short narrow line in series at each of the four ends, and a pair a little shorter than a quarter wave | Directivity with no extra parts | Phromloungsri, Chongcheawchamnan and Robertson, [10.1109/TMTT.2006.881026](https://doi.org/10.1109/TMTT.2006.881026) |
| `Compensation` = `Wiggly` | The facing edges drawn as a saw-tooth, so the odd mode's path is longer by the ratio of the two modes' speeds | Directivity with no extra parts or length | Podell, [10.1109/GMTT.1970.1122761](https://doi.org/10.1109/GMTT.1970.1122761) |

**Sections.** With Ze·Zo = Z0² in every section, a coupler of TEM lines is matched and isolated at every frequency, and
its coupled wave is the reflection of the chain of even-mode impedances. circuitRF designs that chain for an equal
ripple of the coupling over the band, the optimum Cristal and Young tabulate, then finds each section's pair as for one
section. The sections are drawn in a row about one gap centre line; where they meet, the strips step in width, and each
strip's step is modelled as a single line's, without the coupling across the gap. On 20 mil RO4350B a 15 dB coupler of three sections, designed for ±0.03 dB over 2:1,
keeps its coupling within 0.23 dB from 1.6 to 3.2 GHz, where one section varies by 1.3 dB. The tightest section is the
middle one, so a tight coupling over a wide band soon needs a gap the board cannot build.

**Broadside.** The two strips are on the signal layer and the conductor directly below it, so the coupling no longer
lives in a narrow gap: on a four-layer board with 2 mil between the top two copper layers, 3 dB needs the strips about
0.12 mm apart sideways. The width and the sideways offset are found from the pair's own field solution, which costs a
few seconds; terminals 3 and 4 are on the lower layer. A technology with no second signal layer next to the signal
layer is refused by name, and so is a coupling tighter than the strips reach one over the other.

**Tandem.** Two couplers of voltage coupling c1 in tandem couple 2·c1·√(1 − c1²): two of 8.34 dB make 3 dB. They are
drawn one above the other, joined around both ends by lines of equal length, so the coupled wave arrives at the through
port 2 and at the coupled port 3, here at the far end, in quadrature. Each joining line encloses one port's lead, which no
flat layout avoids, so each is broken where that lead crosses it: **J1–J2 and J3–J4 are the crossovers**, and each takes
a jumper — a bond wire, an air bridge or an underpass — placed as an ordinary part, as the interdigitated coupler's
fingers are joined. Terminals 1 and 3 have straight leads as long, at `F`, as the bent leads of 2 and 4. On 20 mil
RO4350B a 3 dB tandem splits within 1 dB of even from 1.7 to 2.8 GHz with its outputs 90° apart to within a degree.

**Compensation.** Microstrip's odd mode is faster than its even mode, which is what limits a plain coupler's directivity
(11 dB at 10 dB coupling on the example board). Each form makes the two modes equal electrical lengths at `F` again:

- `Capacitive`: a capacitor C across the gap at each end loads only the odd mode. The pair is a quarter wave in the even
  mode, and C = (cos θo − cos θe) / (2·ω·Zo·sin θo), with θ each mode's electrical length, makes the odd mode one too;
  the pair is re-synthesised so that loaded mode still gives the coupling. Place a capacitor of the readout's value on
  1–3 and on 2–4. On the example board, 0.17 pF lifts the directivity at 10 dB from 11 dB to over 45 dB.
- `Inductive`: a series reactance X at each of the four ends adds more electrical length to the odd mode than to the
  even one; X = Ze·cot θe = Zo·cot θo fixes a pair a little shorter than a quarter wave. Each X is a short line twice
  Z0 in impedance, whose own shunt capacitance is what keeps this short of ideal: 24 dB of directivity on the example
  board.
- `Wiggly`: the facing edges are a saw-tooth about one strip width long per tooth, as deep as makes their path
  √(εeff,e/εeff,o) times the length. **The circuit model is only approximate:** it is the pair's own modes with the
  odd mode's length multiplied by that factor, the correction Podell describes; the teeth also change the odd mode's
  capacitance, which it does not see, and it says so in Messages. EM is the judge of a wiggly coupler.

{{table: components/Mclc}}

**References**

> M. Kirschning and R. H. Jansen, "Accurate Wide-Range Design Equations for the Frequency-Dependent Characteristic of
> Parallel Coupled Microstrip Lines," *IEEE Transactions on Microwave Theory and Techniques*, vol. 32, no. 1, pp. 83–90,
> January 1984. DOI [10.1109/TMTT.1984.1132616](https://doi.org/10.1109/TMTT.1984.1132616); corrections in vol. 33,
> no. 3, p. 288, March 1985, DOI [10.1109/TMTT.1985.1133005](https://doi.org/10.1109/TMTT.1985.1133005). The coupled-line
> model, MCLIN's, the pair is found from.

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012, §7.6, coupled-line directional couplers. A book, with
> no DOI:
> [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

> E. G. Cristal and L. Young, "Theory and Tables of Optimum Symmetrical TEM-Mode Coupled-Transmission-Line Directional
> Couplers," *IEEE Transactions on Microwave Theory and Techniques*, vol. 13, no. 5, pp. 544–558, September 1965.
> DOI [10.1109/TMTT.1965.1126050](https://doi.org/10.1109/TMTT.1965.1126050).

> J. P. Shelton, J. Wolfe and R. C. Van Wagoner, "Tandem Couplers and Phase Shifters for Multi-Octave Bandwidth,"
> *Microwaves*, April 1965. A trade magazine, with no DOI.

> E. Carpenter, "The Virtues of Mixing Tandem and Cascade Coupler Connections," *1971 IEEE G-MTT International
> Microwave Symposium Digest*, pp. 8–9. DOI [10.1109/GMTT.1971.1122878](https://doi.org/10.1109/GMTT.1971.1122878).

> M. Dydyk, "Accurate Design of Microstrip Directional Couplers with Capacitive Compensation," *IEEE MTT-S
> International Microwave Symposium Digest*, 1990, pp. 581–584.
> DOI [10.1109/MWSYM.1990.99647](https://doi.org/10.1109/MWSYM.1990.99647).

> M. Dydyk, "Microstrip Directional Couplers with Ideal Performance via Single-Element Compensation," *IEEE Transactions
> on Microwave Theory and Techniques*, vol. 47, no. 6, pp. 956–964, June 1999.
> DOI [10.1109/22.769332](https://doi.org/10.1109/22.769332).

> R. Phromloungsri, M. Chongcheawchamnan and I. D. Robertson, "Inductively Compensated Parallel Coupled Microstrip Lines
> and Their Applications," *IEEE Transactions on Microwave Theory and Techniques*, vol. 54, no. 9, pp. 3571–3582,
> September 2006. DOI [10.1109/TMTT.2006.881026](https://doi.org/10.1109/TMTT.2006.881026).

> A. Podell, "A High Directivity Microstrip Coupler Technique," *1970 G-MTT International Microwave Symposium*,
> pp. 33–36. DOI [10.1109/GMTT.1970.1122761](https://doi.org/10.1109/GMTT.1970.1122761).

### Interdigitated Coupler (MIDC) {#midc}

{{symbol: midc}}

A four-finger interdigitated quadrature coupler on microstrip — the Lange coupler, unfolded. Four quarter-wave strips lie
side by side; alternate strips are joined at both ends into two conductors, so each conductor couples to the other across
three gaps instead of one and reaches couplings a single pair cannot. Terminals 1 to 4 are as MCLC's: 1 the input and
2 the through port on the top finger, 3 the coupled port and 4 the isolated port on the bottom finger. `J1` to `J4` are
the inner fingers' ends: **the joins are not part of the part**. Place a jumper from each terminal k to Jk — on a board,
a bond wire across the finger between — so the layout, LVS and EM see it as the part it is. Each k–Jk pair is a series
[site](#sites).

**How it works (Ou's equations).** With only neighbouring fingers coupled, every finger has a capacitance to ground and a
mutual capacitance to each neighbour, and both can be read off one pair of adjacent fingers: an outer finger's ground
share is the pair's even-mode admittance 1/Ze, the mutual is half the difference of the odd and even admittances, and a
finger between two others keeps less of the ground share because its neighbours screen it. Adding the fingers of each
conductor, with each conductor at one potential, gives the coupler's own modes:
Ze,N = Ze(Ze + Zo)/(Ze + (N − 1)·Zo) and Zo,N = Zo(Ze + Zo)/(Zo + (N − 1)·Ze), with N = 4 here, and a coupling
(N − 1)(R² − 1)/((N − 1)(R² + 1) + 2R) with R = Ze/Zo. circuitRF inverts that for `Coupling` and Ze,N·Zo,N = `Z0`²,
then finds the adjacent pair's `W` and `S` exactly as MCLC does. The length is a quarter wave in the pair's mean εeff.

**The model** is the pair's own modes, MCLIN's, put through Ou's equations, with each finger carrying its own share of
each mode: an ideal jumper on each Jk gives Ou's two-conductor coupler exactly, a real jumper carries its finger's
current, and a missing one is a different circuit, which still solves and couples less. Ou's equations are a TEM
picture; the even and odd permittivities are the adjacent pair's, and fingers further apart than neighbours are not
coupled.

**What a board can build.** A 3 dB coupler needs tight gaps. On 20 mil RO4350B at 2.4 GHz it needs fingers 138 µm wide
and 69 µm apart, under common board rules of 75 to 100 µm; 3.5 dB needs 86 µm and 4 dB 105 µm. The part opens at 4 dB
for that reason, splitting about −2.4 dB and −4.2 dB in quadrature. A thinner laminate, or a process with finer gaps,
reaches 3 dB.

**Six or eight fingers.** `Fingers` = 6 or 8 builds that many, with Ou's equations for that N
([10.1109/TMTT.1975.1128534](https://doi.org/10.1109/TMTT.1975.1128534)): more fingers couple more
across a wider gap. Each further pair of inner fingers adds four landings, so the part has 2·N terminals: J(4m + k)
joins terminal k's conductor (k = 1 to 4), by a jumper from terminal k or from the landing beside it. The finger pair's
own impedance rises with N, about N/2 times `Z0` at weak coupling, so on a board six or eight fingers suit a low `Z0` or
a thin substrate: at 50 Ω their fingers are narrower than the coupled-line model's range on 20 mil RO4350B and are
refused, while a 25 Ω six-finger coupler builds 3 dB there.

{{table: components/Midc}}

**References**

> M. Kirschning and R. H. Jansen, "Accurate Wide-Range Design Equations for the Frequency-Dependent Characteristic of
> Parallel Coupled Microstrip Lines," *IEEE Transactions on Microwave Theory and Techniques*, vol. 32, no. 1, pp. 83–90,
> January 1984. DOI [10.1109/TMTT.1984.1132616](https://doi.org/10.1109/TMTT.1984.1132616); corrections in vol. 33,
> no. 3, p. 288, March 1985, DOI [10.1109/TMTT.1985.1133005](https://doi.org/10.1109/TMTT.1985.1133005). The coupled-line
> model, MCLIN's, the pair is found from.

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012, §7.7, the Lange coupler. A book, with no DOI:
> [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

> J. Lange, "Interdigitated Stripline Quadrature Hybrid," *IEEE Transactions on Microwave Theory and Techniques*,
> vol. 17, no. 12, pp. 1150–1151, December 1969. DOI [10.1109/TMTT.1969.1127115](https://doi.org/10.1109/TMTT.1969.1127115).

> W. P. Ou, "Design Equations for an Interdigitated Directional Coupler," *IEEE Transactions on Microwave Theory and
> Techniques*, vol. 23, no. 2, pp. 253–255, February 1975.
> DOI [10.1109/TMTT.1975.1128534](https://doi.org/10.1109/TMTT.1975.1128534).

### Coupled-Line Balun (MCBL) {#mcbl}

{{symbol: mcbl}}

A compensated coupled-line balun on microstrip — the Marchand balun in planar form. It turns the unbalanced signal on
terminal 1 into two outputs of equal amplitude and opposite phase on terminals 2 and 3. Two quarter-wave coupled sections
lie in a row: the input strip runs along both, across a line of length `Gap` between them, to an open end, and each
section's other strip is a balanced output at the middle and grounded at its outer end. `G2` and `G3` are those outer
ends: **the grounds are not part of the part**. Place a via to ground (VIAGND) on each.

**How it works.** At the quarter wave a coupled section's open-circuit impedances reduce to two terms: between the ends
of one strip, (Ze + Zo)/2, and between the far ends of the two strips, (Ze − Zo)/2. Solving the two sections with the
open end and the grounds gives output voltages exactly equal and opposite whatever the loads, so long as they are alike,
and an input impedance 2·(Ze·Zo)² / (ZL·(Ze − Zo)²) with `ZL` on each output. With lines of √(Ze·Zo) = `Z0`, matching
that to `Z0` needs each section to couple c = 1/√(1 + 2·ZL/Z0); circuitRF finds the pair for it as MCLC does.

**`ZL` is the load on each output**, half the balanced load. The match fixes the difference of the two mode admittances,
1/Zo − 1/Ze = √(2/(ZL·Z0)), at whatever impedance level, and edge coupling at a buildable gap only reaches it for high
loads. On 20 mil RO4350B at 2.4 GHz, 50 Ω on each output needs −4.8 dB sections, a gap under the model's 0.1·h, and is
refused; 200 Ω on each output needs −9.5 dB and a 102 µm gap, which is what the part opens at.

**Microstrip's limit is the phase.** The output voltages are exactly opposite only for TEM lines. In microstrip the odd
mode runs faster than the even, neither section is a quarter wave for both, and on the example board the outputs come out
about 16° short of 180°, with their amplitudes within 0.2 dB. A longer `Gap` moves the match off `F`.

`G2` and `G3` are shunt [sites](#sites) for a via each, and outputs 2 and 3 face each other across `Gap`, the site of the
balanced load:

| Parameter | What it is |
|---|---|
| `Footprint` | Optional. The land of a two-pad part across outputs 2 and 3, `smt:<case>[@density]` or a cell. When set, the joining line is that land's span (where a line meets each pad's outer edge) and `Gap` is not used; the part across 2–3 must have the same footprint ([Sites](#sites)). |

**In EM** the [Dividers and Couplers](../examples/dividers-and-couplers/index.html) example runs a balun with vias on
`G2` and `G3` on EMerge and Palace. The Planar solver refuses it: its via-current kernel is validated to a tenth of a
wavelength between vias, and the two grounds sit a balun's length apart.

**Lumped.** `Realization` = `Lumped` makes the balun a lattice of two inductors and two capacitors (Bakalski et al.): an
inductor from 1 to 2 (`L1a`–`L1b`) with a capacitor to ground at 2 (`G2`), and a capacitor from 1 to 3 (`C1a`–`C1b`)
with an inductor to ground at 3 (`G3`). Each inductor is X/ω and each capacitor 1/(ω·X), with X = √(2·`Z0`·`ZL`): at `F`
the outputs are equal and exactly opposite for any equal loads, 90° either side of the input, and with `ZL` on each the
input is `Z0`. Unlike the coupled lines, a lattice reaches any `ZL`, 50 Ω on each output included, and its outputs are
180° apart on any board. `Gap` is then each series site's span.

| Parameter | What it is |
|---|---|
| `Realization` | `Distributed` (the default): the coupled-line balun above. `Lumped`: the lattice. |

{{table: components/Mcbl}}

**References**

> M. Kirschning and R. H. Jansen, "Accurate Wide-Range Design Equations for the Frequency-Dependent Characteristic of
> Parallel Coupled Microstrip Lines," *IEEE Transactions on Microwave Theory and Techniques*, vol. 32, no. 1, pp. 83–90,
> January 1984. DOI [10.1109/TMTT.1984.1132616](https://doi.org/10.1109/TMTT.1984.1132616); corrections in vol. 33,
> no. 3, p. 288, March 1985, DOI [10.1109/TMTT.1985.1133005](https://doi.org/10.1109/TMTT.1985.1133005). The coupled-line
> model, MCLIN's, the pair is found from.

> N. Marchand, "Transmission-Line Conversion Transformers," *Electronics*, vol. 17, no. 12, pp. 142–145, December 1944.
> A trade magazine, with no DOI: [a scan of the issue](https://www.worldradiohistory.com/Archive-Electronics/40s/Electronics-1944-12.pdf).

> K. S. Ang and I. D. Robertson, "Analysis and Design of Impedance-Transforming Planar Marchand Baluns," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 49, no. 2, pp. 402–406, February 2001.
> DOI [10.1109/22.903108](https://doi.org/10.1109/22.903108).

> W. Bakalski, W. Simbürger, H. Knapp, H.-D. Wohlmuth and A. L. Scholtz, "Lumped and Distributed Lattice-Type LC-Baluns,"
> *2002 IEEE MTT-S International Microwave Symposium Digest*, pp. 209–212.
> DOI [10.1109/MWSYM.2002.1011595](https://doi.org/10.1109/MWSYM.2002.1011595). The lumped balun.

### Schiffman Phase Shifter (MSPS) {#msps}

{{symbol: msps}}

A differential phase shifter on microstrip: two separate paths whose phases differ by `Phase` at `F` and stay close to
it over a band. Terminals 1 and 2 are the ends of a C-section, a coupled pair a quarter wave long whose far ends are
joined by a short strap; terminals 3 and 4 are the ends of a reference line. Either end of each path can be its input.

**How it works** (Schiffman). With Ze·Zo = `Z0`² the C-section is matched at every frequency, and its phase φ follows
tan(φ/2) = tan θ/√ρ, with ρ = Ze/Zo and θ its electrical length: 180° at the quarter wave, changing fastest there. The
reference line, k quarter waves long with k = (`Phase` + 180°)/90°, changes at a steady rate, so the difference
kθ − φ is `Phase` at `F` and, for the right ρ, ripples equally about it over the band f2/f1 = `Band`. circuitRF finds
that ρ, then the pair for it as for the coupled-line coupler; 90° over 1.5:1 needs ρ = 2.40 (a 7.7 dB pair, ±0.6°),
over 2:1 ρ = 2.73 (±2.7°), and 90° needs ρ = 2.25 however narrow the band.

**What circuitRF derives.** The pair's width, gap and length — the length is where the C-section's own model, strap
included, is exactly 180° at `F`, so the difference is exactly `Phase` there on the board — and the reference line's
width and length. `Reference` lays the reference line straight (`Straight`, terminal 4 at the far end) or folded back
beneath itself so terminal 4 is beside terminal 3, on a 180° curve (`Curve`) or two corners (`Miter`, `Square`); every
turn counts at its own electrical length. `Meander` folds it once as a [delay line's](#mdly) meander is laid, its pitch
chosen so each leg is the C-section's length: the reference lies under the section as one block, all four terminals in a
column on its left edge, and its phase holds through the turn (the difference is the straight reference's to 0.001° on
the example board). The parameters panel shows ρ, the pair, the reference line and the ripple.

**Microstrip's limit.** Schiffman's design is for TEM lines. In microstrip the odd mode is faster, so the C-section is
not a quarter wave in both modes and its match suffers: on 20 mil RO4350B at 2.4 GHz its return loss at `F` is about
12 dB where TEM lines would be perfect, and the strap adds a little inductance. The phase difference holds to about a
degree over 1.5:1 there. A tight ρ also needs a narrow gap: 90° needs at least 8.3 dB of coupling.

{{table: components/Msps}}

**References**

> B. M. Schiffman, "A New Class of Broad-Band Microwave 90-Degree Phase Shifters," *IRE Transactions on Microwave Theory
> and Techniques*, vol. 6, no. 2, pp. 232–237, April 1958.
> DOI [10.1109/TMTT.1958.1124543](https://doi.org/10.1109/TMTT.1958.1124543).

### Delay Line (MDLY) {#mdly}

{{symbol: mdly}}

A length of microstrip stated by its electrical length: `Theta` at `F`, laid straight, round one corner, or folded into
a meander to fit a smaller space. Use it as a delay, a phase shifter's reference arm, or wherever a line must be a given
phase long at a given frequency. Terminal 1 is where the run starts and terminal 2 where it ends; the line is
reciprocal, so either may be the input.

**What circuitRF derives** from `Z0`, `F` and `Theta` on the technology's substrate:

- the width, for `Z0`, from the microstrip line model's own impedance at `F`;
- `Theta` as a length of that line, by its phase constant at `F`: its effective permittivity's and the phase its loss
  comes with, as the line model stamps it;
- the layout, by `Style`:
  - `Straight`: one line of that length;
  - `Corner`: two equal legs and one 90° corner, a curve of three widths' radius (`Corner` = `Curve`), a mitred corner
    (`Miter`) or a square one (`Square`);
  - `Meander`: `Turns` + 1 equal parallel legs joined by `Turns` 180° turns, `Pitch` apart centre to centre (0: six
    widths, so a half-turn's radius is three widths), stacked to the left of the run's heading from terminal 1
    (`Side` = 1) or to its right (−1). A turn is a half-turn of radius `Pitch`/2, or two corners and the line between
    them. An odd number of turns ends heading back the way the run started.

**The length holds through the corners.** Every corner or turn has its own phase at `F`, taken from its own model, and
the legs are shortened by it, so S21 is −`Theta` at `F` in every style: on the example board within 0.04° for straight,
cornered and meandered runs of 90° to 360°. The parameters panel shows the width, `Theta` as a straight length, the
copper's length along its centre line, its extent and each run in order.

**Legs that couple.** Legs close together couple, which slows the run and moves its phase. With `Coupled` = 0, the
default, they are separate lines in the model and the run says so in Messages when they are under three widths apart
edge to edge. `Coupled` = 1 puts the legs into the model as one section of [N coupled lines](#mclinen), every leg coupled
to every other, over the same copper. On the example board a 360° meander of three half-turns at 2.4 GHz is then 1.3° off
−`Theta` with its legs ten widths apart, 3.2° at four and 6.1° at two; the 1.3° that remains far apart is the
coupled-line section's static permittivity against the single line's dispersive one, and the phase the single line's
loss comes with, which the coupled-line section leaves out. The turns are never coupled to one another.

**The model** is the MLIN, MCURVE, MMITER or MBEND parts the layout draws (and with `Coupled` the coupled-line section),
stamped together and reduced to the two terminals, with their limits, which it reports in Messages: MCURVE's length rule
is stated for radii of 3 to 7 widths, so a meander's half-turns sit inside it at pitches of six to fourteen widths. A
run too short for the turns asked of it, a pitch no wider than the line, or a turn count that is not a whole number is
refused by name.

{{table: components/Mdly}}

**References**

> E. Hammerstad and Ø. Jensen, "Accurate Models for Microstrip Computer-Aided Design," *1980 IEEE MTT-S International
> Microwave Symposium Digest*, pp. 407–409. DOI [10.1109/MWSYM.1980.1124303](https://doi.org/10.1109/MWSYM.1980.1124303).

> M. Kirschning and R. H. Jansen, "Accurate model for effective dielectric constant of microstrip with validity up to
> millimetre-wave frequencies," *Electronics Letters*, vol. 18, no. 6, pp. 272–273, 1982.
> DOI [10.1049/el:19820186](https://doi.org/10.1049/el:19820186). The dispersion `Theta` is measured in.

> V. K. Tripathi and H. Lee, "Spectral-Domain Computation of Characteristic Impedances and Multiport Parameters of
> Multiple Coupled Microstrip Lines," *IEEE Transactions on Microwave Theory and Techniques*, vol. 37, no. 1,
> pp. 215–221, January 1989. DOI [10.1109/22.20041](https://doi.org/10.1109/22.20041). The coupled legs' section.

### Resistive Attenuator and Splitter (MRPAD) {#mrpad}

{{symbol: mrpad}}

A matched resistive pad: an attenuator of `Attenuation` dB between terminals 1 and 2, or a three-port splitter, `Z0` at
every port. It has no lines of its own: every resistor is a [site](#sites), and the part is the short `Z0`-wide lines that
join them, so each resistor is an ordinary part with its own land, as the lumped dividers' are. `Form` chooses the
network; with K = 10^(`Attenuation`/20):

| `Form` | Resistors |
|---|---|
| `Pi` | Z0·(K² − 1)/(2·K) across `R1a`–`R1b`, and Z0·(K + 1)/(K − 1) from each of 1 and 2 to ground. |
| `T` | Z0·(K − 1)/(K + 1) across each of `R1a`–`R1b` and `R2a`–`R2b`, and 2·Z0·K/(K² − 1) from 3 to ground. |
| `BridgedT` | `Z0` across each of `R1a`–`R1b` and `R2a`–`R2b`, Z0·(K − 1) across `R3a`–`R3b`, which bridges them from 1 to 2, and Z0/(K − 1) from 3 to ground. |
| `Wye` | Z0/3 from each of 1, 2 and 3 to the middle, across `R1a`–`R1b`, `R2a`–`R2b` and `R3a`–`R3b`. |
| `Delta` | `Z0` between each two of 1, 2 and 3, across `R1a`–`R1b` (1–2), `R2a`–`R2b` (2–3) and `R3a`–`R3b` (3–1). |

**Terminal 3** is a splitter's third port. On a `T` or `BridgedT` it is the middle node, where the shunt resistor goes
to ground; brought out, it is where a T pad's shunt arm can be returned elsewhere, and the bridged-T and the two
splitters share one set of terminals. The π's shunt resistors sit on 1 and 2 themselves.

**The values** are the textbook matched pads: with each resistor ideal and the joining lines left out, each form is
matched at every port and loses exactly `Attenuation` dB (an attenuator) or 20·log10 2 = 6.02 dB between any two ports
(a splitter, whose loss is fixed by matching all three; `Attenuation` does not apply). A bridged-T keeps its two series
resistors at `Z0` for every loss and changes only the other two, which is why it is the form to tune. The joining lines
are in the model, and add their own small phase and reactance as the frequency rises.

| Parameter | What it is |
|---|---|
| `Footprint` | Optional. The resistors' land, `smt:<case>[@density]` or a cell. When set, each series site's span is that land's and `Gap` is not used ([Sites](#sites)). |

{{table: components/Mrpad}}

**References**

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012. The matched π and T attenuators and the resistive
> divider are textbook results. A book, with no DOI:
> [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

## Planar filters {#planar-filters}

A filter here is one component stated by its **geometry**: the widths, lengths and gaps you or a filter synthesis chose.
Unlike the dividers and couplers above, nothing is derived from a specification, so the part draws and simulates exactly
the numbers it holds, on whichever technology it is placed. The layout draws the pieces the circuit model simulates, and
LVS compares every stored dimension and name. There are three, each one family of filters:

- the [coupled-resonator filter](#mcrc) (MCRC): edge-coupled, zig-zag, hairpin, open-loop, cross-coupled and ring
  bandpass filters, and bandstop and spurline filters;
- the [microstrip ladder](#mlad) (MLAD): an ordered list of lines, gaps, tapers, stubs and lumped parts, which holds the
  stepped-impedance, stub and end-coupled filters, matchers, transformers and LC ladders;
- the [coupled array](#mcla) (MCLA): interdigital, combline and pseudo-interdigital filters.

A ladder's and an array's vias, capacitors and lumped parts are [sites](#sites), which **Place Site Parts** fills as it
does a divider's.

### Coupled-Resonator Filter (MCRC) {#mcrc}

{{symbol: mcrc}}

One part for every coupled-resonator microstrip filter: `N` resonators, each coupled to the next across a gap, between an
input on terminal 1 and an output on terminal 2. Five names choose what it is.

- **`Shape`**, how each resonator is laid out:
  - `Straight`, the parallel-coupled (edge-coupled) filter: each half-wave resonator lies in two halves, the first beside
    the resonator before it and the second beside the one after;
  - `ZigZag`, the same, each resonator folded 90° at its middle, alternately right and left, so the filter runs in steps
    instead of a long diagonal;
  - `Hairpin`, each resonator folded into a U whose arms are `Sa` apart, the U's alternately inverted, neighbouring arms
    coupled;
  - `OpenLoop`, square loops each opened by `Gap` in the middle of one side. `Arrangement` = `Inline` sets them in a row,
    opened alternately at the top and the bottom; `Cross` sets four in a square, loops 1 and 4 cross-coupled across `Sx`,
    as in Hong and Lancaster's quasi-elliptic four-pole filter, with a transmission zero either side of the passband;
  - `Ring`, one ring `L` round, fed across `S1` and `S2` from a short line on either side.
- **`Profile`**: `Uniform`, or `SIR`, a stepped-impedance resonator (Makimoto and Yamashita) whose centre is `Wc` wide over
  `Uc` of its length, for `Straight`, `ZigZag` and `Hairpin`. A narrow centre shortens the resonator and moves its first
  spurious response up; a SIR hairpin is the miniature hairpin. The hairpins are staggered so their wide ends face.
- **`Feed`**: `Coupled`, a strip beside the first and the last resonator, or `Tapped`, a line joined to each, `Tap` along
  it from its midpoint (further out couples more strongly). A tapped filter has no `S1` or `S(N+1)`.
- **`Form`**: `Bandpass`; `Bandstop`, resonators beside a through line, alternately above and below, each coupled over
  its first half (`ZigZag`: the other half folded away) or one arm (`Hairpin`), notching where it is half a wavelength;
  `Spurline`, each resonator a spur cut into a through line `2·W + S` wide by an L-shaped slot `S` wide (Bates), notching
  where the spur is a quarter wavelength in the coupled pair's odd mode.

| Parameter | Meaning |
|---|---|
| `N` | Resonators. A `Ring` is one; the `Cross` loops are four. |
| `W`, `W1`, `W2`, … | Each resonator's width, and the feed strip's beside it; `Wk` gives resonator k its own. Neighbours coupled side by side take one width. |
| `L`, `L1`, `L2`, … | Each resonator's centre-line length, open end to open end, about half a guided wavelength; `Lk` gives resonator k its own. Corners count along the centre line. A loop's is its perimeter less `Gap`, a ring's its circumference. |
| `S1` … `S(N+1)` | `Sk` is resonator k's gap to the resonator or feed before it; `S(N+1)` the output feed's. A bandstop's `Sk` is resonator k's gap to the through line, a spurline's its slot. |
| `S` | Every gap not given its own `Sk`, as `W` and `L` are for `Wk` and `Lk`: switched to four cross-coupled loops, a part takes `S5` from it. |
| `Sa`, `Gap`, `Sx` | The hairpin's arm gap, the loop's opening, the cross-coupling gap. |
| `Tap` | A tapped feed's distance from the end resonator's midpoint. |
| `Wc`, `Uc` | A SIR's centre width and its share of the length. |
| `Coupling` | `Pairs` (the default) or `Full`: what the circuit couples, below. |

**Building it.** Every coupled length is an MCLIN pair, every other run an MLIN, every fold a mitred MMITER corner, a ring
two MCURVEs, a tap an MTEE, a ring's feed and a loop's opening an MGAP, and every free end an open end. Each strip couples
to the neighbour it lies against, which is what the textbook design methods design with; a hairpin's own two arms, strips
further over and the corners are not coupled in the circuit, and an EM run of the artwork has them. A neighbour longer than
the next couples over the shorter one's end; its extra length is a plain line. A combination the part cannot build is
refused by name: a bandstop of straight resonators (coupled along their whole half wave they do not notch), a stepped
profile on a loop, a tap that lands on a corner, and, with `Coupling` = `Pairs`, neighbours of
unequal width coupled side by side.

**`Coupling`.** `Pairs`, the default, couples each strip to the neighbour it lies against as an MCLIN pair, which has one
width. `Full` places every coupled region as one section of the N-line model ([MCLINN](#mclinen)), with every strip its own
width, so neighbours of unequal width build and each width can be the design's. For a hairpin it goes further: every arm
that lies beside others over the same stretch is in one section, so a hairpin's own two arms couple, and so does every arm
beyond its neighbour; for aligned hairpins that is one section of every arm and both feed strips. The artwork is the
same either way. With the arms well apart the two agree closely (on the default board a hairpin filter's band moves by
0.5 % with the arms four widths apart); with the arms close, `Full` has the arms' own coupling that `Pairs` leaves out
(4.4 % higher and 27 % narrower with the arms half a width apart). `Full` still leaves out what is not side by side:
the corners, a cross-coupled square's diagonal, a longer neighbour's overhang. The N-line model is quasi-static and
solves each cross-section once, a few seconds for eight strips.

**Designs.** The part does not synthesise. Textbook designs placed in it land where they were designed: on 20 mil
RO4350B a three-resonator 2.4 GHz filter 10 % wide with 0.5 dB ripple, from Cohn's parallel-coupled method, comes within
1 % of its centre and 6 % of its ripple bandwidth as `Straight`, `ZigZag` and `Hairpin`, and an open-loop design from Hong
and Lancaster's coupling coefficients within 1 % and 5 %. The default values are the `Straight` design. On a 100 µm GaAs
or silicon process the part takes the substrate from the technology like any line.

{{table: components/Mcrc}}

**References**

> S. B. Cohn, "Parallel-Coupled Transmission-Line-Resonator Filters," *IRE Transactions on Microwave Theory and
> Techniques*, vol. 6, no. 2, pp. 223–231, April 1958. DOI [10.1109/TMTT.1958.1124542](https://doi.org/10.1109/TMTT.1958.1124542).

> E. G. Cristal and S. Frankel, "Hairpin-Line and Hybrid Hairpin-Line/Half-Wave Parallel-Coupled-Line Filters," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 20, no. 11, pp. 719–728, November 1972.
> DOI [10.1109/TMTT.1972.1127860](https://doi.org/10.1109/TMTT.1972.1127860).

> M. Makimoto and S. Yamashita, "Bandpass Filters Using Parallel Coupled Stripline Stepped Impedance Resonators," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 28, no. 12, pp. 1413–1417, December 1980.
> DOI [10.1109/TMTT.1980.1130258](https://doi.org/10.1109/TMTT.1980.1130258).

> J.-S. Hong and M. J. Lancaster, "Couplings of Microstrip Square Open-Loop Resonators for Cross-Coupled Planar
> Microwave Filters," *IEEE Transactions on Microwave Theory and Techniques*, vol. 44, no. 11, pp. 2099–2109, 1996.
> DOI [10.1109/22.543968](https://doi.org/10.1109/22.543968).

> R. N. Bates, "Design of Microstrip Spur-Line Band-Stop Filters," *IEE Journal on Microwaves, Optics and Acoustics*,
> vol. 1, no. 6, p. 209, 1977. DOI [10.1049/ij-moa.1977.0029](https://doi.org/10.1049/ij-moa.1977.0029).

> J.-S. Hong and M. J. Lancaster, *Microstrip Filters for RF/Microwave Applications*, Wiley, 2001.
> DOI [10.1002/0471221619](https://doi.org/10.1002/0471221619). Ring resonators, bandstop filters and the coupling-
> coefficient design method.

### Microstrip Ladder (MLAD) {#mlad}

{{symbol: mlad}}

One through line from terminal 1 to terminal 2, built from an ordered list of sections: series lines, gaps and tapers,
shunt stubs at junctions along it (open, shorted, or ending on a radial or butterfly stub), and sites for lumped parts.
One part holds stepped-impedance and stub lowpass filters (the elliptic kind included), radial-stub and butterfly
lowpass filters, shorted-stub bandpass and highpass filters, quarter-wave stub bandstop filters, end-coupled bandpass
filters, DC blocks, single- and double-stub matchers, multi-section quarter-wave transformers, and semi-lumped and
lumped LC ladders. `Sections` is the list; `Z0` is the impedance of the lines the ladder is fed by, `F` the frequency the
readout states each section at, and `Gap` the span a series site leaves for its part.

**The parts and the grounds are not part of the part.** A shorted stub ends on a terminal of its own, and a site's part
goes on terminals of its own: `G1`, `G2`, … in the list's order, one per shorted stub arm, one per shunt site and two per
series site. Place a via to ground (VIAGND) on each shorted stub's terminal, and the site's R, L or C on its terminals:
across the two of a series site, or from a shunt site's one to ground. **Place Site Parts** does both, with the values
the list states. **Design ▸ Update Layout from Schematic** places each via beside its stub's end and lays a series
site's part across the copper's two ends.

**The list.** Sections are separated by `;` and each is `kind(field=value, …)`, in the order they lie from terminal 1:

| Section | Fields | What it is |
|---|---|---|
| `line(W=…, L=…)` | width, length | A series line. |
| `gap(S=…)` | gap | A series end-to-end gap, between two ends of the width the ladder has there. |
| `taper(W1=…, W2=…, L=…)` | the two widths, length | A series linear taper. |
| `stub(W=…, L=…, end=…, side=…)` | width, length; `end` `open` or `short`; `side` `up`, `down` or `both` | A shunt stub at a junction, `L` from the through line's edge to its end. `end=open` and `side=up` unless stated. `both` is a stub on each side, `W` and `L` each. |
| `stub(W=…, L=…, end=radial, Ro=…, angle=…)` | as above; the sector's radius from its apex and its angle in degrees (60 unless stated) | A stub whose end is a radial stub (MRADIAL): a feed `W` wide and `L` long, then a sector whose narrow end is `W`, fanning away from the line. `end=butterfly` is two sectors either side of the feed's end. |
| `site(role=…, value=…, type=…, side=…)` | `R`, `L` or `C`; its value (`3.3pF`, `12nH`, `4.7kOhm`); `series` or `shunt`; for a shunt site `up` or `down` | A place for a lumped part. Series (unless stated): the copper stops `Gap` short and the part goes across. Shunt: a square pad off the line, the part from its end to ground. |

A length is a number in metres, or a number with a length unit written straight after it: `1.1mm`, `250um`, `40mil`,
`0.5cm`. A bare `m` means milli in circuitRF, not metres, so `1m` is refused. Names may be in any case, and spaces are
ignored. The width "there" is the `Z0` line's at the ladder's ends, and past a line or taper it is that section's. A
wrong section is refused with its number and its text, for example
`Ladder: section 2 (stub(W=1mm)): stub needs L.`

**What it is made of.** Each section is the part it would be on its own: a line is MLIN, a gap MGAP, a taper MTAPER, a
one-sided stub an MTEE whose branch is the stub, a two-sided stub an MCROSS, and a radial end MRADIAL. A site is copper
only: a series site's two ends, `Gap` apart (or a `Footprint`'s land, which the ladder takes as MWPD does), and a shunt
site's pad, a square of the line's width on a tee. Where a series site has no copper beside it (at either end, after a
gap, or next to another series site) it gets a pad of its own there, so an LC ladder of sites alone is a row of pads
with the parts between and beside them. An open stub's end includes the field
that fringes past it, as the extra length Kirschning, Jansen and Koster give for an open end. So a stub that is to be θ
long at `F` is written that length less its open end's extension, which the readout states. The terminals sit exactly
at the first section's start and the last section's end, so a matcher or a transformer ends on its own load.

**The readout** lists every section at `F` on the technology's substrate: a line's or a stub's impedance and electrical
length (an open stub's end extension beside it, and a radial end's reactance), a taper's impedance at each end and its
length, a gap's series and end capacitances, and each site's part. Then it lists the sites with their terminals, values
and spans, which is what Place Site Parts fills them with.

**Limits.** The steps between widths are modelled, and the stepped-impedance lowpass is drawn short by what they add;
coupling between neighbouring stubs is not modelled. The pads a
lumped ladder stands on are in the model, and their own inductance and capacitance are not in a lumped design's values:
on 20 mil RO4350B they lower a 1 GHz LC lowpass's cutoff about 5 %, and a 200 MHz one's about 1 %. MTEE's and
MCROSS's junction formulas are calibrated on alumina (εr 9.9) and say so in Messages on any other board. A closed-form
design places each stub at a point, while the model includes each junction's own reactance. That moves a filter's
frequencies by an amount set by the junction. The two cases below where it matters most are a stub wider than the line
it stands on, and a double-stub matcher on a load of low conductance.

**Examples** on 20 mil RO4350B, each worked out from its closed form, with lengths rounded to the micrometre:

- **Stepped-impedance lowpass** (Butterworth, N = 6, cutoff 2.5 GHz). Each shunt capacitor g is a 15 Ω line of
  βl = g·15/50, and each series inductor a 120 Ω line of βl = g·50/120, at the cutoff. The −3 dB point is 2.38 GHz:
  short lines only approximate the inductors and capacitors.
  `line(W=5.482mm, L=1.637mm); line(W=0.114mm, L=7.026mm); line(W=5.482mm, L=6.108mm); line(W=0.114mm, L=9.597mm); line(W=5.482mm, L=4.471mm); line(W=0.114mm, L=2.572mm)`
- **Open-stub lowpass** (Richards and Kuroda, Butterworth N = 3, cutoff 2.4 GHz). Every section is λ/8 at the cutoff.
  The series stubs become shunt stubs by Kuroda's identity: open stubs of 100, 25 and 100 Ω joined by 100 Ω lines. The
  25 Ω stub is drawn as two 50 Ω arms. The −3 dB point is 2.35 GHz.
  `stub(W=0.223mm, L=9.517mm); line(W=0.223mm, L=9.661mm); stub(W=1.058mm, L=9.015mm, side=both); line(W=0.223mm, L=9.661mm); stub(W=0.223mm, L=9.517mm)`
- **Elliptic kind**: a stepped-impedance lowpass with stubs. The prototype's shunt capacitor becomes an open stub that
  is λ/4 at the wanted zero, here 3.12 GHz, and has the capacitor's admittance at the 2.4 GHz cutoff. The zero falls
  at 3.21 GHz: the stub is wider than the 100 Ω line it stands on, and the junction shortens it.
  `line(W=0.223mm, L=6.150mm); stub(W=0.635mm, L=14.274mm); line(W=0.223mm, L=6.150mm)`
- **Shorted-stub bandpass** (Matthaei, Butterworth N = 3, centred on 2.4 GHz). Quarter-wave shorted stubs of
  π·Z0·Δ/(4·g) are joined by quarter-wave 50 Ω lines, each stub two arms of twice that. With Δ = 1 the −3 dB band is
  1.67 to 3.05 GHz. It has six via terminals, G1 to G6.
  `stub(W=0.432mm, L=19.037mm, end=short, side=both); line(W=1.058mm, L=18.460mm); stub(W=1.554mm, L=18.170mm, end=short, side=both); line(W=1.058mm, L=18.460mm); stub(W=0.432mm, L=19.037mm, end=short, side=both)`
- **Shorted-stub highpass**: the same design made wide (Δ = 1.6 about 4.8 GHz). The shorted stubs stop DC: it is below
  −28 dB at 0.48 GHz and passes from about 2.9 GHz to 6.7 GHz, where the stubs near a half wave.
  `stub(W=0.699mm, L=9.360mm, end=short); line(W=1.058mm, L=9.211mm); stub(W=0.699mm, L=9.360mm, end=short, side=both); line(W=1.058mm, L=9.211mm); stub(W=0.699mm, L=9.360mm, end=short, side=down)`
- **Quarter-wave stub bandstop** (Butterworth N = 3 over Δ = 0.5 about 2.4 GHz). Open stubs of 4·Z0/(π·g·Δ) are λ/4
  at the centre, joined by quarter-wave 50 Ω lines. The notch is at 2.415 GHz, −81 dB.
  `stub(W=0.087mm, L=19.459mm); line(W=1.058mm, L=18.460mm); stub(W=0.681mm, L=18.573mm); line(W=1.058mm, L=18.460mm); stub(W=0.087mm, L=19.459mm)`
- **End-coupled bandpass** (Cohn, Butterworth N = 3, 3 % wide at 10 GHz, on 25 mil alumina, where gaps reach the
  outer couplings). Each J-inverter is a gap whose series capacitance gives it, and each half-wave resonator is shortened
  for the inverters and for the gaps' end capacitance. The passband is centred on 10.004 GHz.
  `gap(S=0.028mm); line(W=0.618mm, L=5.098mm); gap(S=0.576mm); line(W=0.618mm, L=5.293mm); gap(S=0.576mm); line(W=0.618mm, L=5.098mm); gap(S=0.028mm)`
- **DC block**: one gap. Terminals 1 and 2 are separate copper. `gap(S=0.1mm)`
- **Single-stub matcher**, 60 − j80 Ω to 50 Ω at 2 GHz: a shorted 50 Ω stub, 0.110 λ from the load. |S11| is −52 dB.
  `stub(W=1.058mm, L=8.418mm, end=short); line(W=1.058mm, L=9.787mm)`
- **Double-stub matcher**, 40 − j30 Ω to 50 Ω at 2 GHz: two open 70 Ω stubs λ/8 apart, the second at the load. Of the
  two solutions, this one's stubs change least with length. |S11| is −39 dB.
  `stub(W=0.560mm, L=40.760mm); line(W=1.058mm, L=11.079mm); stub(W=0.560mm, L=35.318mm, side=down)`
- **Quarter-wave transformer**: three binomial sections from 50 to 100 Ω at 2.4 GHz, of 54.5, 70.7 and 91.7 Ω. |S11|
  is −78 dB.
  `line(W=0.910mm, L=18.569mm); line(W=0.548mm, L=18.903mm); line(W=0.289mm, L=19.224mm)`
- **Radial-stub lowpass**: radial stubs on 0.5 mm feeds off 100 Ω lines, one up, a pair, one down. It passes 0.5 GHz
  with −0.2 dB and is below −30 dB from 3.5 to 5 GHz.
  `line(W=1.1mm, L=3mm); stub(W=0.6mm, L=0.5mm, end=radial, Ro=6mm, angle=60); line(W=0.22mm, L=6mm); stub(W=0.6mm, L=0.5mm, end=radial, Ro=6mm, angle=60, side=both); line(W=0.22mm, L=6mm); stub(W=0.6mm, L=0.5mm, end=radial, Ro=6mm, angle=60, side=down); line(W=1.1mm, L=3mm)`
- **Butterfly lowpass**: a butterfly at the end of a 3 mm feed either side of a 100 Ω line, below −30 dB around 3 GHz.
  `line(W=1.1mm, L=3mm); stub(W=0.6mm, L=3mm, end=butterfly, Ro=6mm); line(W=0.22mm, L=8mm); stub(W=0.6mm, L=3mm, end=butterfly, Ro=6mm, side=down); line(W=1.1mm, L=3mm)`
- **Lumped LC lowpass** (Butterworth N = 3, cutoff 200 MHz): series L of g·R0/ωc, shunt C of g/(R0·ωc), series L, all
  sites. Filled with the parts its sites state, its −3 dB point is 197.5 MHz.
  `site(role=L, value=39.789nH); site(role=C, value=31.831pF, type=shunt); site(role=L, value=39.789nH)`
- **DC block on a part**: a series capacitor's site between two lines. `line(W=1.1mm, L=5mm); site(role=C, value=10pF); line(W=1.1mm, L=5mm)`

{{table: components/Mlad}}

**References**

> P. I. Richards, "Resistor-Transmission-Line Circuits," *Proceedings of the IRE*, vol. 36, no. 2, pp. 217–220, February
> 1948. DOI [10.1109/JRPROC.1948.233274](https://doi.org/10.1109/JRPROC.1948.233274). Lumped elements as commensurate
> stubs. Kuroda's identities, which turn series stubs into shunt ones, are textbook material with no DOI.

> G. L. Matthaei, "Design of Wide-Band (and Narrow-Band) Band-Pass Microwave Filters on the Insertion Loss Basis," *IRE
> Transactions on Microwave Theory and Techniques*, vol. 8, no. 6, pp. 580–593, November 1960.
> DOI [10.1109/TMTT.1960.1124801](https://doi.org/10.1109/TMTT.1960.1124801). Quarter-wave stub filters.

> S. B. Cohn, "Direct-Coupled-Resonator Filters," *Proceedings of the IRE*, vol. 45, no. 2, pp. 187–196, February 1957.
> DOI [10.1109/JRPROC.1957.278389](https://doi.org/10.1109/JRPROC.1957.278389). End-coupled resonators.

> J.-S. Hong and M. J. Lancaster, *Microstrip Filters for RF/Microwave Applications*, Wiley, 2001.
> DOI [10.1002/0471221619](https://doi.org/10.1002/0471221619). Stepped-impedance, stub and end-coupled filters in
> microstrip.

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Accurate model for open end effect of microstrip lines,"
> *Electronics Letters*, vol. 17, no. 3, pp. 123–125, February 1981.
> DOI [10.1049/el:19810088](https://doi.org/10.1049/el:19810088). An open stub's end.

> D. M. Pozar, *Microwave Engineering*, 4th ed., Wiley, 2012: §5.2 and §5.3, single- and double-stub matching; §5.6,
> binomial transformers; §8.3, §8.6 and §8.8, prototype values, stepped-impedance filters and quarter-wave stub filters.
> A book, with no DOI: [the publisher's page](https://www.wiley.com/en-us/Microwave+Engineering%2C+4th+Edition-p-9780470631553).

### Coupled Array (MCLA) {#mcla}

{{symbol: mcla}}

Every coupled-array filter as one part: `N` parallel microstrip strips over one coupled section, every strip coupled to
every other as in [MCLINN](#mclinen), and each strip end open, shorted, loaded by a capacitor, joined to its neighbour or
a port. The filter's form is only that pattern of ends. Like the other filters here, the coupled array stores its
geometry — widths, gaps, length, taps and loading capacitances — rather than specs, so a design from a filter synthesis
or from your own calculation goes straight in, and the layout, LVS and EM read the same numbers.

**Forms.** `Form` fills the pattern (strip 1 is the top one; the near end is the left one):

- **Interdigital**: strips shorted at alternate ends, the other ends open (Matthaei 1962; Wenzel 1965).
- **Combline**: every strip shorted at its near end and loaded at its far end by a capacitor to ground (Matthaei 1963).
- **PseudoInterdigital**: the strips in fours, each four two interleaved hairpins — the first and third joined at
  their far ends, the second and fourth at their near ends, each wall `G` clear of the end it passes; no vias, so it
  suits a die (Hong and Lancaster 1995).
- **Custom**: `Ends`, two letters per strip, near end then far: `O` open, `S` short, `C` capacitor, `J` joined to the
  next joined end on the same side, `P` port. `SO OS SO` is a three-strip interdigital array, `OJ OJ` one hairpin.

**Feeds.** `Tapped`: every strip resonates, and the ports tap onto the outer strips at `Tap` from each one's shorted (or
joined) end, through a line `Wf` wide. `Coupled`: strips 1 and `N` are terminating lines, and the ports are their free
ends.

**Terminals.** 1 and 2 are the ports. After them comes one terminal, `E1`, `E2`, …, for each shorted or loaded end,
strip by strip from the top, near end before far: the vias and capacitors are [sites](#sites), not part of the part. The
parameters panel lists what each one wants — a via, or a capacitor of the strip's `C` — and **Place Site Parts** puts
them there; a `Footprint` on the array sets the capacitors' land. `N`, `Form`, `Feed` and `Ends` set how many terminals
there are, so they must be plain values.

**In the model** the coupled length is MCLINN's field-solved section, cut at the taps; each tap line and each join is an
MLIN, and each open or loaded end has MLIN's open-end capacitance, one strip's form. It is quasi-static: microstrip's
modes keep their own static velocities, so an interdigital design worked out for TEM lines comes out with more ripple
than it asked for — a 0.1 dB, 20 % design on 20 mil RO4350B ripples to about 0.7 dB, within 1 % of its centre and 8 %
of its band. Hong and Lancaster's own pseudo-interdigital board, with their dimensions, passes 0.98–1.14 GHz against
their 15 % at 1.1 GHz, with the attenuation pole they report just above the band. A join's corners, its wall's coupling
to the ends it passes and a tap's junction are not modelled.

{{table: components/Mcla}}

**References**

> G. L. Matthaei, "Interdigital Band-Pass Filters," *IRE Transactions on Microwave Theory and Techniques*, vol. 10, no. 6,
> pp. 479–491, November 1962. DOI [10.1109/TMTT.1962.1125556](https://doi.org/10.1109/TMTT.1962.1125556).

> R. J. Wenzel, "Exact Theory of Interdigital Band-Pass Filters and Related Coupled Band-Pass Structures," *IEEE
> Transactions on Microwave Theory and Techniques*, vol. 13, no. 5, pp. 559–575, September 1965.
> DOI [10.1109/TMTT.1965.1126051](https://doi.org/10.1109/TMTT.1965.1126051).

> G. L. Matthaei, "Comb-Line Band-Pass Filters of Narrow or Moderate Bandwidth," *Microwave Journal*, vol. 6,
> pp. 82–91, August 1963. A trade journal, with no DOI; the same design is in Matthaei, Young and Jones, *Microwave
> Filters, Impedance-Matching Networks, and Coupling Structures*, chapter 10, also with no DOI:
> [the book at the Internet Archive](https://archive.org/details/microwavefilters0000matt).

> J.-S. Hong and M. J. Lancaster, "Development of New Microstrip Pseudo-Interdigital Bandpass Filters," *IEEE Microwave
> and Guided Wave Letters*, vol. 5, no. 8, pp. 261–263, August 1995.
> DOI [10.1109/75.401073](https://doi.org/10.1109/75.401073).

> M. Kirschning, R. H. Jansen and N. H. L. Koster, "Accurate model for open end effect of microstrip lines,"
> *Electronics Letters*, vol. 17, no. 3, pp. 123–125, February 1981.
> DOI [10.1049/el:19810088](https://doi.org/10.1049/el:19810088). The open ends.

## MMIC passives {#mmic}

The parts a die is drawn from. Like a microstrip line, each one takes its process from the workspace
technology — you state only the geometry, and the stackup supplies the film's permittivity and
thickness, the metals, the sheet resistance, the air-bridge height and the substrate. Each has a
built-in layout cell of the same name, so a schematic of them generates a layout the way a board's
microstrip does, with every terminal on the metal that lies on the substrate.

On a technology that lacks what a part needs — a board has no MIM film, for instance — the run says
which piece is missing and uses the shipped GaAs process's numbers instead.

The properties panels show what the geometry comes out to, as a value you read rather than type: a
TFR's resistance, a MIMCAP's capacitance and a spiral's inductance, each computed by the same model a
run uses, on the technology's process. It follows every edit as you type. In a layout's Inspector and
Component Properties it is the greyed row after the geometry. A schematic's Parameters panel also
shows a spiral's series resistance, at DC and at 10 GHz, where the skin effect has raised it.

### MIM Capacitor (MIMCAP) {#mimcap}

{{symbol: mimcap}}

A metal-insulator-metal capacitor. `W` × `L` is the top plate; the capacitance is the film's
ε·W·L/t with the plates' edge fringing, the series resistance comes from both plates' metal, the loss
from the film's loss tangent, and the bottom plate's capacitance through the substrate to ground is
included. Terminal 1 is the top plate and terminal 2 the bottom plate: for a shunt capacitor, ground
terminal 2, which shorts that substrate capacitance out.

{{table: components/MimCap}}

### Spiral Inductor (SPIRAL) {#spiral}

{{symbol: spiral}}

A square spiral of `N` turns, `W` wide with `S` between turns and a clear opening `Din` across the
middle. Terminal 1 is the outer end; terminal 2 is the inner end, brought out over the turns on the
air-bridge metal.

<div class="callout note">
<span class="label">The inductance is an estimate</span>
<p>It is summed over the coil exactly as the layout draws it — every side, the escape over the turns
and the landing pad — together with the coil's mirror image in the ground plane under the substrate.
Each conductor is treated as a line along its centre, so current crowding toward the edges and the
skin effect are not in the inductance. On the shipped GaAs process the default coil reads 1.50 nH
against 1.72 nH from a coarse EM extraction of the drawn part. About half of that difference is the
extraction treating the metal as a sheet with no thickness. For a value to rely on, extract the drawn
coil and use the result in its place:</p>
<p><code>circuitrf em &lt;workspace&gt; --component "SPIRAL N=2.5 W=10 um S=10 um Din=100 um" --freq 1GHz:20GHz:1GHz -o L1.s2p</code></p>
<p>Port 1 of the file is terminal 1, so it drops into the schematic as an SnP in the part's place.</p>
</div>

{{table: components/Spiral}}

Each side of the coil is calculated on its own: its inductance, its coupling to every other side, its capacitance to
ground and to the turns beside it, and the capacitance where the way out crosses a turn. So the part follows the coil
through its first resonance and the ones after it. It is least certain above the first resonance of a coil with many
turns, where a small error in capacitance moves the next resonance. Keep the longest side under a tenth of a wavelength.

**A rectangular coil given by its sides: `RSPIRAL`.** This netlist-only part is for process kits and for coils that are not
square. `Sides` is the number of sides (3 or more), `Len1`, `Len2` and `Len3` the first three lengths along the middle of the line,
and `LenN` the last one. Every other side is one pitch shorter than the side two before it. `We`, `Te` and `SigmaE` are the
width, thickness and conductivity of the way out, `Le` how far it runs past the coil's edge, and `Hb` and `Erb` the gap
under it. `T`, `Sigma`, `H` and `ErSub` are the line's thickness and conductivity and the substrate's height and
permittivity:

```
RSPIRAL:L1 a b Sides=11 Len1=90um Len2=180um Len3=180um LenN=50um W=10um S=10um We=10um Le=10um T=3um H=100um ErSub=12.9 Hb=3um Erb=1
```

**Matching a measured or extracted coil.** `SPIRAL`, `OSPIRAL` and `RSPIRAL` all take these corrections in a netlist. They
do nothing at the values in brackets. Fit one set over coils of several sizes at once, not one set per coil:

| Name | What it changes |
| :--- | :--- |
| `Kg` (1) | Capacitance of a side to ground. |
| `Ks` (1) | How much the turns beside it take off that capacitance. |
| `Km` (1) | Capacitance between turns. |
| `Ma`, `Mb` (0, 0) | Coupling of two neighbouring turns: `Ma + Mb·ln(S/W)` is added to the logarithm of the mutual inductance. |
| `Lc` (0) | Inductance added to every side, in henries. |
| `Lx` (0) | Inductance added to the way out, in henries. |

### Octagonal Spiral Inductor (OSPIRAL) {#octspiral}

{{symbol: ospiral}}

The square spiral with its corners cut: the same `N`, `W`, `S` and `Din`, meaning the same things,
with `Din` measured across the innermost pair of parallel flats. Every side is a constant `S` from
the turn beside it, diagonals included. For the same footprint the winding is shorter than a square
one's, which costs some inductance and saves more resistance. Its corners are 45° rather than 90°,
which spreads the current that crowds into a square spiral's corners. `N` counts from the inner end,
at the middle of the innermost flat, and the layout draws whole eighth turns.

The inductance is the same estimate as the square spiral's, summed over the octagonal coil as drawn.
Extract the drawn coil for a value to rely on:
`circuitrf em <workspace> --component "OSPIRAL N=2.5 W=10 um S=10 um Din=100 um" -o L1.s2p`.

{{table: components/OctSpiral}}

### Thin-Film Resistor (TFR) {#tfr}

{{symbol: tfr}}

The technology's resistor film as a serpentine: `N` parallel segments of width `W` and length `L`, joined by orthogonal links
whose clear length between the segments is `Lc`. An `N` of 1 is a straight film with its contacts `L` apart. An odd `N` leaves the
two ends on opposite sides, and an even `N` on the same side.

Its resistance is the film's sheet resistance times its squares: the straight film between the bends, plus 0.559 of a square for
each corner. The contacts are not included.

`Film` chooses among the technology's [resistive films](stackup.html#film), and it decides both the sheet resistance and the contact.
Each row of the combobox says what it gives. On a level with metal the part draws contacts lapping the film's ends, and `L` runs
between their edges. On a [film level](stackup.html#film-level) it draws a head on the metal at the contact via's far end with a via
inside it, and `L` runs between the vias' inner edges. Left at its default it is the first film in the stackup. A name that matches no
film is a refusal listing the real ones, in the dialog, in `check` and in a run.

{{table: components/Tfr}}

### Air Bridge (AIRBRIDGE) {#airbridge}

{{symbol: airbridge}}

A span of the air-bridge metal crossing another line: `L` is the clear span between its two posts,
`W` its width and `Wu` the width of the line it crosses. Terminals 1 and 2 are the landings; terminals
3 and 4 are the two ends of the crossed line's segment under the bridge, which is two bridge widths
long. The two are coupled through the overlap capacitance. Tie terminals 3 and 4 to ground for a
bridge over a ground strap.

{{table: components/Airbridge}}

## Data-file components

### EM Field Data {#emfielddata}

A finished EM run as a block: one parameter, **File**, a result record (`.cemr`). Its pins are named after the run's ports, in the
run's order, and it stamps the record's Touchstone exactly as an SnP does, so its S is the file's. It holds a far field or a field set or it
is refused, and it is the block a [Fields analysis](cosimulation.html#schematic) names. A result with neither belongs in an SnP.

```
EmFieldData:EM1 feed cl cr ct File="results/Loop Coil CoSim.openems.cemr"
```

### Touchstone N-Port (SnP) {#snp}

{{symbol: snp}}

An N-port backed by a Touchstone (`.sNp`) file — measured or modelled S-parameters embedded in the
circuit and interpolated onto the analysis sweep.

- `NumPorts` — the port count. Hidden; it drives the symbol and the pin count.
- `File` — the path to the Touchstone file. Once a file is chosen and is there, **Preview** opens it in the
  [S-Parameter Viewer](sparameter-viewer.html).
- `RefNode` — when true, expose a floating common reference pin (N+1 nets) instead of grounding each
  port.
- `PinConfig` and `Pitch` — the pin arrangement and spacing on the symbol.
- `InterpMode`, `InterpDomain` and `ExtrapMode` — how the data is interpolated between points, in
  which domain, and what happens beyond its frequency range.
  `InterpDomain` is `MA`, magnitude and phase, unless set. Set it to `RI`, real and imaginary part, when the
  file has a point at 0 Hz and the next is far above it, as a 3D EM result has. Between those two a magnitude
  and phase curve can go above 1, and a passive block then gives out power at 10 MHz: bias networks, stability
  and modulated signals read wrong there. `RI` also suits any block close to a short or an open.
- `SdB_<i>_<j>` and `Sdeg_<i>_<j>` — an offset on one S-parameter: `SdB_3_1=0.2 dB` raises |S31| by
  0.2 dB, `Sdeg_3_1=5` turns it by 5°, the same at every frequency. Ports are numbered from 1 and
  always separated by `_` (`SdB_10_1`). Both are 0 unless set, which is what lets a sensitivity run
  rank an S-parameter and a Monte Carlo give it a tolerance. Because an offset is the same at every
  frequency it is not tuned or optimized. At 0 Hz only the dB offset applies.
- `Reciprocal` — `auto` (the default), `tied` or `untied`. Tied, one offset on S31 moves S13 with it,
  and only the lower entries (`SdB_3_1`, never `SdB_1_3`) are offered; untied, every entry has its own.
  `auto` ties a file whose S(i,j) and S(j,i) agree (every passive file does) and unties one that does
  not (an amplifier).

**As lumped elements.** Right-click it ▸ **Convert to Lumped Element…** puts a cell of ordinary parts in its place
([Convert to Lumped Element](snp2le.html)). On VACASK, or in an ngspice transient, a run converts the file itself; ngspice reads it directly otherwise ([Touchstone](vacask.html#touchstone)).

**A missing file.** When a run cannot find the file, it says what in the workspace writes it: an EM setup (a `.cem`),
a 3D view's setup and its solver, or a TRL bench. The Messages row has an **Open** button for that document; run it,
then simulate again. When that document wrote the file with another port count, the run names that file instead. A
Touchstone file nothing in the workspace writes, such as a measured or vendor file, is reported as one, so look for it
where the `File` path says.

**Transient.** In a transient analysis the file is replaced by a rational fit of its S-parameters from DC
to the run's highest frequency, half the inverse of the largest step. Data that starts above DC is
extrapolated to DC from its two lowest points, and data that stops short of that frequency is held at its
last value; the run's note says when either happens. The fit is checked for passivity between and beyond
the file's points. Where it would make energy, the smallest change that stops it is made, and the run
reports that change and the fit's error. A file the fit cannot follow within 10⁻³ is refused by name. A
System Filter, a Duplexer and EM cells run with `model=em` are fitted the same way.

**Noise.** In an S-parameter run with [`Noise=yes`](simulations.html#sp-noise), a two-port file's Touchstone noise
block makes the block noisy by that data. The data is linear between rows, and the end rows are held outside them, with
a warning. A passive file with no noise block is thermal at the block's own `Temp` (°C), or `Dtemp` above the ambient,
or else the design's ambient, and so is one over passive by no more than the rounding of its data (σ_max up to 1.001). A
file with gain and no noise block is taken as noiseless and named in the run's warning,
and so is every [Deembed](#deembed). `Noise=no` makes the block noiseless whatever its file says
([Switching a part's noise off](simulations.html#sp-noise)).

When the file's header names its ports (`! Port[1] = P1`, which every EM result circuitRF writes carries), each lead
shows its port's name in place of its number, shortened past eight characters. The pins are still ports 1…N: only the
text beside them changes.

The symbol is dynamic; the pin arrangement, the pitch and the floating-reference option are covered in
[Dynamic symbols](dynamic-symbols.html#snp).

{{table: components/Snp}}

### Deembed {#deembed}

{{symbol: deembed}}

The opposite of an SnP. It reads a Touchstone file the same way and has the same parameters, but instead of adding the
file's network to the circuit it **removes** it: it is the network that, cascaded with the file's, gives a plain
connection.

**Wire it as you would wire the SnP that adds the network.** Ports 1…N/2 are one side, N/2+1…N the other, as in the
file. Draw the chain that would put the fixture in, then swap the SnP for a Deembed and the part for the measurement:

```
Port:P1  p1 0 Num=1 Z=50 Ohm
SnP:A    p1 x  File="fixture_A.s2p" NumPorts=2      ; adds fixture A: what an instrument sees
SnP:DUT  x  p2 File="part.s2p"      NumPorts=2

Port:P1  p1 0 Num=1 Z=50 Ohm
Deembed:DA p1 x File="fixture_A.s2p" NumPorts=2      ; removes it again
SnP:M      x  y File="measured.s2p"  NumPorts=2
Deembed:DB y  p2 File="fixture_B.s2p" NumPorts=2     ; and fixture B on the other side
```

- **Fixture files from your measurements.** A [TRL Calibration](simulations.html#trl) turns measured Thru, Reflect and Line
  standards into the two fixture files a pair of Deembeds takes off.
- **Any even number of ports.** A six-port that sits between a transistor's outer and inner gate, drain and source
  terminals de-embeds the transistor to its inner terminals. An odd count is refused when the netlist is read.
- **An SnP and a Deembed on the same file cancel**, at every frequency of the sweep, not only the file's own points,
  because both read it through the same interpolation with the same `InterpMode`, `InterpDomain` and `ExtrapMode`.
  Below and above the file's band both hold its end values, or both extrapolate, so they still cancel.
- **It works in every analysis an SnP works in**: DC (at 0 Hz), S-parameters, harmonic balance at every harmonic,
  loadpull, sweeps, tuning and optimization. In an **envelope** run it is not fitted as an SnP is: it undoes a network,
  so it would have to advance what that network delays, which no causal model can. It is approximated around each
  harmonic instead, and the run says so.
- **It has gain.** The network that undoes a lossy one has gain wherever that one has loss, so a stability run with
  `NDF=yes` refuses it by name.
- **Where it cannot be built, the run stops and says where.** A fixture that does not pass from one side to the other
  at some frequency has nothing to undo there: a series capacitor at 0 Hz is the usual case, and the message names the
  instance and the frequency. Apply bias outside the part being de-embedded, or use a file whose lowest frequency
  still passes through.
- **A path through the network needs a net at each end.** Pins k and N/2+k are the two ends of one path. Put both on
  ground and the current leaving one is no longer the current entering the other, so that path is not removed: for a
  FET's six-port, the outer source (pin 3) goes to ground and the inner source (pin 6) to the device's source, on a net
  of its own. A run with both ends of a path on ground warns, naming the pins.
- It takes no `SdB_<i>_<j>`, `Sdeg_<i>_<j>` or `Reciprocal`; set an offset on the SnP whose network it removes.

In the schematic it is in the palette under **Data Files**, and it is placed, pointed at a file and laid out exactly as an SnP
is: **Browse…** sets the port count from the file, and a file with an odd number of ports is refused with a message. Its pins
default to **SplitLR**, ports 1…N/2 down the left and the rest down the right in order, so each port faces its partner on the
other side. It is always drawn as its own box, marked S⁻¹.

The **TRL and De-embedding** example (*File ▸ New ▸ Examples*) uses it three ways: two fixtures off a filter, and a 6-port
off a GaN FET to show its intrinsic Cgs, Cgd, gm and Rds flat with frequency.

{{table: components/Deembed}}

### SPICE Model or Subcircuit {#spicemodel}

{{symbol: spicemodel}}

A SPICE `.model` card or `.subckt` definition placed as a component and **run from its own file**.
Nothing is copied: edit the file and the schematic follows it.

- `File` — the path to the SPICE file.
- `Name` — which definition in that file to run. A vendor file usually holds a part *and* every
  piece the part is built from, each of them a definition in its own right; leaving `Name` blank
  picks the highest-level one, the one nothing else in the file calls.
- `PinConfig` and `Pitch` — the pin arrangement and spacing, for a `.subckt` only. A `.model` card
  draws as the device itself, whose terminals are where that device's terminals are.
- `Glyph` — set on a part placed from a [vendor part library](pdk-integration.html#vendor): `C` or `L`
  for a two-terminal capacitor or inductor, which then draws as the ordinary capacitor or inductor
  symbol. It is stored on the instance, so the part still draws as what it is when its library is
  missing, marked **Not Found**.

Any parameter the chosen `.subckt` declares appears as an ordinary editable row below the panel,
seeded at the definition's own default.

The symbol is dynamic and is generated from the file. A `.model` card circuitRF has a device for
draws as **that device** — a diode card draws as a diode — so the schematic says which lead is
which without anything being opened. A `.subckt` draws as a box carrying the definition's own port
names. Until a file is chosen it draws as a generic two-port, which can be placed and wired first.

A model type circuitRF has no equivalent for is **refused by name**, in the parameter dialog at the
moment the file is chosen and again at Run. Nothing is approximated: the nearest native device
would simulate and be quantitatively wrong.

<div class="note">
<p><b>This is the reference; the import is the copy.</b> The project tree's <b>Copy to Workspace as
Cell…</b> reads the same file and builds an editable cell out of it — a schematic you can open,
re-symbol and change. Use that when the model is a starting point. Use this component when the file
is the authority and must stay so. Because there is no <code>.csch</code> behind it, a SpiceModel
has no pop-in: there is nothing to push into.</p>
</div>

{{table: components/SpiceModel}}

### Impedance N-Port (Z) {#zport}

{{symbol: zport}}

An N-port defined by its impedance matrix `Z[p,q]`. `NumPorts` is the port count, hidden, and it
drives the symbol and pin count. The symbol grows with the port count — see
[Dynamic symbols](dynamic-symbols.html#zport).

{{table: components/ZPort}}

## Nonlinear devices

**Device limits.** A cell that wraps a device, whether a model-card cell, a kit cell or a `define` of your own, can
state the device's ratings with a `limits` line (`Vce_max`, `Ic_max`, `Pdiss_max`, `Tj_max`, …). Every DC,
harmonic-balance, transient and envelope run checks each instance against them on its converged solution, warns when
one is exceeded, and reports each limit's peak and margin in the `LimitPeak` and `LimitMargin` results. A bare
primitive cannot carry limits: wrap it in a `define`. See [Netlist › Device limits](netlist.html#w-limits).

### Symbolically-Defined Device (SDD) {#sdd}

{{symbol: sdd}}

A user-defined nonlinear device: you write each port current — and, optionally, each port charge — as
an *equation* in the port voltages, and circuitRF differentiates it automatically for the solver. This
is how the GaN FET model in the [netlist example](netlist.html) is defined. The symbol is dynamic; see
{{anchor: dynamic-symbols#sdd|Dynamic symbols}}.

- `I[x,0]` — the port-x current equation, seeded as a 50 Ω conductance. Weight 0 is the current
  itself.
- `Q[x]`, `I[x,w]`, `H[w]` — optional charge equations, higher weightings, and weighting functions.
- `C[n]` / `Cport[n]` — bind a control current `_cn` to another device's current.

{{table: components/Sdd}}

<div class="callout note">
<span class="label">The SDD has its own chapter</span>
<p>The SDD is deep — the equation grammar (<code>I[p,w]</code>, <code>Q[p]</code>), weighting functions
<code>H[w]</code>, and <strong>how to reference another device's current</strong> (<code>_cn</code> /
<code>C[n]</code>) are all covered in <a href="sdd.html"><strong>The SDD</strong></a>.</p>
</div>

### Junction Diode (Diode) {#diode}

{{symbol: diode}}

A junction diode: anode at the top, cathode at the bottom. `Rs` is a **model parameter, not a
separate placed resistor** — when it is non-zero the elaborator mints the internal node itself, so the
schematic shows one device either way.

{{table: components/Diode}}

<div class="callout warn">
<span class="label">What is NOT modelled</span>
<p><strong>High-level injection</strong> (a card's <code>IKF</code>) — at high forward bias the
current of a real diode rolls off from the ideal exponential towards a square root of it, and this
model has no term for that knee, so it stays exponential and is optimistic there. An extracted
<code>Rs</code> often absorbs some of that roll-off, which is a fit rather than the physics and does
not follow temperature the way the real mechanism does.
<strong>Self-heating</strong> — the device temperature is a parameter, not a solved node.
<strong>Sidewall junction capacitance</strong> as a separate term — <code>Cj0</code>, <code>Vj</code>
and <code>M</code> describe one junction. A parameter this model does not read is not offered in the
palette; a card stating one has it {{anchor: spice-import#families|named on import}}.</p>
</div>


**Noise.** Shot noise `2q·|Id|` across the junction, always on, since it is what a junction carrying current does;
flicker noise `Kf·|Id|^Af/f` on the same junction when `Kf` is above zero; and thermal noise `4kT/Rs` across the series
resistance when there is one. The [S-parameter noise analysis](simulations.html#sp-noise) evaluates them at the DC
operating point and the device's own temperature.

### The FET family {#fets}

Five native large-signal FET models, one per published drain-current law. They are five separate
components rather than one component with a model selector, because they are not variants of one
another: each has its own parameter set, and several reuse a spelling for a different quantity — the
quadratic law's `Beta` is a transconductance parameter, while the cubic law's is a gate-voltage shift
with drain bias. One kind with a selector would present the union of all five parameter sets and
silently accept the wrong ones.

All five **share one glyph and one three-pin geometry** — gate left, drain top, source bottom. The
topology genuinely is the same, and the type label below the symbol names the law. The glyph is the
JFET's: a MESFET's or HEMT's Schottky gate is a junction made directly on the channel, not an insulated
gate, so the gate arrow lands on one unbroken (depletion) channel bar — into it for n-channel, out of it
for p-channel. **The source is an
ordinary pin:** these are not hard-wired common-source.

#### What all five share {#fet-shared}

**Terminals and ports.** Three nets — `gate drain source` — mapped onto two ports: port 0 is
(gate, source) and port 1 is (drain, source). So the first port voltage is **Vgs** and the second is
**Vds**, which is the form every published FET equation is written in. Nothing has to be transposed to
use a datasheet parameter set.

**What is modelled.** The drain current and both of its derivatives — gm = ∂Id/∂Vgs and
gds = ∂Id/∂Vds — computed **analytically** rather than by finite differences, which matters inside a
Newton loop precisely where the device is most nonlinear. On top of that: optional forward gate
conduction, as an ordinary diode from gate to source (set by `Is` and `N`, off when `Is` is zero), and
gate charge (below). Parameter temperature scaling is modelled through `Temp` and `Tnom`.

<div class="callout warn">
<span class="label">What is NOT modelled — read this before choosing a model</span>
<p><strong>The Statz/TOM-family charge formulation</strong> — it works on a smoothed effective voltage
rather than on Vgs and Vgd separately, so it is a different scheme and not a parameter change to the two
below. <strong>Transit-time delay. Breakdown. Self-heating</strong> — the device temperature is a
parameter, not a solved node, so there is no electrothermal feedback. If your application depends on any
of these, use a compiled model through
<a href="#veriloga">VerilogA</a> instead.</p>
</div>

#### Cgs, Cgd and CapModel {#fet-capmodel}

Gate charge is **selectable**, because the published models disagree about it. It is a parameter rather
than a per-model decision for exactly that reason: two authors implementing "the Curtice model" from the
literature will not necessarily give it the same gate charge.

| `CapModel` | Gate charge | Are `Cgs`/`Cgd` linear? |
|---|---|---|
| `0` | None at all | n/a — no charge storage |
| `1` *(default)* | **Constant** `Cgs`/`Cgd` | **Yes — linear.** They are fixed capacitances, independent of bias |
| `2` | **Junction** (depletion) charge, applied to Vgs and Vgd separately | **No — bias-dependent.** `Cgs`/`Cgd` are then the *zero-bias* values, Cj0 |

At `CapModel = 2` the charge on each junction is the standard depletion form:

```
Q = Cj0·Vbi/(1 − M) · [ 1 − (1 − V/Vbi)^(1 − M) ]        for V < Fc·Vbi
                                                          continued by its TANGENT above Fc·Vbi

parameters:  Cgs, Cgd   zero-bias capacitances (Cj0 for the two junctions)
             Vbi        junction potential
             M          grading coefficient
             Fc         forward-bias changeover, as a fraction of Vbi
```

The tangent continuation above `Fc·Vbi` is not cosmetic: a hard clamp there would leave a kink in the
Jacobian and stall Newton.

**Which to pick.** Use `1` when your parameter set was extracted with fixed capacitances — which is the
common case for the older laws — and when you want the cheapest evaluation. Use `2` when the extraction
gives you junction parameters (Cj0, Vbi, M) and the gate swing is large enough for the bias dependence
to matter, which in a power amplifier driven into compression it usually is.

<div class="callout note">
<span class="label">Cgd sees Vgd, not Vgs</span>
<p>The gate–drain capacitance is across Vgd = Vgs − Vds, so it contributes to <em>both</em> ports and to
the Jacobian's off-diagonal terms. That is why a change in drain bias moves the gate-side loading, and it
is why <code>Cgd</code> dominates the input match of a device long before <code>Cgs</code> does.</p>
</div>

#### Curtice quadratic (FET_Curtice) {#fetcurtice}

{{symbol: fet-curtice}}

The Curtice quadratic law: `Vto`, `Beta`, `Alpha` and `Lambda`.

{{table: components/FetCurtice}}

#### Curtice–Ettenberg cubic (FET_CurticeCubic) {#fetcurticecubic}

{{symbol: fet-curtice-cubic}}

The Curtice–Ettenberg cubic law: `A0`–`A3`, `Gamma`, `Beta` and `Vds0`.

{{table: components/FetCurticeCubic}}

#### Statz (FET_Statz) {#fetstatz}

{{symbol: fet-statz}}

The Statz law: `Vto`, `Beta`, `B`, `Alpha` and `Lambda`.

{{table: components/FetStatz}}

#### Materka–Kacprzak (FET_Materka) {#fetmaterka}

{{symbol: fet-materka}}

The Materka–Kacprzak law: `Idss`, `Vp0`, `Gamma` and `Alpha`.

{{table: components/FetMaterka}}

#### Angelov / Chalmers (FET_Angelov) {#fetangelov}

{{symbol: fet-angelov}}

The Angelov (Chalmers) law: `Ipk`, `Vpk`, `P1`–`P3`, `Alpha` and `Lambda`.

{{table: components/FetAngelov}}

#### p-channel: Curtice-P, Statz-P, Materka-P {#pfets}

Three of the five laws are also offered as **p-channel** parts. Polarity is a sign, not a law: every
voltage, current and charge is mirrored, so a p-channel tile is its n-channel counterpart with the
same parameter list and the same equations. `Vto` (or `Vp0`) is stated the way a card states it —
**positive** for a p-channel depletion MESFET — and circuitRF applies the sign itself.

<div class="callout warn">
<span class="label">Why only three</span>
<p>A mirror is unambiguous only where the gate dependence is anchored to a threshold and is even in
it, which is the case for the quadratic, Statz and Materka laws. The
<b>Curtice–Ettenberg cubic</b> and <b>Angelov</b> laws are polynomials fitted <i>directly</i> against
the gate voltage — <code>A0</code>–<code>A3</code> and <code>P1</code>–<code>P3</code> — so mirroring
one would have to negate the odd-order coefficients and leave the even ones alone, and no published
convention says a p-channel parameter set is written that way. Guessing would give a device that
simulates and is wrong in its odd-order terms only: a gm curve of the wrong shape, at no bias where
anything obviously breaks. So those two are n-channel only, deliberately. Nothing is lost at import:
a p-channel model card is read as the quadratic law or Statz, never as either of these.</p>
</div>

##### Curtice-P (PFET_Curtice) {#pfetcurtice}

{{symbol: pfet-curtice}}

{{table: components/PFetCurtice}}

##### Statz-P (PFET_Statz) {#pfetstatz}

{{table: components/PFetStatz}}

##### Materka-P (PFET_Materka) {#pfetmaterka}

{{table: components/PFetMaterka}}


**Noise**, in the two-temperature form RF transistor noise is characterised in:

| Key | What it does | Default |
|---|---|---|
| `Ri` | An intrinsic gate resistance in series with `Cgs`, on an internal node. With it, the gate diode, `Cgs` and the drain current's control voltage sit behind it, and `Cgd` stays on the external gate. | 0: none, and the model is exactly what it is without it |
| `Tg` | The gate noise temperature, in kelvin: `Ri` is thermal at it. | The device temperature |
| `Td` | The drain noise temperature, in kelvin: the output conductance is thermal at it, a noise current `4k·Td·gds` from drain to source. One number at every bias; a drain temperature that follows bias needs a composed FET's `.cmodel` Noise block. | Blank: no drain noise |
| `Kf`, `Af` | Flicker noise Kf·\|Id\|^Af/f on the drain current. | 0 (off), 1 |

With none of `Ri`, `Td` or `Kf` set, a FET has no noise sources and the noise analysis names it in its warning. The
family has no extrinsic `Rg`, `Rd` or `Rs`: resistors placed beside it are thermal at their own temperature.

### The junction FET {#jfets}

Two tiles — **NJFET** and **PJFET** — over the Shichman–Hodges square law, one set of equations with
one sign changed.

<div class="callout warn">
<span class="label">This is not the MESFET family with different numbers</span>
<p>The two differ in the <b>knee</b> — a MESFET's is a fitted <code>tanh</code> or a piecewise cubic
with its own parameter, a JFET's is the square law's own boundary at <code>Vds = Vgt</code> — and in
the <b>gate</b>: a JFET's gate is a real p-n junction that conducts and stores depletion charge
against <i>both</i> ends of the channel, where the MESFET family models a Schottky gate as one
forward diode. Reading a JFET card as a Curtice quadratic with the <code>tanh</code> ignored gives a
device that simulates and is quantitatively wrong through the whole knee — matched at pinch-off and
matched deep in saturation, and out by tens of percent in between, for every choice of
<code>Alpha</code>.</p>
</div>

```
Vgt = Vgs − Vto
Id  = 0                                            Vgt ≤ 0        cutoff
    = Beta·Vds·(2·Vgt − Vds)·(1 + Lambda·Vds)      Vds < Vgt      linear
    = Beta·Vgt²·(1 + Lambda·Vds)                   Vds ≥ Vgt      saturation
```

**The gate is two junctions.** `Cgs` and `Cgd` are the zero-bias capacitances of bias-dependent
depletion charge, not fixed capacitors: `Cgd` falls as the gate-drain junction is reverse-biased,
which at RF is most of the reverse isolation. Both junctions also conduct, with a diffusion term and
an optional recombination term (`Isr`/`Nr`) that is a **second** exponential with its own ideality —
folding it into the first would fit one decade of the gate leakage and miss the rest.

**The device is symmetric**, like the MOS transistor: which end acts as the drain is decided by the
bias. **`Rd` and `Rs` are model parameters**, on internal nodes circuitRF mints, not resistors you
place beside the device.

**`Vtotc` shifts the pinch-off additively, in volts per degree; `Betatce` scales `Beta` in *percent*
per degree** — `1.01^(tc·ΔT)`, which is not the same as `1 + 0.01·tc·ΔT` once ΔT is more than a few
tens of degrees. The two forms are the published ones and they are not interchangeable.

<div class="callout warn">
<span class="label">What is NOT modelled</span>
<p><strong>Gate breakdown</strong>; the <strong>doping-profile knee</strong> that a higher published
JFET level adds (its <code>B</code> parameter) and that level's own channel-length modulation
(<code>Alpha</code>/<code>Vk</code>) — there is no square-law parameter that means the same thing, so
a card stating them is imported as the square law with those parameters <i>named</i> rather than
folded into <code>Lambda</code>; <strong>transit-time charge</strong>; <strong>flicker
noise</strong>; and <strong>self-heating</strong>.</p>
</div>

#### n-channel (JFET_N) {#jfetn}

{{symbol: jfet-n}}

The gate arrow points **into** the channel. The channel bar is unbroken — a **depletion** device,
conducting at zero gate bias, which is the opposite of the MOS glyph's three segments.

{{table: components/JfetN}}

#### p-channel (JFET_P) {#jfetp}

{{symbol: jfet-p}}

The gate arrow points **out of** the channel. Same equations, every sign reversed — so `Vto` is
positive, as a p-channel card states it.

{{table: components/JfetP}}

### The bipolar transistor {#bjt}

Two components — **NPN** and **PNP** — over **one** set of equations and one parameter list. This is
the opposite arrangement from the FET family above, and for the opposite reason: there the five names
denote five different drain-current laws, while here the parameter list is identical and only a sign
differs. It is still two components rather than one with a polarity setting, because the two **draw
differently**: the emitter arrow is the whole of what tells a reader which transistor is on the
schematic, and a setting would leave the drawing and the netlist free to disagree.

**Terminals.** Three pins — collector top, base left, emitter bottom. The base is an ordinary pin and
so is the emitter: these are not hard-wired to any configuration.

**Rb, Re and Rc are model parameters, not separately placed resistors.** When one of them is non-zero
the elaborator mints the internal node itself, so the schematic shows one device either way. They are
not optional detail at RF — `Rb` sets the input match and the noise, `Re` degenerates the
transconductance, and all three are shunted by the junction capacitances — which is why the internal
nodes are genuine unknowns rather than being folded away. Folding them would be exact at DC and wrong
in harmonic balance, where an internal node carries its own harmonic content.

#### What is modelled {#bjt-equations}

The standard charge-control model. `Vt` is kT/q at the device temperature; primed voltages are taken
at the internal nodes, inside the parasitic resistances.

```
Icc  = Is·(exp(Vb'e'/(Nf·Vt)) − 1)                    forward transport
Iec  = Is·(exp(Vb'c'/(Nr·Vt)) − 1)                    reverse transport
Ibe  = Icc/Bf + Ise·(exp(Vb'e'/(Ne·Vt)) − 1)          base current, emitter junction
Ibc  = Iec/Br + Isc·(exp(Vb'c'/(Nc·Vt)) − 1)          base current, collector junction
Ict  = (Icc − Iec)/qb                                 collector-to-emitter transport

q1   = 1 / (1 − Vb'c'/Vaf − Vb'e'/Var)                base-width modulation (the Early effect)
q2   = Icc/Ikf + Iec/Ikr                              high-level injection
qb   = q1/2 · (1 + sqrt(1 + 4·q2))

Qbe  = Qj(Vb'e'; Cje,Vje,Mje) + Tff·Icc/qb            depletion + diffusion charge
Qbc  = Xcjc·Qj(Vb'c'; Cjc,Vjc,Mjc) + Tr·Iec
Tff  = Tf·(1 + Xtf·(Icc/(Icc+Itf))²·exp(Vb'c'/(1.44·Vtf)))
```

Every derivative of every one of those is computed **analytically** rather than by finite differences,
which matters inside a Newton loop precisely where the device is most nonlinear.

<div class="callout note">
<span class="label">Zero means "not modelled"</span>
<p><code>Vaf</code> and <code>Var</code> at zero mean the Early effect is switched off — never "the Early
voltage is zero volts". The same rule applies to <code>Ikf</code>/<code>Ikr</code> (no high-level
injection), <code>Ise</code>/<code>Isc</code> (no low-bias leakage) and to each of the three parasitic
resistances. This is the same convention the diode's <code>Bv</code> follows.</p>
</div>

**The base resistance is current-dependent.** With `Irb` given it follows the standard
conductivity-modulation relation, falling from `Rb` at zero base current towards `Rbm` at high current;
with `Irb` zero it follows `Rbm + (Rb − Rbm)/qb` instead, which is the same physics stated through the
base charge. Both are in the published model, and which one applies is decided by the parameter set.

**`Xcjc` splits the collector junction across the base resistance.** That fraction of `Cjc` sits on the
internal base node and the remainder runs from the *external* base to the internal collector — a real
distributed effect, and the reason a device's feedback capacitance does not simply see `Rb`. When `Rb`
is zero the two nodes are the same net and the halves add back to `Cjc`, so nothing special happens.

<div class="callout warn">
<span class="label">What is NOT modelled — read this before choosing a model</span>
<p><strong>The substrate junction</strong> (<code>Cjs</code>/<code>Vjs</code>/<code>Mjs</code>) — a
discrete RF transistor has no substrate terminal to attach it to, and adding a fourth pin would change
what the symbol means. <strong>Excess phase</strong> (<code>Ptf</code>) — it is a delay, and circuitRF's
weighting functions carry 1 and jω, not exp(−jωτ), so accepting the parameter would be accepting a value
that does nothing. <strong>Self-heating</strong> — the device temperature is a parameter, not a
solved node, so there is no electrothermal feedback. <strong>Package parasitics</strong> — the lead
inductances and package capacitances of a real part are separate components you place around the
transistor, not parameters of it. A parameter this model does not read is not offered in the palette.
If your application depends on any of the above, use a compiled model through
<a href="#veriloga">VerilogA</a> instead.</p>
</div>

<div class="callout note">
<span class="label">The defaults are a working device, not a placeholder</span>
<p>A freshly dragged transistor carries a complete small-signal RF silicon parameter set, so it
simulates at gigahertz frequencies before you have edited anything. Treat it as a <strong>starting
point</strong>: it is a generic device, not a model of any particular part, and the numbers should be
replaced with the ones for the transistor you actually have.</p>
</div>

#### n-p-n (BJT_NPN) {#bjtnpn}

{{symbol: bjt-npn}}

The emitter arrow points **out of** the base — conventional current leaving the emitter.

{{table: components/BjtNpn}}

#### p-n-p (BJT_PNP) {#bjtpnp}

{{symbol: bjt-pnp}}

The emitter arrow points **into** the base. Same equations, same parameter names, every voltage and
current negated — so a parameter set written for one polarity is used unchanged for the other.

{{table: components/BjtPnp}}


**Noise.** Base shot noise `2q·|Ib|` across the internal base–emitter junction and collector shot noise `2q·|Ic|`
across the internal collector–emitter, always on; flicker noise `Kf·|Ib|^Af/f` beside the base shot when `Kf` is set;
and thermal noise `4kT/R` across each of `Rb` (at its current-modulated value), `Re` and `Rc` that is present.

### The MOS transistor {#mos}

Two tiles — **NMOS1** and **PMOS1** — over one set of equations with one sign changed, arranged like
the bipolar pair rather than like the five FET laws. The `1` is the **level**: the Shichman–Hodges
square law, the original compact MOSFET model and the one every later level is written as a
departure from.

<div class="callout warn">
<span class="label">This transistor has FOUR pins. Wire the bulk.</span>
<p>Drain, gate, source and <strong>bulk</strong>. The bulk is a real terminal and not a convenience:
tying it internally to the source would silently delete the <strong>body effect</strong>, which is
what <code>Gamma</code> and <code>Phi</code> describe and which is worth hundreds of millivolts of
threshold in a circuit where the source does not sit at the substrate potential. A part whose bulk
really is tied to its source says so by wiring the pin — one wire, and then the schematic states
the fact instead of hiding it. Leave the pin unwired and the substrate floats, which solves, and is
a different circuit.</p>
</div>

#### What is modelled {#mos-equations}

```
Vth  = Vto + Gamma·(√(Phi − Vbs) − √Phi)
Vgt  = Vgs − Vth
Id   = 0                                              Vgt ≤ 0        cutoff
     = Beta·(Vgt − Vds/2)·Vds·(1 + Lambda·Vds)        Vds < Vgt      linear
     = (Beta/2)·Vgt²·(1 + Lambda·Vds)                 Vds ≥ Vgt      saturation
Beta = Kp·W/Leff,   Leff = L − 2·Ld
```

**The device is symmetric.** Which terminal acts as the drain is decided by the bias, not by the
schematic: drive `Vds` negative and circuitRF swaps the two ends and evaluates the law in the
orientation it is published in. A model that did not would return a plausible, wrong current for
every transmission gate and every passive mixer ever drawn.

**Both bulk junctions are real diodes**, with their own saturation currents, their own depletion
charge and their own sidewall term. They are what makes the substrate connection matter, and they
are why a bulk biased above the source or the drain draws enormous current — as it does in silicon.

**`Rd` and `Rs` are model parameters, not resistors you place.** A non-zero one moves the intrinsic
transistor onto an internal node circuitRF mints for it, so the schematic shows one device either
way. That node is a genuine unknown rather than something eliminated locally: at RF the ohmic
resistances are shunted by the junction and overlap capacitances, and collapsing them is exact at DC
and wrong in harmonic balance.

<div class="callout note">
<span class="label">Where a card states a process quantity instead of a device one</span>
<p>Several parameters come in pairs — <code>Kp</code> or <code>Uo</code>, <code>Gamma</code>/<code>Phi</code>
or <code>Nsub</code>, <code>Rd</code>/<code>Rs</code> or <code>Rsh</code> with <code>Nrd</code>/<code>Nrs</code>,
<code>Cbd</code>/<code>Cbs</code> or <code>Cj</code>/<code>Cjsw</code> with the junction areas. They are
not alternative spellings of one number: circuitRF derives the device quantity from the process one
only where the device quantity is absent, and a value you state always wins.</p>
</div>

#### The gate charge {#mos-charge}

The intrinsic gate charge is the **charge-based long-channel result**, not the Meyer capacitance set
that a transient simulator conventionally uses.

That difference matters here more than it does in a time-stepping simulator. Meyer's model states
three capacitances that each depend on more than one terminal voltage, so the charge they imply
depends on the **path** taken through the bias space — go once around a harmonic cycle and it does
not return to where it started, and a periodic steady-state solve has nothing to converge to.
Integrating the channel charge directly is conservative by construction, and its derivatives reduce
to exactly Meyer's capacitances wherever Meyer's are right: `Cox` at `Vds` = 0, two thirds of `Cox`
in saturation, zero in cutoff.

The channel charge is split **evenly** between the drain and the source. The alternative 40/60 split
is the better one in a switching transient; at RF both ends see the same signal through the same
channel resistance, and the even split is what keeps the device symmetric under the drain/source
swap above.

<div class="callout warn">
<span class="label">No <code>Tox</code> means no gate capacitance</span>
<p><code>Tox</code> is the only thing that sets the oxide capacitance, so a parameter set that does
not state one has <strong>no intrinsic gate charge at all</strong> — only the <code>Cgso</code>,
<code>Cgdo</code> and <code>Cgbo</code> overlaps remain. That is the published rule and circuitRF
does not invent a thickness to fill it, because there is nothing on the card to derive one from. It
is worth knowing before wondering where the gain went.</p>
</div>

<div class="callout warn">
<span class="label">What is NOT modelled — read this before choosing a model</span>
<p><strong>Subthreshold conduction</strong> (<code>Nfs</code>) — the classical law goes to exactly
zero at threshold, so a device biased there is being asked a question this model cannot answer.
<strong>Short-channel effects</strong> — drain-induced barrier lowering, mobility degradation,
velocity saturation and channel-length modulation done properly are what the higher levels add;
here <code>Lambda</code> is a single fitted output slope and nothing else.
<strong>Self-heating</strong> — the device temperature is a parameter, not a solved node.
A parameter this model does not read is not offered in the palette. If your application depends on
any of the above, use a compiled model through <a href="#veriloga">VerilogA</a> instead.</p>
</div>

<div class="callout note">
<span class="label">The defaults are a bare square-law device, on purpose</span>
<p>Unlike the bipolar tiles, a freshly dragged MOS transistor carries a threshold, a transconductance
parameter and a geometry, with every process quantity at zero. A MOS parameter set is a property of
a <strong>process</strong>, and there is no such thing as a representative one — inventing plausible
numbers here would put a specific fabricated transistor in the palette and let you simulate it
without ever noticing you had not supplied a model.</p>
</div>

#### n-channel (MOS1_N) {#mos1n}

{{symbol: mos1-n}}

The bulk arrow points **into** the channel — the substrate junction read the usual way. The channel
bar is drawn in three segments, the standard mark for an **enhancement** device: there is no channel
until the gate makes one, so the part is off at zero gate bias.

{{table: components/Mos1N}}

#### p-channel (MOS1_P) {#mos1p}

{{symbol: mos1-p}}

The bulk arrow points **out of** the channel. Same equations, same parameter names, every voltage,
current and charge negated — so `Vto` is stated as the card states it, negative for an ordinary
p-channel enhancement device, and circuitRF applies the sign itself.

{{table: components/Mos1P}}

#### Level 3: the short-channel law {#mos3}

**NMOS3** and **PMOS3** are the same four terminals and the same glyph over a different set of
equations — the semi-empirical short-channel model. Two more tiles rather than a `Level` parameter on
the level-1 ones, for the reason the five FET laws are five tiles: a level is a different law, and
its six parameters mean nothing to the other one.

Each parameter turns on exactly one mechanism and each is **off at zero**, so a level-3 card stating
two or three of them is an ordinary thing to import.

| Parameter | What it turns on |
|---|---|
| `Eta` | **Drain-induced barrier lowering** — the threshold falls as the drain is pulled up. This is what makes a short device's output conductance real, and it is why level 3 has no `Lambda`. |
| `Theta` | **Mobility degradation with gate field** — carriers pressed against the oxide scatter off it, so transconductance stops rising with gate drive. |
| `Vmax` | **Velocity saturation.** Carriers stop going faster, so the device saturates *earlier* than pinch-off would put it. |
| `Kappa` | **Channel-length modulation**, done as a real shortening of the channel rather than as a multiplier on the current. |
| `Xj` with `Nsub` | **Short-channel charge sharing** — the source and drain depletion regions take a share of the bulk charge the gate would otherwise hold, so the body effect weakens as the channel gets shorter. |
| `Delta` | The **narrow-width effect**, which pushes the threshold the other way. |

<div class="callout note">
<span class="label">Level 3 is not level 1 with extra terms switched off</span>
<p>Turn all six off and the square law does come back — but only on a device with <b>no body
effect</b>. The <b>bulk-charge factor</b> is itself a level-3 term: it replaces the square law's
plain <code>Vds/2</code> with <code>(1 + fb)·Vds/2</code>, and <code>fb</code> is driven by
<code>Gamma</code>, not by any of the six. So the two levels genuinely differ by around fifteen
percent of drain current on a device that states a body effect and nothing else. That is a real
difference between the two published laws, and worth knowing before comparing them.</p>
</div>

<div class="callout warn">
<span class="label"><code>Kappa</code> and <code>Xj</code> need <code>Nsub</code></span>
<p>Both are built from the substrate depletion width, and nothing but the doping supplies one. State
either without <code>Nsub</code> and it is carried, read, and inert — the import reports this when it
sees it, but a hand-edited device will not tell you.</p>
</div>

**Subthreshold conduction (`Nfs`) and impact ionisation are still absent**, exactly as at level 1.
The current goes to zero at threshold in both.

##### n-channel (MOS3_N) {#mos3n}

{{symbol: mos3-n}}

{{table: components/Mos3N}}

##### p-channel (MOS3_P) {#mos3p}

{{table: components/Mos3P}}


**Noise.** Channel thermal noise `4kT·GammaN·gm` across the channel, always on: `GammaN` is 2/3 for a long channel, so
the default is `(8/3)kT·gm`, and a short-channel device takes a larger value. (It is not called `Gamma`, which is the
body-effect coefficient.) Flicker noise `Kf·|Id|^Af/(Cox·L²·f)` when `Kf` is set and the card states `Tox`, which is
what gives `Cox`; and thermal noise across `Rd` and `Rs` when they are present.

### The vertical power MOSFET {#vdmos}

**NVDMOS** and **PVDMOS** — a *separate component* from the lateral MOS pair, not a setting of it.
**Three** pins, not four: the source-to-body short is inside the silicon, and that is exactly what
turns the substrate junction into a **body diode** between source and drain.

Three things a power MOSFET is chosen for are absent from the lateral model, and every one is what a
user is asking about when they reach for this part.

**The body diode is a component of the circuit, not a leakage path.** It is the freewheeling diode of
every half-bridge and the conduction path of every synchronous rectifier during dead time, and it
carries the full load current there. So it has its own saturation current, its own reverse recovery
charge (`Tt`) and its own **avalanche breakdown** (`Bv`) — a rated mode for this part, not a failure —
and its current is reported on its own branch, `I:M1:body`.

**The gate-drain capacitance collapses with drain bias, by one to two orders of magnitude.** That
collapse *is* the switching loss: the Miller plateau is the gate charge pouring into it while the
drain swings. `Cgdmax` and `Cgdmin` are the two ends of a data sheet's reverse-transfer curve and
`Vgdt` is how sharply it falls between them. A constant capacitance of either plateau value gets the
switching time wrong by the ratio of the two.

**The gate resistance `Rg` is in the drive path**, in series with a capacitance that large, so it sets
the switching speed as much as the drive current does.

<div class="callout note">
<span class="label">Third-quadrant conduction is not an edge case here</span>
<p>Pull the drain below the source with the gate <i>on</i> and the channel conducts in reverse,
shunting the body diode, so the drop is <code>I·Rds(on)</code> rather than a diode drop. That is
synchronous rectification, and it is what the part is bought for. circuitRF decides which end is
acting as the drain from the <b>bias</b> rather than from the schematic, so this comes out right
without anything being configured.</p>
</div>

<div class="callout warn">
<span class="label">What is NOT modelled</span>
<p><strong>Quasi-saturation</strong> — the drift region's own resistance modulating with current
needs a second internal node and a drift-region model this does not have; <code>Rd</code> stands in
for its low-current limit. <strong>Subthreshold conduction</strong> — the off-state leakage is
<code>Rds</code>, which you state. <strong>Self-heating</strong>, which for a power device is a real
omission: the junction temperature is a parameter, so a thermal model belongs around the part rather
than in it.</p>
</div>

#### n-channel (VDMOS_N) {#vdmosn}

{{symbol: vdmos-n}}

The bulk arm turns and joins the **source** lead instead of leaving as a fourth pin — that is the
source-to-body short — and the body diode is drawn explicitly on the right, conducting from source to
drain.

{{table: components/VdmosN}}

#### p-channel (VDMOS_P) {#vdmosp}

{{symbol: vdmos-p}}

{{table: components/VdmosP}}


**Noise.** Channel thermal noise `4kT·GammaN·gm`, always on (`GammaN` 2/3 by default); flicker noise `Kf·|Id|^Af/f`
when `Kf` is set (this model states no oxide geometry, so the density is the card's own); and thermal noise across each
of `Rg`, `Rd` and `Rs` that is present.

### The IGBT {#igbt}

**NIGBT** and **PIGBT** — an insulated-gate channel driving the base of a wide-base bipolar
transistor. That structure *is* the model, and it is what gets the device's two defining behaviours
right without either being fitted.

**The on-state voltage has a junction drop in it.** Current leaving the collector crosses the
bipolar's emitter-base junction on its way in, so `Vce(sat)` never falls below roughly a diode drop
however hard the gate is driven. That is the whole trade against a power MOSFET — worse at low
current, better at high, because the drop then stops growing.

**Turn-off has a current tail.** The charge stored in the wide base cannot be removed through the
gate; it recombines. `Tau` is that stored charge, and the tail is most of the turn-off loss. How the
current divides between the channel and the bipolar is set by `Bf`, and it is the bipolar's share
that is still flowing after the gate is off — `I:Q1:imos` and `I:Q1:ic` report the two separately.

**`Bv` is forward *break-over*, across the drift region** — the `V_CES` rating. Note the difference
from the [power MOSFET](#vdmos)'s `Bv`, which is an **avalanche** rating and a mode the part is
designed to survive: an IGBT's is a limit, and past it the drift region conducts and turns the
bipolar on with it. `Bv = 0` means not modelled, as everywhere else.

<div class="callout warn">
<span class="label">An IGBT does not conduct in reverse</span>
<p>That is structural rather than something switched off: with the collector below the emitter the
bipolar's junction is reverse-biased and there is no path. It is the opposite of the
<a href="#vdmos">power MOSFET</a>, whose body diode freewheels — and it is exactly why an IGBT
half-bridge needs a discrete anti-parallel diode and a MOSFET one does not. <b>Place one if the
circuit has one.</b></p>
</div>

<div class="callout warn">
<span class="label">Its parameters are data-sheet quantities, and a transport-model card cannot be imported</span>
<p>This is an <b>equivalent-circuit</b> model: its base is a lumped transit time rather than a solved
carrier distribution, so there is no moving depletion boundary, no conductivity modulation of the
drift region and no latch-up. Its parameters are therefore a threshold, a transconductance, a current
gain and a transit time — things a data sheet gives.</p>
<p>A <code>.model</code> card written for the published <b>ambipolar transport</b> model states
something else entirely: base width, doping, carrier lifetime, mobility. Neither set can be derived
from the other by renaming — that is a device-modelling extraction, not a mapping — so such a card is
<b>refused by name</b> rather than being given this device's defaults under the card's own name.
Enter the data sheet's numbers here, or run the card's own model through
<a href="#veriloga">VerilogA</a>.</p>
</div>

#### n-channel (IGBT_N) {#igbtn}

{{symbol: igbt-n}}

The input side is the MOS one — a gate bar standing off a broken (enhancement) channel bar — and the
output side carries the **bipolar's** emitter arrow. The arrow is not decoration: it is what stops a
reader taking this for a power MOSFET and expecting a body diode that is not there.

{{table: components/IgbtN}}

#### p-channel (IGBT_P) {#igbtp}

{{symbol: igbt-p}}

{{table: components/IgbtP}}

### Ideal Mixer (Mixer) {#mixer}

{{symbol: mixer}}

A three-port ideal mixer: what comes out of the IF port is the **product** of what goes into the RF
and LO ports. RF on the left, LO underneath, IF on the right — the three leads are not
interchangeable, which is why each one carries its name.

`v_IF (open circuit) = K · v_RF · v_LO`

You never type `K`. You state a conversion gain and the LO drive it holds at — `ConvGain` = −7 dB at
`Plo` = +7 dBm, straight off a datasheet — and circuitRF derives the multiplier constant from them,
using each port's impedance. `ConvGain` is a **single-sideband power** gain: negative is a loss.

**Both sidebands come out.** A product of two cosines is half the sum plus half the difference, so an
RF tone at 2 GHz against a 1.8 GHz LO puts equal power at 200 MHz *and* 3.8 GHz. The mixer does not
pick one for you; a single-sideband result comes from filtering what leaves the IF port, or from an
image-reject network built around two mixers — exactly as it does in hardware.

**Conversion gain tracks LO amplitude.** That is what a multiplier does, and it is why the gain is
quoted together with `Plo`. Drive the LO 3 dB harder than `Plo` and the conversion gain rises 3 dB;
drive it 3 dB softer and it falls. If the LO in your test bench is not delivering `Plo` to the LO
port, the mixer is not running at the gain you typed.

<div class="callout note">
<span class="label">Why it is a multiplier and not a switch</span>
<p>A real diode or FET mixer <b>commutates</b>: the LO switches the RF path rather than scaling it,
which is why a real mixer's conversion loss barely moves once the LO is hard enough to switch. An
ideal switching mixer is not expressible here — a component's law is a memoryless function of its
port voltages, and hard switching has a derivative no Newton step survives. The product is the ideal
mixing law that <i>is</i> expressible, and its LO dependence is stated above rather than hidden.</p>
</div>

#### Non-idealities

A freshly-placed mixer is ideal: the three isolations default to 200 dB and `IIP3` to 100 dBm, which
mean *none* and *never compresses*. Type a real number into any of them to turn that non-ideality on.

| Parameter | What it does |
|---|---|
| `Zrf` `Zlo` `Zif` | Each port is this resistance to its reference, and the IF output sits behind `Zif`. Change one and that port is mismatched — the first non-ideality most circuits notice. |
| `IsoLO_RF` | LO leaking backwards out of the RF port. It is a real voltage at a real port, so it mixes with the LO like anything else there. |
| `IsoLO_IF` | LO feedthrough at the IF port — usually the one that sets an IF filter's job. |
| `IsoRF_IF` | RF straight through to IF, unconverted. |
| `IIP3` | Input-referred third-order intercept at the RF port. Sets compression and IM3 together, through a soft limiter whose third-order term matches the intercept exactly. |

The limiter is a `tanh`, not the textbook `a₁x − a₃x³`. A bare cubic turns over and goes **negative**
past its peak, and harmonic balance then finds that root and converges cleanly onto a wrong answer.
`tanh` is monotone everywhere and has the same third-order term.

<div class="callout note">
<span class="label">What it does in an S-parameter run</span>
<p>It reports the <b>port matches and the three leakages, and no conversion at all</b> — and that is
the right answer rather than a missing one. S-parameters are a single-frequency measurement, and
conversion is the business of moving energy <i>between</i> frequencies. The arithmetic says the same
thing: circuitRF linearises a nonlinear device at its DC operating point, and the mixer's RF-to-IF
small-signal gain is proportional to the LO voltage, which at DC is zero. So an S-parameter sweep of
a mixer is a useful measurement of the thing S-parameters can measure — how well each port is
matched, and how much leaks between them.</p>
<p><b>Conversion gain comes from harmonic balance.</b> Drive the RF and LO ports as two tones, and
read the IF power at the mixing product you want. For conversion gain <i>versus</i> frequency, wrap
that harmonic-balance analysis in a <a href="simulations.html#parametric-sweep">parametric sweep</a>
of the RF frequency — that is the swept measurement an S-parameter run cannot be.</p>
</div>

The mixer is also a **System** block, and the class it belongs to — what the ideal blocks in a
system diagram can and cannot answer — is covered in
[System Components](system-components.html).

{{table: components/Mixer}}

### Differential Mixer (MixerD) {#mixerd}

{{symbol: mixer-d}}

The **same component** as [Mixer](#mixer) — same equations, same parameters, same everything — with
all six of its nets brought out as pins instead of three. Use it when a port's return is not ground.
Otherwise the single-ended tile is the identical circuit with three fewer wires to draw.

The pins are in ± pairs: `rf+` `rf−` on the left, `lo+` `lo−` along the bottom, `if+` `if−` on the
right. Swapping a pair inverts that port's voltage, which gives a circuit that still solves and is
wrong — so read the marks.

The box body is not a second opinion about what a mixer looks like: six leads cannot land on a
circle's edge on the connection grid. The ✕ is kept, and it is the whole of the family resemblance.

{{table: components/MixerD}}

### Compiled Verilog-A model (VerilogA) {#veriloga}

{{symbol: verilog-a}}

A compact model **you** supply: point it at Verilog-A source (`.va`, `.vams`) or an already-compiled
model (`.osdi`) and circuitRF runs it. No kit, no manifest, nothing to install. It is variadic — the
model decides how many terminals it has, so `Pins` sets how many the symbol draws. The body is
deliberately generic, because circuitRF does not know what the model *is*: drawing a transistor glyph
would assert something the file has not said. The **leads are named by the model** once the file has
been read, and numbered before that.

<div class="callout note">
<span class="label">This component has its own chapter</span>
<p>Installing a compiler and pointing circuitRF at it, the source-to-simulation walkthrough, loading a
fitted parameter set, the thermal terminal and when to leave it off, and exactly when circuitRF
rebuilds, are in <b><a href="veriloga.html">Compiled Verilog-A Models</a></b>. The entry here is the
glyph, the pins and the parameter table.</p>
</div>

{{table: components/VerilogA}}

### Composed FET model (ComposedFET) {#composedfet}

{{symbol: composed-fet}}

A transistor model built from measured or simulated device data, placed from its `.cmodel` file. The
[Model Composer](model-composer.html) writes one from data, and [Writing a .cmodel](cmodel.html) describes the file
for a script of your own:

```
ComposedFET:X1  g d s  File="gan_8x125.cmodel"  N=8
```

It simulates as the circuit it is: the model's extrinsic network as ordinary resistors, inductors,
capacitors and mutuals, and one nonlinear core on the intrinsic nets `gi`, `di` and `si`. So `V(X1.gi)`
is the intrinsic gate voltage, and each network element has a path of its own (`X1.rg`). `File` is
resolved the way an SnP's is.

`N` is the finger count; blank is the model's own. The core scales by `N/N0`, and each network element
by its rule — fixed, per finger, or inversely per finger. `m` places whole devices in parallel, so
`m=2 N=8` is two 8-finger devices.

A model over a temperature range follows the design's `temp`, held to that range. `Temp` (°C) holds one device at its
own temperature instead — the baseplate or heatsink it is mounted on — while the rest of the design stays at `temp`:

```
ComposedFET:X1  g d s  File="gan_8x125.cmodel"  N=8  Temp=85
```

A model extracted at one temperature is used as it is at any other, with one warning naming both.

#### The thermal pin, T {#composedfet-thermal-pin}

**T is neither an input nor an output.** It is a thermal *node*, wired exactly like an electrical one, but it
carries temperature and heat instead of voltage and current:

| On the T node | Means |
|---|---|
| its voltage, `V(X1.t)` | the device's temperature rise above `Temp` (or `temp` when that is blank), in °C |
| the current into it | heat, in W: the device puts its own dissipated power in |
| what sits between it and ground | the path that heat takes away |

The model's own thermal network (`Rth` in parallel with `Cth`, or its ladder) is already inside the device, from
`t` to ground. Currents and charges are evaluated at `Temp` plus the rise. So you **read** T to see how hot the
channel runs, and you **load** T to change how the heat leaves. A `Tj_max` limit on the instance
(`limits X1 Tj_max=200`) is read from the same node: `Temp` plus `V(X1.t)`, wired or not.

**When the T pin is there.** Only a model that self-heats has a thermal node, so only its symbol has the pin. A
freshly dropped ComposedFET has no `File` yet and shows three pins. **To get the fourth pin, set `File` to a
self-heating `.cmodel`** (one exported with self-heating on in the Model Composer's Thermal step). The standard
symbol then gains the lead on the right marked **T**, starting at a small open circle. Choosing a model that does not
self-heat takes the pin away again. A library symbol, such as `FetCurtice`, has only three pins whatever the model is.

**Left unwired**, T is no connection, and the device keeps its own thermal network. Its end shows an open box
rather than the red unconnected marker, because leaving it open is a valid choice. That is also the usual one:
you can plot `V(X1.t)` without wiring anything.

**Wired**, whatever you attach sits in parallel with the model's own network. A heatsink or mounting that adds its
own path to ambient is a resistor (°C/W) from T to ground:

```
ComposedFET:X1  g d s t  File="gan_8x125.cmodel"
R:RSINK  t 0  R=20
```

Here 20 °C/W in parallel with the model's own `Rth` lowers the device's total thermal resistance. Pin 4 is written to
the netlist only when something is wired to it. Binding four nets to a model that does not self-heat is refused at
Run.

To change the device's own thermal network instead of adding to it, use `Rth` (°C/W) and `Cth` (J/°C). They set
this device's thermal resistance and capacitance at its finger count, replacing the model's own values scaled to
`N`; blank keeps the model's. A model with a ladder of thermal poles scales every pole by the same factor. A model
that does not self-heat refuses them. The `SelfHeating` switch set to `false` keeps the device at its `Temp` with no
rise, and T, if wired, then sees none.

```
ComposedFET:X1  g d s  File="gan_8x125.cmodel"  N=8  Rth=40  Cth=2.5e-6
```

#### The symbol

The `Symbol` row in the Inspector is a drop-down list of the symbols this model can be drawn with:

- the first entry, which is blank in the file. It means the model's own symbol, or the standard FET symbol when the
  model names none, and it reads **FET (standard, with T pin)** for a self-heating model.
- the library FET symbols, whose pins are gate, drain and source, such as `FetCurtice` and `FetAngelov`.
- every `.csym` in the workspace whose pins fit: pins 1, 2 and 3 are `g`, `d` and `s`, and a pin 4 (the thermal node
  `t`) only for a model that self-heats.

The list follows `File`, so a `.csym` path is written relative to the `.cmodel`. A symbol that cannot be found draws
as the standard FET, with one warning.

Ten switches turn one part of the model off on one instance — the intrinsic charge, its nonlinearity (all of it,
or one capacitance at a time), gate lag, drain lag, self-heating and dispersion — without refitting anything:
[Switching parts of the model off](model-composer.html#switches). The model's architecture and its gate-lag and drain-lag
networks are drawn in [How traps work in the model](model-composer.html#trap-model).

{{table: components/ComposedFET}}

## System-level blocks

The blocks a **system block diagram** is drawn out of: the level above a transistor, where a signal
path is a chain of named boxes rather than a circuit. They share the mixer's drawing grammar — a
block reads left to right, inputs on the left and outputs on the right, and a block whose leads are
not interchangeable labels them, because connecting the wrong one gives a circuit that solves and is
wrong. Every one of them is in the palette's **System** filter, along with the two mixer tiles.

<div class="callout note">
<span class="label">These blocks have their own chapter</span>
<p>What each block is for, what "ideal by construction" costs you, which analysis answers which
question, and the whole of the passive-intermodulation story — the datasheet conversion, which
blocks can carry it, and how to give one to a block that cannot — are in
<b><a href="system-components.html">System Components</a></b>. Read that before placing one; the
entries below are the glyph, the pins and the parameter table.</p>
</div>


**Noise.** The extrinsic network is thermal at the device's own temperature, which includes the self-heating rise at
the operating point; the thermal network (`Rth`, `Cth`) carries heat, not current, and has no noise. The core's noise is
the model's optional `Noise` block: a drain temperature `Td` (noise current `4k·Td·gds` across the intrinsic
drain–source), a gate noise `TgRi` (noise current `4k·TgRi·ω²·Cgs²` across the intrinsic gate–source, with the core's own
Cgs at the bias; the gate temperature times an intrinsic resistance in series with Cgs, in kelvin-ohms at the base
periphery, scaled as a resistance), a gate temperature `Tg` (the temperature of the network's element named `Ri`), and
`Kf`/`Af`. Each of `Td`, `TgRi` and `Tg` is a constant, an equation or a table over the core's `vgs`, `vds` and
temperature. A model
without the block is complete; its core is named as noiseless. The [Model Composer](model-composer.html) fits the block
from measured noise parameters in its Noise step.

### Balun {#balun}

{{symbol: balun}}

A transformer between a single **unbalanced** port and a **balanced** pair. `UNB` is on the left;
`BAL+` and `BAL−` are on the right, and the `+`/`−` marks say which is which — swapping them inverts
the balanced signal, which is a circuit that still solves. `Zbal` is the impedance of **each**
balanced port to ground, so the differential impedance across the pair is twice it.

In depth: [System Components › Balun](system-components.html#balun).

{{table: components/Balun}}

### Circulator {#circulator}

{{symbol: circulator}}

A three-port non-reciprocal junction: power entering port 1 leaves at port 2, power entering port 2
leaves at port 3, and power entering port 3 leaves at port 1. **The arrow inside the circle is drawn
from the `Direction` parameter** — `CW` circulates 1 → 2 → 3 → 1 and `CCW` reverses it — so which way
a circulator turns is read off the schematic rather than out of a dialog. Terminate the unused port
and it is an isolator. It can carry a passive-intermod specification.

In depth: [System Components › Circulator](system-components.html#circulator).

{{table: components/Circulator}}

### Switch {#switch}

{{symbol: switch}}

An SPST switch. Its two pins are interchangeable, so they carry no names. **The blade is drawn in the
position `State` sets** — lifted at `0`, closed at `1` — which is what makes a swept `State`
readable on the page.

In depth: [System Components › Switch](system-components.html#switch).

{{table: components/Switch}}

### Transfer Switch (SwitchD) {#switchd}

{{symbol: switch-d}}

An SPDT switch: one common port on the left and two throws on the right. `State` selects the throw —
`1` or `2`, or `0` for both open — and the blade in the symbol points at it. Both switch tiles use
the `SW` instance prefix, so swapping one for the other does not renumber a schematic.

In depth: [System Components › Transfer Switch](system-components.html#switchd).

{{table: components/SwitchD}}

### Amplifier (Amp) {#amp}

{{symbol: amp}}

An ideal amplifier: `IN` on the left, `OUT` on the right. Nothing is drawn inside the triangle
because the gain belongs where a reader looks for a number — the label beside the symbol. It has no
bias pins and consumes no DC power, and one third-order intercept sets its intermodulation and its
compression together.

In depth: [System Components › Amplifier](system-components.html#amp).

{{table: components/Amp}}

### Directional Coupler {#coupler}

{{symbol: coupler}}

Four ports in the order a coupler is always specified: **1** in, **2** through, **3** coupled, **4**
isolated. The two arms run straight through the body, because that is what a coupler is — two lines
that happen to be close to one another. The arrow does real work: it is the whole of what separates
the coupled port from the isolated one, and a coupler drawn without it is ambiguous in exactly the
way that produces a silently wrong circuit.

In depth: [System Components › Directional Coupler](system-components.html#coupler).

{{table: components/Coupler}}

### 90° Hybrid (Hybrid90) {#hybrid90}

{{symbol: hybrid90}}

The same component as the coupler above, at 3.01 dB with the coupled port in quadrature. Same body,
same pins, same arrow; the phase written inside the frame is the difference, because the phase *is*
the difference.

In depth: [System Components › 90° Hybrid](system-components.html#hybrid90).

{{table: components/Hybrid90}}

### 180° Hybrid (Hybrid180) {#hybrid180}

{{symbol: hybrid180}}

The rat race: again the same component, at 3.01 dB with the coupled port in anti-phase — a sum port
and a difference port. Both hybrids share the `HYB` instance prefix with each other, and all three
tiles share one engine component.

In depth: [System Components › 180° Hybrid](system-components.html#hybrid180).

{{table: components/Hybrid180}}

### Filter {#filter}

{{symbol: filter}}

A two-port filter synthesised from a prototype — Butterworth, Chebyshev, inverse Chebyshev, Bessel,
Gaussian or elliptic, as lowpass, highpass, bandpass or bandstop. **Its symbol is the [Match](#match)
symbol** — the same picture, not a related one. Impedance matching is a form of filtering, the two
are built out of the same idea, and the library says so. The three stacked waves read as a frequency
axis with the highest at the top, and a slash is struck through every wave the network blocks,
following the `Form` parameter:

| `Form` | Struck | Passes |
|---|---|---|
| `Lowpass` | the top two | the lowest |
| `Bandpass` | the top and the bottom | the middle |
| `Highpass` | the bottom two | the highest |
| `Bandstop` | the middle | the lowest and the highest |

{{ui: filter-form-glyphs}}

The [LC Filter Designer](lc-filter-designer.html) builds the LC ladder for every family — elliptic of any
practical order and type included — and can snap each value onto a standard series or a library
part. This block stays the ideal response. Right-click a Filter and choose **Synthesise…** (or press
it in the properties) to open the Designer on it.

The parameters from `Ap` on are the **Designer's own settings**: the mask it sized the order for, how
it chose the order, how it built the ladder. Apply to Filter writes them so the Designer reopens on
exactly what it applied. The block's response reads none of them, and none of them reaches the
netlist, so a Filter simulates the same with or without them. They appear only on a Filter that
carries a design, and such a Filter is **locked**: every field but `IL` is greyed, and a change goes
through **Synthesise…**. On a Filter without a design, a row the chosen `Response` or `Form` does not
read is greyed, with the reason as its tooltip. The rows are listed in the Designer's own order.

Tell a filter from a matching network by its type label and its instance name — `FLT1` against `MN1`
— the same way the five FET laws, which also share one glyph, are told apart. `Order` is the
**prototype** order, so a 3rd-order bandpass is a 6th-degree network.

In depth: [System Components › Filter](system-components.html#filter).

{{table: components/Filter}}

### Attenuator {#atten}

{{symbol: atten}}

A fixed pad. Its two pins are interchangeable, so they carry no names, and the pinched bowtie reads
as "signal made smaller". The loss shows as the label beside the symbol. With a small loss and a
passive-intermod specification it is a **PIM generator** you can place in front of anything.

In depth: [System Components › Attenuator](system-components.html#atten).

{{table: components/Atten}}

### Delay {#delay}

{{symbol: delay}}

A pure time delay in a matched signal path: `S21 = S12 = e^(−jωT)`, no reflection and no loss. Its
two pins are interchangeable. The delay `T` shows as the label beside the symbol.
Its phase grows with frequency; for a phase that stays the same at every frequency, use a
[Phase Shifter](#phaseshifter).

In depth: [System Components › Delay](system-components.html#delay).

{{table: components/Delay}}

### Duplexer {#duplexer}

{{symbol: duplexer}}

An antenna port that splits into a transmit branch and a receive branch, each through its own
passband — which is what the glyph draws: one junction fanning into two filters, each wave stack
labelled with the arm it belongs to. `ANT` is on the left, `TX` and `RX` on the right. It takes a
complete filter specification per arm, and its isolation is a consequence of the two responses
meeting at one node rather than a parameter.

In depth: [System Components › Duplexer](system-components.html#duplexer).

{{table: components/Duplexer}}

### Phase Shifter {#phaseshifter}

{{symbol: phase-shifter}}

An ideal phase shifter: matched and reciprocal, flat in frequency, `S21 = S12 = 10^(−IL/20)·e^(−jφ)`. `Phase` is the phase it
delays the signal by, in degrees (`Phase=90` is `S21 = −j`), rounded to `360°/2^Bits` (`Bits=0` is continuous), and `Delay`
adds a true time delay on top. Lossless at `IL=0`; its noise is its loss. For a phased array's channel cell, or a bench that
steers its elements itself.

**Phase Shifter or [Delay](#delay)?** Both turn the phase of the signal through them; they differ in how that phase moves with
frequency. A Phase Shifter's phase is the same at every frequency, as a real phase shifter's is set to one value. A Delay's
phase grows in proportion to frequency, `−360°·f·T`. So an array steered with phase shifters points exactly where it was set
only at the frequency it was set for, and its beam swings away (squints) across a band; one steered with delays points the
same way at every frequency.

{{table: components/PhaseShifter}}

### Combiner {#combiner}

{{symbol: combiner}}

An N-way combiner, which read the other way is an N-way splitter: the common port `S` on the right and
the paths `1` to `N` down the left, as many pins as `N` asks for. Ideal: matched, reciprocal, the paths
isolated from each other, and frequency-flat. Every path takes `IL`; a path that needs its own loss or
phase gets an `IL[k]` or a `Phase[k]` row.

In depth: [System Components › Combiner](system-components.html#combiner).

{{table: components/Combiner}}

### Phased Antenna Array {#phasedarray}

{{symbol: phased-array}}

An antenna array built from an EM result: one element, a small sub-array, or the whole array solved once. In Elements
mode it has one pin per element, `Rows × Cols` of them, numbered row-major from the top left as seen from boresight, and
each pin is that element's port: wire a source, an amplifier or a feed network to it. Its pitch `dx`, `dy` is a length in
any unit, or an expression such as `0.5*lambda(f0)`. A `type=fields` analysis naming it gives the whole array's pattern.

With `Mode=feed` it has one pin, `F`, and the beamformer inside: the feed is split N ways and element `n` is driven
through its weight `Amp·e^(jφ)` (and a delay `Delay`), rounded to `PhaseBits` and `AttenStep`, then through its own copy
of the cell `Channel` names, if any (its first port in, its second out, placed as `PA1.ch[n]`). `Amp`, `Phase` and `Delay`
are evaluated once per element with `n`, `row`, `col`, `x` and `y` bound, so `Phase=steer(theta0,0,f0)` steers the beam and
`Amp=taylor(-30,4)` tapers it; `Phase[n]` sets one element's phase. Feed mode takes up to 4096 elements, and a sweep of
the steering VAR is an ordinary parametric sweep. `BeamNfDb(F1)` on the fields analysis is the noise figure from the
driving port to the beam's peak.

As a receiver, the elements' noise is what their patterns see: `Tsky` is the brightness above the horizon, in kelvin, a
temperature or an expression of the elevation `el` (`5+280*exp(-el/(5*pi/180))`), and `Tground` the brightness below it
where the record's pattern reaches there (a planar record's ground plane hides it). Left blank, both are the array's own
temperature, which is the noise any passive block has. A plane wave arriving at the array is `RxTheta[k]`, `RxPhi[k]`
(degrees), `RxPd[k]` (its power density, dBm/m²), `RxFreq[k]` and `RxPol[k]` (`theta`, `phi`, `rhcp`, `lhcp` or an angle
from θ̂ towards φ̂): each element receives it through its own pattern, and in harmonic balance and envelope runs it is a
tone like a 1-Tone source's, so a signal and an interferer pass through the channels together. An interferer reaches each
channel through the element's pattern and is only beamformed after it. With a fields analysis `F1` driven from the receive
port and an S-parameter analysis `NF1` with `Noise=yes`, `AntennaTempK(F1)`, `SystemTempK(F1, NF1)`, `GoverTDbK(F1, NF1)`
(dB/K), `SnrDb(F1, NF1, k, bandwidth)` for wave `k` and `NullDepthDb(F1, theta, phi)` read the receive side; all of them
work through amplifiers that only pass signal one way.

The symbol draws the aperture as seen from the front: a square per element up to 8 × 8 (a larger array shows its top-left
8 × 8 and its size), a triangular lattice's rows offset, an element switched off hollow. In Feed mode a beam leaves its right
side, tilted by θ0 with `θ0 30°  φ0 0°` written beside it when `Phase` (or `Delay`) is a `steer()`; in Elements mode its four
corner elements are numbered and hovering on a pin names its element, row, column and position. Values written as VARs are
read from the schematic's VAR blocks.

{{table: components/PhasedArray}}

## Annotation components

### Propagation Channel {#propagationchannel}

{{symbol: propagation-channel}}

Everything between a transmit antenna's terminals and a receive antenna's terminals that is not an antenna: path loss,
multipath and Doppler. Pin `tx` is the transmit antenna and pin `rx` the receive antenna, each over ground, and they are
not interchangeable. The channel is **one way**: it carries what arrives at `tx` to `rx` and sends nothing back, so its
S12 is 0. A reverse link is a second channel, and `Reverse=CH1` makes it the same path with its ends exchanged.

```
PropagationChannel:CH1 tx rx Distance=250 TxHeight=10 RxHeight=1.5 PathLoss=tworay TxGain=8 RxGain=0
```

- **Ends.** `TxGain` and `RxGain` are antenna gains in dBi, the same in every direction. `TxPattern` or `RxPattern` names one
  port of an EM result's far field instead, written `path#port`: that end then has the port's realized gain toward each
  ray and the port's S11 as its impedance, and its boresight points at the other end unless `TxAz`/`TxEl`/`TxRoll` say
  otherwise. `TxZ` and `RxZ` are the impedances the pins present (default 50 Ω). The receive pin's noise is its impedance
  at the antenna temperature `RxTant`, which defaults to the ambient temperature. The channel adds no noise of its own.
- **Geometry.** `Distance` is the horizontal distance between the ends in metres, at heights `TxHeight` and `RxHeight`.
  Write a bare number or `metre`: `m` means milli in every value, so `Distance=150 m` is refused rather than read as 15 cm. `TxPos` and `RxPos` place both ends as `x,y,z` instead. `TxVel` and `RxVel`,
  as `x,y,z` in m/s, give each ray its Doppler.
- **Large scale.** `PathLoss` is any model of the propagation library (`free`, `logdist`, `multislope`, `tworay`, `38901`,
  `P1238`, `P1411`, `P526`, `satellite`, `P1812`). Its parameters, and the added losses (gas, rain, clutter and the rest),
  are written beside it by the model's own names. A placed channel shows a dozen of its parameters; **+** in its
  Parameter dialog adds any other by name, with what it does. `Rain=fixed` adds the attenuation at the stated availability.
- **Drops.** Each channel is one drop, numbered by `Drop` under `Seed`. A drop draws the shadowing from the model's σ (in dB,
  added to the loss; `Shadowing=off` holds it at 0). It also draws the line-of-sight state from the model's probability when
  `Los=auto`, and with `Rain=drawn` a time percentage, taking the rain exceeded for it. That rain is zero beyond P.530's 1 %
  or P.618's 5 %. Every draw depends only on `Seed`, `Drop` and the channel's name, so drop 37 alone equals drop 37 in a sweep.
  The run reports `link:CH1:Shadowing_dB`, `LosState` (1, 0, or NaN when not drawn) and `RainTime_pct`.
- **Scenario drops.** `Multipath=scenario` with `PathLoss=38901` draws a TR 38.901 drop for the ends' geometry, with the
  transmit end as the base station. Each drop draws the scenario's correlated large-scale parameters (shadowing, K, delay and
  angle spreads), then its clusters' delays, powers and angles, 20 rays a cluster, their cross-polar ratios and phases. The
  run reports them as `DS_s`, `ASD_deg`, `ASA_deg`, `ZSD_deg`, `ZSA_deg` and `K_dB`. The spreads, K and Doppler come from
  the scenario, so `DelaySpread`, `KFactor`, the angle spreads, `Fading`, `Velocity` and `fD` don't apply to it.
- **Satellite states.** `States=p681` on `PathLoss=satellite` applies ITU-R P.681's land mobile-satellite model. The link
  moves between a GOOD state (line of sight and light shadowing) and a BAD state (heavy shadowing and blockage). Each state
  has lognormal event lengths and its own Loo statistics: a lognormal direct signal plus Rayleigh multipath. The parameter
  set is the one for `StateEnvironment` nearest the frequency and elevation, valid from 1.5 to 20 GHz above 20°. The terminal
  moves at `Velocity` (m/s); still, the drop is one state. The run reports `State` (1 GOOD, 0 BAD) and, in an envelope run,
  `StateGood_frac`. P.681's current edition has two states, not three.
- **Monte Carlo.** A sweep over `Drop` is the Monte Carlo: `Drop=drop` on the channel, a variable `drop`, and
  `analysis MC type=parametric_sweep Var=drop Start=1 Stop=500 Step=1 Inner=ENV1`. `outage_over(x, threshold, "drop")`
  gives the fraction of drops below a threshold, with its 95 % interval as `lo` and `hi`. `cdf`, `pctl_over`, `mean_over`,
  `std_over` and `yield_over` work over the same axis. In an envelope sweep, a transmit side that is the same in every
  drop is solved once. Each later drop solves only its receive side, driven by the recorded transmit waves, and the result
  is the same as solving both. A transmit array whose beam the channel picks per drop is solved once per distinct beam.
  The run says how many drops reused it. A DC supply shared by both sides prevents this. The receive side is still solved
  in every drop. A receive array whose channel cells are identical and linear is replaced by its feed for the run: the
  reflection the closed array presents, with the rays arriving there, so a drop of a 1 µs record into 4096 elements takes
  seconds. The run says so; a run with `Noise=yes` keeps the array, whose cells' noise is part of it. Nonlinear cells are
  solved element by element: about 4 s a drop at 64 elements and a minute at 256, so a Monte Carlo over many drops into 1024
  or more nonlinear elements is impractical.
- **Rays.** `Multipath=none` uses the rays of the geometry: the line of sight, plus the ground ray for `tworay`.
  `Multipath=tdl` uses a tapped delay line named by `Profile=`. `Multipath=file` reads taps from `File=`, a CSV whose
  header names `delay (ns)`, `power (dB)`, and optionally `phase (deg)`, `doppler (Hz)`, `k (dB)` and `spectrum`. A sampled
  impulse response writes `re` and `im` in place of power and phase. Each row is one tap, with its delay in excess of the
  line of sight. A file whose powers don't sum to 1 is normalized, and the run says by how much: the large-scale loss
  carries the mean power.
- **Tapped delay lines.** `Profile=` is one of TR 38.901's `TDL-A` to `TDL-E`, TS 36.104's `EPA`, `EVA` and `ETU`,
  ITU-R M.1225's `PedA`, `PedB`, `VehA` and `VehB`, or TR 38.811's `NTN-TDL-A` to `NTN-TDL-D`. Each table is embedded with its
  document's edition. The TDL and NTN-TDL delays are normalized, so `DelaySpread` (in seconds) is required for them and
  their delays are scaled until the RMS delay spread equals it exactly. The tables in ns are used as printed unless
  `DelaySpread` is stated. `TDL-D`, `TDL-E`, `NTN-TDL-C` and `NTN-TDL-D` have a line-of-sight tap, and `KFactor` (dB)
  rescales them as TR 38.901 §7.7.6 describes. A terrain profile for `P526` or `P1812` is written `Terrain=`.
- **Array ends.** `Tx=PA1` or `Rx=PA1` names a Phased Antenna Array (either mode). That end is the array's own elements:
  their patterns, their positions, and an orientation from `TxAz`/`TxEl`/`TxRoll` (or `Rx…`), facing the other end when
  unstated. Such an end has no pin, so the symbol draws only the pins that remain, and the two kinds mix (a pin source
  into an array, an array into a pin, or array to array). The coupling is stamped as two unknowns per ray, never as a matrix of
  receive elements by transmit elements, and a receive element takes exactly the wave PAA-7's incident wave from that
  direction gives it. Several channels may end on one array; their waves add on its elements. `check` and the run warn when
  the ends are closer than 2D²/λ for an array's aperture D. An EM Field Data block may be an end too, each port radiating and
  receiving through its record's pattern, in S-parameter and harmonic-balance runs (an envelope run refuses it for now).
- **Receive arrays on the fast path.** A Feed-mode receive array whose channel cells are identical and linear (the conditions
  the Phased Array's fast path states) takes each channel's rays as one source at its feed instead of on every element. The
  result is the same, and the run says whether this happened and why. A harmonic-balance run then reports
  `link:CH1:FeedPower_dBm`, the power that channel alone delivers at the feed into a matched load. For an array several
  channels reach, it also reports `link:PA1:SIR_dB[channel]`, each one's power over the sum of the others'. The array's own
  noise at the feed comes from the S-parameter noise analysis (`SystemTempK`).
- **Clustered delay lines and ray lists.** `Multipath=cdl` with `Profile=` one of TR 38.901's `CDL-A` to `CDL-E` or TR 38.811's
  `NTN-CDL-A` to `NTN-CDL-D` gives rays with directions and polarization. Their delays are scaled to `DelaySpread`, the
  angle spreads to `ASD`, `ASA`, `ZSD` and `ZSA` (degrees) when stated, and the clusters are turned so the line-of-sight
  cluster lies on the line between the ends. `Multipath=rays` reads a ray list from `File=` with
  `delay (ns), power (dB), theta_d (deg), phi_d (deg), theta_a (deg), phi_a (deg)`, and optionally `xpr (dB)` or a 2×2 matrix
  (`tt_re`, `tt_im`, … `pp_im`). The angles are in the global frame, or in each end's own frame with `RayFrame=ends`. Each
  such ray's Doppler comes from `TxVel`, `RxVel` and its own directions.
- **Beam.** When an end is a Feed-mode array whose `Phase` is a `steer()`, the run picks its beam through this channel.
  Each end's candidates are a grid in (u, v), one beamwidth apart, reaching out to `ScanLimit` (60° by default). Each candidate goes through
  the array's own `steer()` and `PhaseBits`, or `Codebook=` names a CSV of `theta, phi` in degrees (a third column `tx`, `rx` or `both`
  picks the end). Every pair of candidates is scored by the power the array factors and the centre element's pattern carry through the
  drop's rays at `TimeOffset`, averaged across the signal's band in an envelope run. `BeamSearch=exhaustive` scores every pair;
  `alternating`, the default past a million pairs, fixes one end and picks the other's best, then the reverse. `BeamSelect=auto` (the
  default) takes the strongest pair. `rank` with `BeamRank=n` takes the n-th strongest distinct pair: a pair within one beamwidth of a
  stronger one at both ends is the same path and isn't counted. `index` with `TxBeam=`/`RxBeam=` takes a codebook entry (a number from 1)
  or a direction `(θ, φ)`. `manual` keeps the arrays' own weights. The beam is set for the run only, without elaborating
  again: the schematic keeps its `steer()`. `auto`, `rank` or `index` written on an array whose weights aren't a `steer()` is
  refused. Left blank on such an array, the weights are used as written. The run reports `link:CH1:Beam_dB[pair]`, `BeamRank[pair]`, `BeamTx[pair]` and
  `BeamRx[pair]` (the two codebook entries) for every pair scored, strongest first, the codebooks as `TxCodebook_deg` and `RxCodebook_deg`,
  and `BeamChosen`, `TxBeam_deg` and `RxBeam_deg`. It also reports `BeamBound_dB`, the best any phase-only weights could do
  through these rays, and `BeamCodebookLoss_dB`, the chosen pair's shortfall against it. `explain --analysis` lists the same. In the
  Phased Array tool, the **Channel** tab of an array that is a channel end draws the drop's rays and the candidates on the (u, v) map and
  lists the ranked pairs. A click on a pair or a ray selects it (`BeamSelect=index`). **Apply** writes the directions into the arrays'
  `steer()` and sets `BeamSelect=manual`. Each is one undo step, and the drop slider only shows another realization.
- **Polarization.** Each ray carries its 2×2 polarization matrix (the line of sight's is diag(1, −1)). A gain end's
  polarization is `TxPol`/`RxPol` (`theta`, `phi`, `rhcp`, `lhcp` or an angle) in its own frame, or matched to the other end
  along the line of sight when unstated. `Faraday=` (degrees) rotates every ray's field. On a satellite path with
  `Ionosphere=on`, P.531's rotation is applied this way whenever an end has a polarization, and its polarization-loss
  term is then dropped.
- **Fading.** `Fading=rayleigh`, `rician` (with `KFactor`, a line-of-sight component at 0.7 f_D and its own phase) or
  `nakagami` (with `NakagamiM`) makes each tap's gain fade. Left blank, a profile's taps fade as the profile says, and
  `none` or a plain file stays static. `Doppler=classical`, `flat`, `gaussian` or `los` is the Doppler spectrum. The
  maximum Doppler is `fD`, or `Velocity` (m/s) times the carrier over c, or the ends' relative speed from `TxVel` and
  `RxVel`. Each tap is a sum of `Sinusoids` sinusoids (64 by default). Every draw comes from `Seed` and `Drop`, so drop 37
  run alone is the same as drop 37 inside a sweep over `Drop`, and adding a tap leaves the other taps unchanged.

What each analysis sees:

| Analysis | The channel |
|---|---|
| S-parameter, noise | A two-port frozen at `TimeOffset`: S21 = H(f), S12 = 0, S11 and S22 the ends' impedances |
| Harmonic balance | The same frozen H at every tone, each at its own frequency, with no Doppler shift and the fading frozen |
| Envelope | Every ray's delayed transmit wave, rotated, scaled, faded and turned by its Doppler, drives the receive pin |

H(f) is λ/(4πd) times the model's loss in excess of free space, times each ray's gain, delay and antenna gains, summed over
the rays. d is the distance the model uses (the slant range on a satellite path). The excess loss is the model's at `f0`:
the stated `f0`, otherwise the run's carrier, otherwise each frequency asked. The free-space part follows λ at every
frequency. The bulk delay d/c (3.3 µs at 1 km) is reported and never simulated. In an envelope run the channel adds one
step of latency plus each ray's excess delay, reads only steps already solved, and leaves the receive side's first
latency out of every measurement. A cycle of channels in an envelope bench is refused, and so is a receive pin driven by
two channels.

Each run adds the loss breakdown, the total path loss, the bulk delay, the common Doppler and the rays to its result,
as `link:CH1:Loss_dB`, `link:CH1:PathLoss_dB`, `Delay0_s`, `Doppler0_Hz` and its rate `Drift0_Hzps` (a satellite pass's), and the rest; `link:CH1:Gain_dB`, the drop's 20·log10|H| at the
reference frequency with the antenna gains, shadowing and fading in it; and, with `Rain`, `link:CH1:Rain_dB`, the rain
term alone. A measurement reads any of them as `SP1.link("CH1", "Gain_dB")`, over every sweep axis of the run. It also adds the small scale: `RmsDelaySpread_s`,
`CoherenceBandwidth_Hz`, `fD_Hz`, the coherence time `Tc_s` (where the correlation first falls to one half, 0.24/f_D for
the classical spectrum), `PowerDelayProfile_dB`, the drop's `DopplerSpectrum_dB`, and `TapGain` over the record. An
envelope run adds `H` across the signal's band over the record, `fDxTrecord` and `fDoverSCS`, and the **Signal quality**
preset then draws the power-delay profile and the Doppler spectrum under its table. With `Equalizer=genie` the equalizer
divides by the channel's own H(f, t), fading included, so what remains is the inter-carrier interference the fading
causes within each symbol. `explain --analysis` states the same, with the envelope regime: the Doppler spread and
coherence time against the record and the subcarrier spacing, and the coherence bandwidth against the signal's.

{{table: components/PropagationChannel}}

### Variables (VAR) {#var}

{{symbol: var}}

A port-less annotation holding `name = expression` variable definitions, scoped to where it is placed
— global at the test bench top, or local inside a cell. Variables are sweepable. Edit the rows in the
multi-line text editor by double-clicking the VAR. No fixed parameters.

**Parameters to Variables** on the right-click menu of one or more selected parts (a placed PCell or designed cell, an
MLIN, any part) makes the variables for you: each parameter holding a plain number becomes a row
`<Designator>_<Parameter>` (`X1_W`) of one new VAR block placed beside the first part, with the value and unit the part
had, and the part's parameter then reads that name. A placed cell also gets a row for each parameter its `.ccell` declares that the instance does not set, at the cell's default, and the instance then sets it to that name. Words, choices, files and values that are already expressions are
left alone; a name already taken gets a numeric suffix. It is one undo step.

### Measurements (MEAS) {#meas}

{{symbol: meas}}

A port-less annotation holding `name = expression` measurement equations, evaluated after a run — for
example `Pout_dBm = 10*log10(...)`. Measurements attach at the top test-bench level only. Edit the rows
in the same multi-line editor as VAR. No fixed parameters.

How to write one: [Measurements](measurements.html) covers reading an analysis's results (nodes,
probes, harmonics, sweeps and frequency), and [Expressions](expressions.html) covers the language
itself: [operators](expressions.html#operators), [functions](expressions.html#constants) and
[units](expressions.html#units). The editor's **Help** button opens the first of these.

---

## The full component list

{{table: components}}

---

See also: [Dynamic symbols (SDD / ZPort / SnP)](dynamic-symbols.html) ·
[Nonlinear Capacitor & C–V Editor](nonlinear-capacitor.html) ·
[Pins, Ports & Terms](pins-ports-terms.html) · [Netlist format](netlist.html).

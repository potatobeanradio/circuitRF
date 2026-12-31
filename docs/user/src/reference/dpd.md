---
title: Digital Predistortion
slug: reference/dpd.html
doc-kind: Reference Guide
breadcrumb: Docs > Reference > Digital Predistortion
lede: A DPD analysis learns a predistorter for the power amplifier in your schematic, with the modulated signal of a MOD_Source, and reports ACPR, EVM, power and efficiency without and with it.
keywords: DPD, digital predistortion, predistorter, linearization, linearisation, ACPR, ACLR, EVM, NMSE, CFR, crest factor reduction, PAPR, memory polynomial, MP, GMP, Volterra, DDR, MDDR, MVolterra, DVR, neural network, RVTDNN, ARVTDNN, R2TDNN, ILA, DLA, ILC, indirect learning, direct learning, iterative learning control, multi-band, dual-band, concurrent, 2-D DPD, sub-band, IM3, lattice, correction bandwidth, impairments, DAC, ADC, IQ imbalance, LO leakage, phase noise, observation receiver, RF points, model sweep, Pareto, drive, compression, Doherty
---

<nav class="toc">
<h2>On this page</h2>
<ol>
<li><a href="#what">What a DPD analysis does</a></li>
<li><a href="#setup">Setting one up</a></li>
<li><a href="#drive">The drive</a></li>
<li><a href="#models">The models</a></li>
<li><a href="#learning">Learning</a></li>
<li><a href="#cfr">CFR and the correction bandwidth</a></li>
<li><a href="#bands">Several carriers</a></li>
<li><a href="#impairments">Impairments</a></li>
<li><a href="#advanced">Advanced settings</a></li>
<li><a href="#sweeps">Sweeps</a></li>
<li><a href="#records">What a run records</a></li>
<li><a href="#examples">The examples</a></li>
<li><a href="#cli">From the command line</a></li>
<li><a href="#references">References</a></li>
</ol>
</nav>

## What a DPD analysis does {#what}

A DPD analysis wraps an [envelope analysis](simulations.html#envelope) of the same test bench. The envelope run is
the measurement: the circuit between the MOD_Source and the output probe is the amplifier the predistorter learns.

<figure class="fig">
<svg viewBox="0 0 680 220" role="img" aria-label="DPD block diagram: the MOD_Source signal goes through CFR and the predistorter into the circuit; the output, divided by the gain, and the reference feed the learning, which updates the predistorter" style="width:100%;height:auto">
  <defs><marker id="dpd-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0 L10 5 L0 10 z" fill="var(--text)"/></marker></defs>
  <g stroke="var(--border)" stroke-width="1.4" fill="var(--surface)">
    <rect x="16" y="46" width="104" height="60" rx="6"/>
    <rect x="148" y="46" width="80" height="60" rx="6"/>
    <rect x="262" y="46" width="104" height="60" rx="6" stroke="var(--accent)" stroke-width="1.8"/>
    <rect x="400" y="46" width="124" height="60" rx="6"/>
    <rect x="558" y="46" width="106" height="60" rx="6"/>
    <rect x="262" y="148" width="104" height="52" rx="6"/>
  </g>
  <g fill="none" stroke="var(--text)" stroke-width="1.6" marker-end="url(#dpd-arrow)">
    <path d="M120 76 H 146"/>
    <path d="M228 76 H 260"/>
    <path d="M366 76 H 398"/>
    <path d="M524 76 H 556"/>
    <path d="M611 106 V 174 H 368"/>
    <path d="M245 76 V 174 H 260"/>
    <path d="M314 148 V 108"/>
  </g>
  <circle cx="245" cy="76" r="3.5" fill="var(--text)"/>
  <g font-family="var(--font-sans)" font-size="14" fill="var(--text)" text-anchor="middle">
    <text x="68" y="73">MOD_Source</text><text x="68" y="91" fill="var(--muted)">signal</text>
    <text x="188" y="73">CFR</text><text x="188" y="91" fill="var(--muted)">PAPR limit</text>
    <text x="314" y="73">DPD</text><text x="314" y="91" fill="var(--muted)">model</text>
    <text x="462" y="73">Circuit</text><text x="462" y="91" fill="var(--muted)">envelope run</text>
    <text x="611" y="73">Output</text><text x="611" y="91" fill="var(--muted)">IProbe</text>
    <text x="314" y="179">Learning</text>
    <text x="245" y="66" fill="var(--accent)">x</text>
    <text x="382" y="66" fill="var(--accent)">u</text>
    <text x="540" y="66" fill="var(--accent)">y</text>
    <text x="490" y="166" fill="var(--accent)">y / G</text>
    <text x="352" y="132" text-anchor="start" fill="var(--muted)">coefficients</text>
  </g>
</svg>
<figcaption>One learning iteration. The reference <code>x</code> and the output divided by the gain, <code>y / G</code>, are
compared; the learning updates the predistorter, whose output <code>u</code> the MOD_Source plays in the next envelope run.</figcaption>
</figure>

Each learning iteration is one envelope run:

1. The reference signal from the MOD_Source is limited to a target PAPR ([CFR](#cfr)).
2. The predistorter turns it into the drive the MOD_Source plays.
3. The envelope run simulates the circuit with that drive.
4. The output is compared with the reference, and the predistorter is learned again.

The first run has no predistorter. The result holds both states, **No DPD** and **DPD**, at the same output power,
so every plot compares them directly. The best iteration is kept, not the last.

## Setting one up {#setup}

The bench needs a MOD_Source at the input, an IProbe at the output and one envelope analysis. Add a DPD analysis
(**Simulate ▸ Setup Analyses**, type **DPD**). It finds the only MOD_Source, IProbe and envelope analysis by itself;
name them when the bench has more than one. Set the drive and press **Simulate**. Every other setting has a working
default.

{{ui: dpd-editor-setup}}

The settings are on five tabs. A greyed field does not apply to the current choice.

| Tab | Holds |
|---|---|
| **Setup** | The envelope analysis, the output, the drive, the CFR and the correction bandwidth. |
| **Model** | The predistorter, its order and memory, the learning method, the iterations and term pruning. |
| **Bands** | Multi-band DPD for 2 to 4 carriers, and how the amplifier is simulated for them. |
| **Impairments** | Transmitter, observation-receiver and IQ errors. |
| **Advanced** | Step and stop rules, the solver, how the drive is found, RF points and the model sweep. |

The line above the tabs sums up the analysis: `MP K9 M4 · ILA x6 · P4dB back-off · CFR 8 dB · PA envelope auto`.

## The drive {#drive}

| Drive | The input power |
|---|---|
| **compression** | The output power at **Comp** dB of gain compression (4 dB by default), backed off by the signal's PAPR. |
| **pout** | Set to reach the target average output power **Pout**. |
| **pin** | The stated available input power **Pin**; blank is the MOD_Source's Pavg. |

For **compression** and **pout** the input power is found from a harmonic-balance power sweep at the carrier, which
takes seconds. The run without DPD then checks the output power. If it is more than **Pout tol.** (0.5 dB) off, the drive
is corrected once from that run. The output power lands near the target, not on it.

The run prints the amplifier's average gain. Enter it as **Known gain** to skip the sweep on the next run of the same
design. **Find drive = signal** finds the drive from one full envelope run with the signal instead.

## The models {#models}

| Model | Stands for | Idea | Reference |
|---|---|---|---|
| **Memoryless** | | One gain and phase curve, no memory. | |
| **MP** | Memory Polynomial | One curve for each delayed sample. The usual first choice. | [[1]](#ref1), [[2]](#ref2) |
| **GMP** | Generalized Memory Polynomial | MP, plus terms that mix a sample with the envelope of its neighbours. | [[3]](#ref3) |
| **Volterra** | Volterra series | Every product of delayed samples, odd orders. | [[4]](#ref4) |
| **MVolterra** | Modified Volterra | Volterra with the even orders added. | [[4]](#ref4), [[6]](#ref6) |
| **DDR** | Dynamic Deviation Reduction | Volterra, keeping only products with at most **R** delayed factors. | [[5]](#ref5) |
| **MDDR** | Modified DDR | DDR with the even orders added. | [[5]](#ref5), [[6]](#ref6) |
| **DVR** | Decomposed Vector Rotation | A gain curve built from straight pieces between **K** magnitude thresholds. Suits amplifiers whose gain turns sharply, such as a Doherty. | [[7]](#ref7) |
| **RVTDNN** | Real-Valued Time-Delay Neural Network | A neural network fed with I and Q of **M** taps. | [[8]](#ref8) |
| **ARVTDNN** | Augmented RVTDNN | The same network, also fed with the envelope. | [[9]](#ref9) |
| **R2TDNN** | Residual RVTDNN | The signal passes around the network; the network learns only the correction. | [[10]](#ref10) |

**K** is the order (the number of thresholds for DVR) and **M** the memory in taps. A neural network takes **NN
layers**, **Epochs** and a learning rate instead of K. **Odd orders only** keeps the odd terms of a polynomial model.
**Prune** (**omp** or **lasso**) keeps only the terms that help.

## Learning {#learning}

| Learning | How the coefficients are found |
|---|---|
| **ILA** | Indirect learning [[11]](#ref11): the inverse is fitted on the amplifier's output and copied in front of it. The default. |
| **DLA** | Direct learning [[12]](#ref12): the predistorter is moved by a damped Gauss-Newton step on the true output error. |
| **ILC** | Iterative learning control [[13]](#ref13): the best input is found sample by sample, then the model is fitted to it (**Fit model**). Without the fit, it shows the best correction the amplifier allows. |

If ILA's ACLR gets worse from one iteration to the next, try **DLA**: a large change of phase with power and a wide signal can make ILA overshoot on an amplifier that DLA corrects.

**Iterations** is the most learning runs. A run stops early when the NMSE changes by less than **Stop NMSE**, and goes
back to the best iteration when it gets worse by **Rollback**. **0** learns nothing: the run finds the drive, reduces the crest and plays the signal once,
for the average power, efficiency and currents without a predistorter. The solver is least squares by default; **ridge**,
**rls** and **lms** are the alternatives.

## CFR and the correction bandwidth {#cfr}

**CFR PAPR** limits the reference to this PAPR (8 dB by default) before the predistorter, with the
[Signal Designer](signal-designer.html)'s peak cancellation; **off** keeps the signal as it is. The EVM is reported
twice: against the original symbols, which includes the CFR error, and against the DPD input, which leaves it out.

**Correction BW** is **full** by default: the whole DPD sample rate is corrected, which gives a smooth spectrum. A
bandwidth in hertz corrects only inside it, with a raised-cosine taper beyond: for a 20 MHz carrier, `60e6` corrects
the channel and ACPR1, `100e6` ACPR2 as well.

## Several carriers {#bands}

{{ui: dpd-editor-bands}}

With 2 to 4 MOD_Source carriers, **Multi-band DPD** gives each carrier its own predistorter, which sees every carrier's
envelope (2-D DPD [[14]](#ref14), extended to N bands). Each band runs at its own lower sample rate. With 3 or 4
carriers it adds the mixing products that land on or next to a carrier.

| Choice | What it does |
|---|---|
| One wide DPD | Multi-band off: one predistorter over the whole span. |
| Multi-band | One predistorter per carrier. |
| Multi-band + **Sub-band** | Two carriers: the IM3 bands are corrected as well [[15]](#ref15). |

**PA envelope** sets how the amplifier is simulated. **single** runs one envelope over every carrier. **lattice** runs
two widely spaced carrier groups each on its own fundamental. **auto** takes **single**, the faster one, unless a
multi-band DPD has two bands so far apart that one envelope over them would not fit in memory. A one-wide DPD needs
**single**: the lattice plays only the two bands, so drive between them is lost.

## Impairments {#impairments}

| Page | Errors |
|---|---|
| **Transmitter** | DAC resolution, full scale, filter and zero-order hold; baseband filter; IQ gain, phase and skew; LO leakage; phase noise; carrier frequency offset. |
| **Observation receiver** | Filter, ADC resolution and full scale, IQ errors, DC offset, its own phase noise, noise (SNR) and gain error. |
| **IQ correction** | Conjugate terms in the predistorter (**ConjK**, **ConjM**) [[16]](#ref16), or a separate widely linear corrector. |

All are off by default. The noise is drawn from **ImpSeed**, so a run repeats.

## Advanced settings {#advanced}

{{ui: dpd-editor-advanced}}

**RF points** is the number of time points per RF cycle on which the device equations are evaluated in each amplifier
run: **auto** (64), **32** or **16**. A device that turns on sharply inside the cycle, such as the peaking stage of a
Doherty, needs 64. Fewer points run faster and use less memory, but can leave an error that no predistorter corrects.
The envelope analysis run on its own is not affected.

**Rate** is the DPD sample rate: **auto** is the smallest 1.92 MHz × 2<sup>k</sup> rate of at least 12 times the signal
bandwidth (245.76 MHz for a 20 MHz carrier). An amplifier with a driver can distort over a wider band than a low
rate covers. What lies outside cannot be corrected and folds back into the band as a flat floor. The run then says
*what is left is flat over the DPD's band*, and a higher Rate helps where more taps, terms or iterations do not. **Node A** applies the DPD at a node inside the circuit, such as a
final stage's gate, instead of at the source.

## Sweeps {#sweeps}

**Model sweep = models** fits every model in **Families** × **K list** × **M list** to the DPD run, without extra
circuit runs, and marks the accuracy against coefficient count on a Pareto front. **Verify in loop** learns the best
few again in the circuit.

A [parametric sweep](simulations.html#parametric-sweep) can wrap a DPD analysis. Any numeric setting may be a variable
of the bench, such as `Pout=Pset` or `K=order`, and every result gets the swept variable as its first axis.

## What a run records {#records}

| Result | Shows |
|---|---|
| `PSD` | The output spectrum, No DPD and DPD. |
| `ACLR`, `EVM_pct`, `EVMin_pct` | Channel power, ACPR1 and ACPR2 (lower and upper), and the EVM against the original and the DPD input. |
| `Pin_dBm`, `Pavg_dBm`, `Gt_dB`, `DE_pct`, `NMSE_dB` | Power, gain, drain efficiency and NMSE. |
| `Const`, `ConstIn` | The received constellation. |
| `AMAM`, `AMPM`, `AMAM_Gain_dB`, `AMPM_Phase_deg` | AM-AM and AM-PM, mean and sample by sample. |
| `CCDF`, `PAPR_dB` | The CCDF of the reference, the drive and the outputs. |
| `ACPR1_iter`, `ACPR1LU_iter`, `EVM_iter`, `NMSE_iter`, `Pout_iter` | The learning, run by run; `ACPR1LU_iter` holds the lower and the upper channel. |
| `Coeffs` | The predistorter's coefficients. |
| `Idc_A` | The average current into the device at each probe the baseband impedance is read at, by state. |

With several carriers, `ACLR_all`, `EVM_all_pct` and `Const_all` cover the whole signal. The results open in the
[Data Display](data-display.html) like any other run.

## The examples {#examples}

| Example | Shows |
|---|---|
| **DPD ▸ DPD_NR20** | A 48 V GaN amplifier with one NR 20 MHz carrier, MP DPD. |
| **DPD ▸ DPD_Sweep** | The same DPD over five output powers. |
| **DPD Two Carriers ▸ DPD_2C400** | Two NR 20 MHz carriers 400 MHz apart, dual-band DPD on the lattice. |

Open them from **File ▸ New ▸ Examples**. Each folder holds a Data Display set up for the results.

## From the command line {#cli}

<pre><code class="cmd"><span class="prompt">$ </span>circuitrf dpd DPD_NR20.csch -o DPD_NR20.npy
<span class="prompt">$ </span>circuitrf dpd DPD_NR20.csch --key Model=DVR --key K=12 -o dvr.npy</code></pre>

`--key` changes one setting for that run. See [`dpd`](cli.html#dpd) in the command-line reference.

## References {#references}

1. <span id="ref1"></span>J. Kim and K. Konstantinou, "Digital predistortion of wideband signals based on power amplifier model with memory," *Electron. Lett.*, vol. 37, no. 23, pp. 1417–1418, Nov. 2001, doi: 10.1049/el:20010940.
2. <span id="ref2"></span>L. Ding et al., "A robust digital baseband predistorter constructed using memory polynomials," *IEEE Trans. Commun.*, vol. 52, no. 1, pp. 159–165, Jan. 2004, doi: 10.1109/TCOMM.2003.822188.
3. <span id="ref3"></span>D. R. Morgan et al., "A generalized memory polynomial model for digital predistortion of RF power amplifiers," *IEEE Trans. Signal Process.*, vol. 54, no. 10, pp. 3852–3860, Oct. 2006, doi: 10.1109/TSP.2006.879264.
4. <span id="ref4"></span>C. Eun and E. J. Powers, "A new Volterra predistorter based on the indirect learning architecture," *IEEE Trans. Signal Process.*, vol. 45, no. 1, pp. 223–227, Jan. 1997, doi: 10.1109/78.552219.
5. <span id="ref5"></span>A. Zhu, J. C. Pedro, and T. J. Brazil, "Dynamic deviation reduction-based Volterra behavioral modeling of RF power amplifiers," *IEEE Trans. Microw. Theory Techn.*, vol. 54, no. 12, pp. 4323–4332, Dec. 2006, doi: 10.1109/TMTT.2006.883243.
6. <span id="ref6"></span>L. Ding and G. T. Zhou, "Effects of even-order nonlinear terms on power amplifier modeling and predistortion linearization," *IEEE Trans. Veh. Technol.*, vol. 53, no. 1, pp. 156–162, Jan. 2004, doi: 10.1109/TVT.2003.822001.
7. <span id="ref7"></span>A. Zhu, "Decomposed vector rotation-based behavioral modeling for digital predistortion of RF power amplifiers," *IEEE Trans. Microw. Theory Techn.*, vol. 63, no. 2, pp. 737–744, Feb. 2015, doi: 10.1109/TMTT.2014.2387853.
8. <span id="ref8"></span>T. Liu, S. Boumaiza, and F. M. Ghannouchi, "Dynamic behavioral modeling of 3G power amplifiers using real-valued time-delay neural networks," *IEEE Trans. Microw. Theory Techn.*, vol. 52, no. 3, pp. 1025–1033, Mar. 2004, doi: 10.1109/TMTT.2004.823583.
9. <span id="ref9"></span>D. Wang et al., "Augmented real-valued time-delay neural network for compensation of distortions and impairments in wireless transmitters," *IEEE Trans. Neural Netw. Learn. Syst.*, vol. 30, no. 1, pp. 242–254, Jan. 2019, doi: 10.1109/TNNLS.2018.2838039.
10. <span id="ref10"></span>Y. Wu, U. Gustavsson, A. Graell i Amat, and H. Wymeersch, "Residual neural networks for digital predistortion," in *Proc. IEEE GLOBECOM*, Dec. 2020, pp. 1–6, doi: 10.1109/GLOBECOM42002.2020.9322327.
11. <span id="ref11"></span>C. Eun and E. J. Powers, as [[4]](#ref4).
12. <span id="ref12"></span>D. Zhou and V. E. DeBrunner, "Novel adaptive nonlinear predistorters based on the direct learning algorithm," *IEEE Trans. Signal Process.*, vol. 55, no. 1, pp. 120–133, Jan. 2007, doi: 10.1109/TSP.2006.882058.
13. <span id="ref13"></span>J. Chani-Cahuana et al., "Iterative learning control for RF power amplifier linearization," *IEEE Trans. Microw. Theory Techn.*, vol. 64, no. 9, pp. 2778–2789, Sep. 2016, doi: 10.1109/TMTT.2016.2588483.
14. <span id="ref14"></span>S. A. Bassam, M. Helaoui, and F. M. Ghannouchi, "2-D digital predistortion (2-D-DPD) architecture for concurrent dual-band transmitters," *IEEE Trans. Microw. Theory Techn.*, vol. 59, no. 10, pp. 2547–2553, Oct. 2011, doi: 10.1109/TMTT.2011.2163802.
15. <span id="ref15"></span>M. Abdelaziz et al., "Low-complexity subband digital predistortion for spurious emission suppression in noncontiguous spectrum access," *IEEE Trans. Microw. Theory Techn.*, vol. 64, no. 11, pp. 3501–3517, Nov. 2016, doi: 10.1109/TMTT.2016.2602208.
16. <span id="ref16"></span>L. Anttila, P. Händel, and M. Valkama, "Joint mitigation of power amplifier and I/Q modulator impairments in broadband direct-conversion transmitters," *IEEE Trans. Microw. Theory Techn.*, vol. 58, no. 4, pp. 730–739, Apr. 2010, doi: 10.1109/TMTT.2010.2041579.

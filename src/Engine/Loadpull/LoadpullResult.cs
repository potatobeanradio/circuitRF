using System.Numerics;

namespace CircuitRF.Engine.Loadpull;

/// <summary>
/// Full 2-D loadpull result: every (grid point × Pin step) retains V, I_nl, live FOMs,
/// and bias-supply data. The post-processor computes exact P-xdB, contours, etc. from this.
/// (loadpull.md §5 — capture everything; the post-processor analyzes.)
/// </summary>
public sealed class LoadpullResult
{
    public IReadOnlyList<GridPointResult> GridPoints { get; }
    public GamReader.GamGrid             Grid       { get; }
    public double                         ToneHz     { get; }
    public int                            MaxHarm    { get; }

    /// <summary>Interface node indices (circuit node numbers, 1-based).</summary>
    public int[]    InterfaceNodes     { get; }
    public string[] InterfaceNodeNames { get; }

    public LoadpullResult(
        IReadOnlyList<GridPointResult> gridPoints,
        GamReader.GamGrid              grid,
        double                          toneHz,
        int                             maxHarm,
        int[]                           interfaceNodes,
        string[]                        interfaceNodeNames)
    {
        GridPoints          = gridPoints;
        Grid                = grid;
        ToneHz              = toneHz;
        MaxHarm             = maxHarm;
        InterfaceNodes      = interfaceNodes;
        InterfaceNodeNames  = interfaceNodeNames;
    }
}

/// <summary>
/// Result for one grid point: its termination, the adaptive Pin sweep results, and the stop reason.
/// </summary>
public sealed class GridPointResult
{
    public int     GridIndex  { get; }
    public Complex Gamma      { get; }    // Γ at TuneHarm
    public Complex Z          { get; }    // Z at TuneHarm

    public IReadOnlyList<PinStepResult> PinSteps   { get; }
    public string                        StopReason { get; }  // "Compression", "PinMax", "NonConvergence", "NoConvergedSeed"

    /// <summary>The impedance the source tuner presents at the fundamental for this grid point
    /// (the grid Z for source-pull, the declared Z[1] or pursuit Zsource override otherwise).
    /// Input return loss is referenced to this, not 50 Ω.</summary>
    public Complex SourceZFund { get; }

    /// <summary>Round 11 — how many ladder rungs were re-walked as a bisection continuation because
    /// the drive step was too big (the Newton failed, or landed on a different root). Zero on the
    /// ordinary path; a counter, not a hidden cost.</summary>
    public int Continuations { get; }

    /// <summary>Round 11 — how many rungs fell all the way through to a cold-seeded retry after the
    /// continuation could not reach them either.</summary>
    public int Retries { get; }

    /// <summary>
    /// Round 11 — true when ANY termination this point presented (either tuner, any harmonic, the swept
    /// one included) has <c>Re(Z) &lt; 0</c> and is therefore a power SOURCE rather than a load.
    ///
    /// <para>Carried on the result because <b>no energy bound can be tested against an active
    /// termination</b>: <c>Pout ≤ Pdc + Pin_delivered + P_active</c>, and the engine does not compute
    /// <c>P_active</c>, so PAE above 100% is then perfectly physical rather than a symptom. Negative-real
    /// terminations are a supported research capability, so every energy screen downstream — the
    /// engine's own warning and the pursuit's unscorable rule — must read this and stay silent.</para>
    /// </summary>
    public bool HasActiveTermination { get; }

    public GridPointResult(int gridIndex, Complex gamma, Complex z,
        IReadOnlyList<PinStepResult> pinSteps, string stopReason, Complex sourceZFund = default,
        int continuations = 0, int retries = 0, bool hasActiveTermination = false)
    {
        GridIndex     = gridIndex;
        Gamma         = gamma;
        Z             = z;
        PinSteps      = pinSteps;
        StopReason    = stopReason;
        SourceZFund   = sourceZFund;
        Continuations = continuations;
        Retries       = retries;
        HasActiveTermination = hasActiveTermination;
    }

    /// <summary>Returns the last converged Pin step, or null if none converged.</summary>
    public PinStepResult? LastConvergedStep => PinSteps.LastOrDefault(s => s.Converged);
}

/// <summary>
/// Result at one (grid point, Pin step): the full spectra and all live FOMs.
/// </summary>
public sealed class PinStepResult
{
    // ── Identity ──────────────────────────────────────────────────────────────
    public double PavlDbm   { get; }
    public bool   IsTickle  { get; }   // true for the prepended very-low-Pin tickle point

    // ── Spectra (all harmonics 0..K, all interface nodes) ─────────────────────
    /// <summary>V[node_idx, harmonic_k] — complex interface voltages.</summary>
    public Complex[,] V   { get; }
    /// <summary>INl[node_idx, harmonic_k] — nonlinear device currents.</summary>
    public Complex[,] INl { get; }
    /// <summary>
    /// ISrcIn[harmonic_k] — the current the source tuner delivers INTO the DUT input node
    /// (= source Z_Port branch current − choke branch current, recovered from the HB linear
    /// back-solver). This is the true "current at the input to the DUT node": in the canonical
    /// case (nothing but the source tuner + FET on the gate) it equals INl[src]; when the user
    /// wires passives at the gate it also includes their currents. Zin / Zsource / Pin_delivered
    /// divide by this, not INl[src]. Falls back to the INl[src] column if no back-solver.
    /// </summary>
    public Complex[] ISrcIn { get; }

    // ── Live FOMs (fundamental k=1 only; loadpull.md §4) ─────────────────────
    public double PavlW          { get; }   // available source power (W)
    public double PinDeliveredW  { get; }   // power delivered to DUT input  = +½Re(V_gate · I_nl_gate*)
    public double PoutW          { get; }   // power into load               = −½Re(V_drain · I_nl_drain*)
    public double GtDb           { get; }   // transducer gain Gt = Pout/Pavl (dB)
    public double GpDb           { get; }   // power gain Gp = Pout/Pin_delivered (dB)

    // ── Bias supply (for Pdc / efficiency) ───────────────────────────────────
    public double BiasVoltageLoadV   { get; }   // V(n_drain) ≈ Vdd (at DC, exact for ideal choke)
    public double BiasCurrentLoadA   { get; }   // = -INl[drain,0].Real; supply current = -BiasCurrentLoadA
    public double BiasVoltageSrcV    { get; }   // V(n_gate)  ≈ Vgg
    public double BiasCurrentSrcA    { get; }   // = -INl[gate,0].Real;  supply current = -BiasCurrentSrcA

    // ── Efficiency (4b-2) ─────────────────────────────────────────────────────
    // Pdc = Σ Vdc·Idc over Tuner bias supplies (loadpull_pursuit.md §2).
    // Supply current sign: I_supply = INl[node,0].Real = -BiasCurrentA (see LoadpullEngine).
    // For ideal choke/cap: V(n_dut) = Vbias exactly, so bias data is exact.
    public double PdcW { get; }    // total DC power drawn from all Tuner bias supplies (W)
    public double De   { get; }    // drain efficiency = Pout / Pdc (linear, not dB)
    public double Pae  { get; }    // PAE = (Pout − Pin_delivered) / Pdc (linear)

    // ── wBond array currents (brief-wbond-wire-temperature R-wbt-4a) ─────────
    /// <summary>Each solved-temperature wBond's array currents at this step, by instance path — read from the step's own
    /// back-solve while it is in hand, so the temperature solve after the ladder needs no second HB solve. Null when the netlist
    /// solves no wire temperature, the step did not converge, or it was solved outside <c>LoadpullEngine.Run</c> (a pursuit's
    /// search, which reads none).</summary>
    public IReadOnlyDictionary<string, WBondArrayCurrents>? WBondCurrents { get; init; }

    /// <summary>brief DOH-9 — each heated line's hottest place at this step, by instance path, read from the step's own
    /// solution as <see cref="WBondCurrents"/> is, and null when it is.</summary>
    public IReadOnlyDictionary<string, CircuitRF.Core.Devices.Microstrip.TraceTemperatureResult>? TraceResults { get; init; }

    // ── Noise (brief NZ-6) ───────────────────────────────────────────────────
    /// <summary>The SSB noise figure at this step, dB, read on the step's own large-signal waveform; NaN when the run asked
    /// for no noise or the step did not converge.</summary>
    public double NfDb { get; internal set; } = double.NaN;

    // ── Two-tone intermodulation ─────────────────────────────────────────────
    /// <summary>A two-tone step's IM3 below the carriers relative to the lower one, P(2,−1)/P(1,0), dBc; NaN for one tone.</summary>
    public double Im3LDbc { get; init; } = double.NaN;
    /// <summary>IM3 above the carriers relative to the upper one, P(−1,2)/P(0,1), dBc; NaN for one tone.</summary>
    public double Im3UDbc { get; init; } = double.NaN;
    /// <summary>The lower IM3 product's power into the load, dBm; NaN for one tone.</summary>
    public double Im3LDbm { get; init; } = double.NaN;
    /// <summary>The upper IM3 product's power into the load, dBm; NaN for one tone.</summary>
    public double Im3UDbm { get; init; } = double.NaN;
    /// <summary>The output third-order intercept, the worse side of P_tone + (P_tone − P_IM3)/2, dBm; NaN for one tone.</summary>
    public double Oip3Dbm { get; init; } = double.NaN;

    // ── Convergence ──────────────────────────────────────────────────────────
    public bool    Converged   { get; }
    public int     Iterations  { get; }
    public string? FailReason  { get; }

    public PinStepResult(
        double pavlDbm, bool isTickle,
        Complex[,] v, Complex[,] iNl, Complex[] iSrcIn,
        double pavlW, double pinDeliveredW, double poutW, double gtDb, double gpDb,
        double biasVoltageLoadV, double biasCurrentLoadA,
        double biasVoltageSrcV,  double biasCurrentSrcA,
        bool converged, int iterations, string? failReason)
    {
        PavlDbm           = pavlDbm;
        IsTickle          = isTickle;
        V                 = v;
        INl               = iNl;
        ISrcIn            = iSrcIn;
        PavlW             = pavlW;
        PinDeliveredW     = pinDeliveredW;
        PoutW             = poutW;
        GtDb              = gtDb;
        GpDb              = gpDb;
        BiasVoltageLoadV  = biasVoltageLoadV;
        BiasCurrentLoadA  = biasCurrentLoadA;
        BiasVoltageSrcV   = biasVoltageSrcV;
        BiasCurrentSrcA   = biasCurrentSrcA;
        Converged         = converged;
        Iterations        = iterations;
        FailReason        = failReason;

        // Pdc: for each Tuner, supply current = INl[node,0].Real = -BiasCurrentA.
        // Pdc = Vload·(-BiasILoad) + Vsrc·(-BiasISrc).
        PdcW = biasVoltageLoadV * (-biasCurrentLoadA) + biasVoltageSrcV * (-biasCurrentSrcA);
        De   = PdcW > 1e-9 ? poutW / PdcW : 0.0;
        Pae  = PdcW > 1e-9 ? (poutW - pinDeliveredW) / PdcW : 0.0;
    }
}

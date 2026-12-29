using CSparse;
using CSparse.Double;
using CSparse.Double.Factorization;
using CSparse.Ordering;
using CSparse.Storage;
using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.External;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Engine;

/// <summary>
/// Nonlinear-DC Newton solver (nonlinear-dc §4).
///
/// State vector x = [V₁ … V_n | I_b₀ … I_b_{m-1}]
///   - Voltage unknowns: non-ground nodes (circuit nodes 1..n → matrix rows 0..n-1)
///   - Branch-current unknowns: voltage-source and inductor branches added by linear stamps
///
/// Residual:  F(x) = G_aug·x + I_nl(x) − b_source ≈ 0
///   - G_aug: constant linear conductance + branch equations from linear stamps (voltage sources etc.)
///   - I_nl:  nonlinear device port currents (from Evaluate), stamped into voltage rows only
///   - b_source: RHS from independent voltage/current sources
///
/// Jacobian:  J = G_aug + dg(x)  (dg stamped at device's node pairs each iteration)
///
/// gmin continuity: small shunt gmin to ground added to every voltage row.
/// Source-stepping: walk sources 0→1 in steps; step-halving backoff on max-iter.
/// Convergence: ‖F‖ < AbsTol (default 1e-6).
/// </summary>
public sealed class NonlinearDcEngine
{
    public const double DefaultGmin = 1e-12;  // S — also used as Gmin when settings not specified
    public const double DefaultVTol = 1e-9;   // V — update-norm convergence check

    // ── Convergence trace (permanent diagnostic feature) ─────────────────────

    /// <summary>Per-iteration data for one Newton step.</summary>
    public record IterationRecord(int Iter, double ResidualNorm, double UpdateNorm, double Lambda = 1.0);

    /// <summary>Per-continuation-step summary.</summary>
    public record StepRecord(double SourceFraction, int Iterations, bool Converged,
        IReadOnlyList<IterationRecord> IterationTrace);

    /// <summary>
    /// Full convergence trace from a nonlinear-DC run.
    /// Permanent diagnostic feature — included in every DcResult.
    /// Inspect to determine whether Newton is in quadratic regime or only linear.
    /// </summary>
    public sealed class ConvergenceTrace
    {
        private readonly List<StepRecord> _steps = [];
        public IReadOnlyList<StepRecord> Steps => _steps;
        internal void Add(StepRecord s) => _steps.Add(s);
        public int TotalContinuationSteps => _steps.Count;
        public int TotalNewtonIterations  => _steps.Sum(s => s.Iterations);

        /// <summary>The damping policy currently in use (λ always 1 = full Newton step in v1).</summary>
        public string DampingPolicy => "λ = 1 (full Newton step, no damping — v1)";
    }

    // ── Result ────────────────────────────────────────────────────────────────

    public sealed class DcResult
    {
        /// <summary>Node voltages (index 0 = circuit node 1). Length = non-ground node count.</summary>
        public double[] NodeVoltages  { get; }
        public bool     Converged     { get; }
        public int      Iterations    { get; }
        public double   FinalResidual { get; }

        /// <summary>Full per-step, per-iteration convergence trace.</summary>
        public ConvergenceTrace Trace { get; }

        /// <summary>
        /// DC branch current through each IProbe, keyed by the probe's instance path (e.g. "IPd").
        /// Sign convention: positive current flows from the probe's first node to its second
        /// (IProbe:IPd n_plus n_minus → positive = n_plus → n_minus), matching MnaSystem.AddBranchCurrent.
        /// Empty when the circuit has no IProbes.
        /// </summary>
        public IReadOnlyDictionary<string, double> ProbeCurrents { get; }

        /// <summary>
        /// The residual PER UNKNOWN at the point the solve stopped — the KCL error each row still
        /// carries. Index 0 is circuit node 1, matching <see cref="NodeVoltages"/>; entries past the
        /// node count are branch unknowns.
        ///
        /// <para><b>Why the norm alone was not enough.</b> A failure could only say "residual 35.6",
        /// which is a number with no address: it names neither the part of the circuit that will not
        /// settle nor how far off it is. In a design with hundreds of unknowns that leaves bisecting
        /// the schematic as the only way forward. One row is almost always enormously worse than the
        /// rest, and saying which it is turns the whole search into a sentence.</para>
        /// </summary>
        public double[] ResidualPerUnknown { get; }

        /// <summary>
        /// Which component owns each branch-current unknown, keyed by its row in
        /// <see cref="ResidualPerUnknown"/>. A branch has no node name to fall back on, so without
        /// this a report can only give its index — an address in the matrix rather than in the
        /// circuit.
        /// </summary>
        public IReadOnlyDictionary<int, string> BranchOwners { get; }

        /// <summary>
        /// The operating-point variables every external device reported AT THIS SOLUTION, keyed
        /// <c>"&lt;InstancePath&gt;.&lt;opVarName&gt;"</c> — a transconductance, a junction
        /// capacitance, a node temperature, whatever the model chose to compute. Empty when the
        /// circuit holds no external device, or none that declares any.
        ///
        /// <para><b>The values are read inside the solve's own scope, at the converged point, and
        /// that is the whole correctness argument.</b> A compact model writes these during a load,
        /// so a read describes whichever bias was evaluated last: taken after anything else has
        /// touched the device — the next sweep point, a small-signal linearisation — it would be a
        /// perfectly plausible number belonging to a different operating point. Under a parametric
        /// sweep that becomes an off-by-one along the sweep axis, which no residual objects to.</para>
        ///
        /// <para><b>Values are the model's own, per device, unmultiplied.</b> A device multiplier
        /// scales what the netlist stamps, not what the model computed; a <c>gm</c> read back from a
        /// part placed with <c>m=4</c> is the one finger's, because that is the number the model
        /// wrote and circuitRF has no basis for deciding which op-vars are extensive.</para>
        /// </summary>
        public IReadOnlyDictionary<string, double> OperatingPointVars { get; }

        /// <summary>
        /// brief-wbond-wire-temperature R-wbt-4a0 — each wBond instance's DC current per wire array, input pin to
        /// output pin, keyed by instance path: read out of the solution at the model's <c>ArrayBranchIndices</c>,
        /// where and how <see cref="ProbeCurrents"/> reads an IProbe's row. Empty when the circuit holds no wBond.
        /// </summary>
        public IReadOnlyDictionary<string, double[]> WBondArrayCurrents { get; internal init; } =
            new Dictionary<string, double[]>();

        /// <summary>brief DOH-9 — each heated line's DC current into pin 1 (A, one line of its multiplier), per strip (one for a
        /// single line), keyed by instance path. Empty when no line has a board conductivity.</summary>
        public IReadOnlyDictionary<string, double[]> TraceDcCurrents { get; internal init; } =
            new Dictionary<string, double[]>();

        internal DcResult(double[] v, bool converged, int iters, double residual,
            ConvergenceTrace trace, IReadOnlyDictionary<string, double> probeCurrents,
            double[]? residualPerUnknown = null,
            IReadOnlyDictionary<int, string>? branchOwners = null,
            IReadOnlyDictionary<string, double>? operatingPointVars = null)
        {
            NodeVoltages       = v;
            Converged          = converged;
            Iterations         = iters;
            FinalResidual      = residual;
            Trace              = trace;
            ProbeCurrents      = probeCurrents;
            ResidualPerUnknown = residualPerUnknown ?? [];
            BranchOwners       = branchOwners ?? new Dictionary<int, string>();
            OperatingPointVars = operatingPointVars ?? new Dictionary<string, double>();
        }
    }

    // ── Entry point ───────────────────────────────────────────────────────────

    /// <summary>
    /// Solves the operating point — and, if there is none as the design stands and the reason is a
    /// thermal node with no usable reference, solves it again with those nodes held at the ambient.
    ///
    /// <para><b>Why a retry rather than a repair up front.</b> A thermal node reached only through a
    /// keep-alive leak resistor has no operating point: the device's own dissipated power drives its
    /// temperature away without limit, the model starts refusing points, and the solve grinds
    /// through every ramp step and every halving before failing with a residual that names a supply
    /// branch rather than the node that caused it. The elaborator already holds such a node at the
    /// ambient when NOTHING is attached to it, but that guard reads the topology, and a leak resistor
    /// is a connection in exactly the sense it is written in — so the case this exists for walks
    /// straight past it. Measured on a real kit: 1,518 iterations, no convergence, at a bias the
    /// same circuit answers in 4 once the node is referenced.</para>
    ///
    /// <para><b>And only ever on the way out of one.</b> Holding the node up front would mean
    /// deciding, from a threshold, that a design which solves perfectly well was written wrong — and
    /// a resistance high enough to be worth warning about is not the same thing as one with no
    /// answer behind it. A design that produces an operating point is returned exactly as it stands,
    /// whatever its thermal network looks like.</para>
    ///
    /// <para><b>"Failure" here is not only a non-zero convergence flag.</b> The stopping rule is an
    /// absolute residual norm, and a norm says nothing about whether the point it was measured at is
    /// physical: the same circuit that will not converge on one machine squeaks under the tolerance
    /// on another, after hundreds of iterations, with its thermal nodes at hundreds of thousands of
    /// degrees. Measured on a real kit, one bias, three wirings of the exposed thermal pins — open,
    /// 1 MΩ, and shorted to ground — all "converged", at 227 to 502 iterations, with residuals of
    /// 3e-7 to 9.6e-7 against a tolerance of 1e-6 and two junctions at ~700,000 °C. That is not an
    /// operating point that happens to be reported oddly; it is the same non-solution, on the near
    /// side of a knife edge. So a converged result is ALSO rejected when a node already measured as
    /// unreferenced came back at a temperature no part can be at.</para>
    /// </summary>
    /// <summary>
    /// How many DC operating-point solves this thread has run. Test-facing, like
    /// <c>HbNewton.Evaluations</c>: what an HB sweep's warm start actually buys is N DC seeds
    /// becoming ONE (harmonic-balance.md §11.1), and that is the number those gates read. Per-thread
    /// so the suite's parallel classes cannot see each other's counts.
    /// </summary>
    [ThreadStatic] private static int _runs;

    /// <inheritdoc cref="_runs"/>
    public static int Runs => _runs;

    /// <inheritdoc cref="_runs"/>
    public static void ResetRuns() => _runs = 0;

    /// <param name="initialNodeVoltages">
    /// A warm start for the direct attempt — a neighbouring point's <see cref="DcResult.NodeVoltages"/>, so a sweep
    /// walks its curve by continuation (brief-modelcomposer-24 R-mc24-4). Null, the default, is the cold start every
    /// caller had before. The ramp, when the direct attempt fails, still starts cold: its first step is at a fraction of
    /// the sources, where a full-bias guess is the wrong point to start from.
    /// </param>
    public static DcResult Run(ElaboratedNetlist netlist, AnalysisSettings? settings = null,
                               double[]? initialNodeVoltages = null)
    {
        // A DC solution reads no charge, so a model that refuses to return one before its bias point is frozen
        // (brief-modelcomposer-21 R-mc21-3) answers here — which is also how the freeze finds that point.
        using var unread = ChargeReading.NotRead();
        _runs++;
        var s      = settings ?? AnalysisSettings.Default;
        var direct = new NonlinearDcEngine(netlist, s) { _initialNodeVoltages = initialNodeVoltages };

        if (direct.UnreferencedThermalRows.Count == 0) return direct.Solve();

        // The failure report is held back while a retry could still make it wrong: it would name a
        // supply branch on a run that ends up converging, which is worse than saying nothing.
        direct._deferFailureReport = true;

        DcResult? asWritten = null;
        NonlinearDcNotConvergedException? refused = null;
        try   { asWritten = direct.Solve(); }
        catch (NonlinearDcNotConvergedException ex) { refused = ex; }

        if (asWritten is { Converged: true } && !direct.ThermalNodesRanAway(asWritten))
            return asWritten;

        var held = new NonlinearDcEngine(netlist, s, [.. direct.UnreferencedThermalRows]);
        held._deferFailureReport = true;   // if this fails too, the design as written is the story

        DcResult? repaired = null;
        try   { repaired = held.Solve(); }
        catch (NonlinearDcNotConvergedException) { }

        if (repaired is { Converged: true })
        {
            // A NOTE, not a warning. This run has an operating point and is reported as converged;
            // what the message carries is something circuitRF WORKED OUT that the design did not
            // state — which thermal nodes it held, and at what — rather than a complaint about the
            // run it accompanies. Raised as a warning it makes a successful run read as a failed
            // one, and buries the warnings that do need attention.
            netlist.AddNoteOnce("thermal-hold-retry", direct.ThermalHoldRetryMessage());
            return repaired;
        }

        // The thermal reference was not what stopped it. Report the original failure as it stood.
        direct.EmitDeferredFailureReport();
        if (refused is not null) throw refused;
        return asWritten!;
    }

    /// <summary>
    /// Whether any thermal node already measured as unreferenced came back at a temperature no
    /// part can be at — the case a residual norm cannot object to and a user cannot use.
    /// </summary>
    private bool ThermalNodesRanAway(DcResult r)
    {
        foreach (int row in _unreferencedThermalRows)
            if (row < r.NodeVoltages.Length &&
                (!double.IsFinite(r.NodeVoltages[row]) ||
                 Math.Abs(r.NodeVoltages[row]) > Temperature.ImplausibleJunctionTemperatureC))
                return true;

        return false;
    }

    // ── Implementation ────────────────────────────────────────────────────────

    private readonly ElaboratedNetlist _nl;
    private readonly AnalysisSettings  _settings;
    private readonly int   _nodeCount;     // non-ground voltage unknowns
    private readonly int   _systemSize;    // nodeCount + branch unknowns
    private readonly Dictionary<int, string> _branchOwners = [];  // matrix row → owning component
    private readonly Dictionary<string, int[]> _traceShortRows = new(StringComparer.Ordinal);  // DOH-9: each heated strip's DC short
    private readonly double[,] _gAug;      // linear conductance / branch matrix (constant)
    private readonly List<int> _inductorRows = [];
    private bool _inductorsRegularized;
    private readonly double[]  _bSource;   // RHS source vector (scaled by sourceFrac)

    /// <summary>
    /// Matrix rows carrying a TEMPERATURE rather than a voltage, and the device that says so.
    ///
    /// <para>An electrothermal device presents its junction temperature as an ordinary node — the
    /// model drives a current numerically equal to its dissipated power into it, and reads the
    /// resulting node value back as degrees C. Everything about it is a node to the solver, which
    /// is exactly why it needs naming: a step that would be unremarkable for a voltage takes a
    /// temperature below absolute zero, which no model can evaluate.</para>
    /// </summary>
    private readonly Dictionary<int, string> _thermalNodes = [];

    /// <summary>Each thermal row's owning device's own temperature, °C (its <c>Temp</c>, else ambient + <c>Dtemp</c>, else
    /// the ambient) — what a hold below holds that row at.</summary>
    private readonly Dictionary<int, double> _thermalHoldC = [];

    /// <summary>
    /// Thermal matrix rows this solve is holding at the ambient. Empty on the first attempt, which
    /// always solves the design exactly as it was written.
    /// </summary>
    private readonly IReadOnlyList<int> _heldThermalRows;

    /// <summary>
    /// Thermal rows measured to reach their reference through no thermal resistance worth the name,
    /// so a solve that fails has somewhere to look. Populated by <see cref="ReportThermalNodes"/>.
    /// </summary>
    internal IReadOnlyList<int> UnreferencedThermalRows => _unreferencedThermalRows;
    private readonly List<int> _unreferencedThermalRows = [];

    /// <summary>
    /// Whether a failed solve keeps its worst-unsettled report to itself. Set while a retry could
    /// still overturn the failure; <see cref="EmitDeferredFailureReport"/> releases it if not.
    /// </summary>
    private bool _deferFailureReport;

    /// <summary>The direct attempt's starting node voltages, or null for a cold start — see <see cref="Run"/>.</summary>
    private double[]? _initialNodeVoltages;
    private string? _deferredFailureReport;

    /// <summary>
    /// The last point an external model refused during the solve, in its own words. A refusal is taken as a step to shorten,
    /// so on its own it never reaches the user; when the solve then fails, it is very often the reason — a model's
    /// <c>$fatal</c> naming the quantity that was not finite (brief-modelcomposer-26) — and the failure report carries it.
    /// </summary>
    private string? _lastRefusal;

    private NonlinearDcEngine(ElaboratedNetlist nl, AnalysisSettings settings,
                              IReadOnlyList<int>? holdThermalRowsAtAmbient = null)
    {
        _nl              = nl;
        _settings        = settings;
        _nodeCount       = nl.Nodes.Count - 1;  // nodes 1..N; node 0 = ground excluded
        _heldThermalRows = holdThermalRowsAtAmbient ?? [];

        // Build the linear part using MnaSystem at ω=0.
        // MnaSystem gives us the augmented (nodes + branches) system.
        var mna = new MnaSystem(_nodeCount);
        mna.Reset();
        foreach (var ec in nl.Components)
        {
            // A NONLINEAR model is stamped here too when it OWNS A BRANCH. That is not an
            // exception to the partition, it is where a branch unknown comes from: allocation
            // happens once, in this pass, and the constant half of a voltage constraint —
            // the ±1 KCL coupling and the V(p+) − V(p−) side of the row — is constant and belongs
            // in _gAug with everything else. Only the right-hand side moves with the solution, and
            // that is added per iteration in BuildResidualAndJacobian.
            if (ec.Model.Kind != ModelKind.Linear && ec.Model.BranchEquationCount == 0) continue;
            // A Term/Port's 0 V branch is the S-parameter engine's drive, not a DC element. What a DC run
            // sees is the termination itself: Re(Z) to the port's reference node (PortModel.TerminationAdmittance).
            // It was skipped outright until 2026-10-05, which left a current whose only return was a Term
            // driving an open circuit — the solve ran off to ~1e10 V on gmin and did not converge.
            if (ec.Model is PortModel or TermModel)
            {
                if (PortModel.TerminationAdmittance(ec, 0.0) is { } yPort)
                    mna.AddAdmittance(ec.Nodes[0], ec.Nodes[1], yPort);
                continue;
            }

            // WHICH COMPONENT OWNS WHICH BRANCH ROW. A branch unknown has no node name to fall back
            // on, so without this a failure can only call it "branch unknown #60" — which is an
            // address in a matrix, not in the circuit the user drew. Recorded by watching the branch
            // count across each stamp, because allocation is the model's own business and nothing
            // else knows how many it took.
            int before = mna.Size;
            try { if (!DcLineShorts.TryStamp(mna, ec)) ec.Stamp(mna, omega: 0.0); }
            catch (NotImplementedException) { }
            for (int b = before; b < mna.Size; b++)
                _branchOwners[b] = $"{ec.ComponentType}:{ec.InstancePath}";
            if (TraceTemperatureCubes.IsHeated(ec) && ec.Model is IDcShortedTerminals shorts && mna.Size > before)
            {
                // DcLineShorts' order: one row per pair, none for a pair on one node
                int next = before;
                _traceShortRows[ec.InstancePath] =
                    [.. shorts.DcShortedTerminals.Select(p => ec.Nodes[p.A] == ec.Nodes[p.B] ? -1 : next++)];
            }

            nl.DrainModelWarnings(ec.Model);
        }

        // A device that tells steady-state analyses something about itself (a VSwitch's transient-only Hyst, brief TRN-3) is
        // nonlinear and so skipped by the loop above; its note is collected here.
        foreach (var ec in nl.Components)
            if (ec.Model is ITransientDevice) nl.DrainModelWarnings(ec.Model);

        // Resolve control-current branch indices for any SDD with C[n] references.
        // Branch indices are now assigned (the stamp loop above ran all linear devices).
        ResolveControlCurrentBranches();

        // Every held thermal node costs a branch row, so the system is one row longer per hold than
        // what the components themselves stamped.
        int stamped = mna.Size;                       // nodeCount + branchCount
        _systemSize = stamped + _heldThermalRows.Count;
        _gAug       = new double[_systemSize, _systemSize];
        _bSource    = new double[_systemSize];

        for (int i = 0; i < stamped; i++)
            _bSource[i] = mna.GetRhs(i).Real;
        // Read the sparse assembly out once, rather than probing all stamped² cells: the MNA now
        // answers GetEntry from its CSC, so a dense scan would be size × nnz instead of size + nnz.
        // _gAug starts zeroed, so the entries not present are already right.
        foreach (var (row, col, val) in mna.NonZeroEntries())
            _gAug[row, col] = val.Real;

        foreach (var ec in nl.Components)
            if (ec.Model.Kind == ModelKind.Linear) _inductorRows.AddRange(InductorBranch.Of(ec.Model));

        CollectThermalNodes();

        // Measured against what the components stamped — the holds below are this engine's own
        // addition and must not be mistaken for the design's thermal network on the way back out.
        ReportThermalNodes(stamped);

        // One ideal source per held node, stamped exactly as VdcModel stamps a Vdc to ground: a
        // constraint row saying the node sits at the ambient, and the branch current that takes into
        // the node's own row. Ramped with every other source, so the hold arrives as the bias does.
        for (int i = 0; i < _heldThermalRows.Count; i++)
        {
            int br  = stamped + i;
            int row = _heldThermalRows[i];            // matrix row; circuit node is row + 1
            _gAug[br, row]    = +1.0;
            _gAug[row, br]    = +1.0;
            _bSource[br]      = HoldC(row);
            _branchOwners[br] = $"temperature hold on '{NodeName(row)}'";
        }
    }

    /// <summary>The temperature a hold on thermal row <paramref name="row"/> holds it at, °C: its device's own.</summary>
    private double HoldC(int row) => _thermalHoldC.TryGetValue(row, out double c) ? c : _nl.AmbientC;

    /// <summary>The circuit's name for a voltage-unknown matrix row, for a message to quote.</summary>
    private string NodeName(int row)
        => row + 1 < _nl.Nodes.Count ? _nl.Nodes.NameOf(row + 1) : $"node {row + 1}";

    /// <summary>
    /// Which matrix rows are temperatures, from the devices that own them.
    ///
    /// <para>Only an external device can say this: the kind is MEASURED by the worker when it probes
    /// the model (a pin with no conductive coupling to any other node carries heat, not current) and
    /// arrives on the descriptor. Nothing about the netlist reveals it — a thermal node is spelled
    /// exactly like any other.</para>
    /// </summary>
    private void CollectThermalNodes()
    {
        foreach (var ec in _nl.Components)
        {
            if (ec.Model is not ExternalDeviceModel ed) continue;

            foreach (var node in ed.Descriptor.Nodes)
            {
                if (node.QuantityKind != NodeQuantityKind.Thermal) continue;

                // Same port→node mapping the residual uses: port p spans Nodes[2p] and Nodes[2p+1].
                int p  = node.Index;
                int np = ec.Nodes.Length > 2 * p ? ec.Nodes[2 * p] : 0;
                if (np <= 0 || np - 1 >= _nodeCount) continue;   // grounded, or not an unknown

                if (_thermalNodes.TryAdd(np - 1, $"{ec.ComponentType}:{ec.InstancePath}"))
                    _thermalHoldC[np - 1] = Temperature.ResolveDeviceC(ec.Parameters, _nl.AmbientC);
            }
        }
    }

    /// <summary>
    /// Above this, a thermal resistance is not a thermal resistance. Defined in
    /// <see cref="Temperature.ImplausibleThermalResistanceCPerW"/>, which the elaborator draws the
    /// same line from; kept named here because it is part of this engine's public surface.
    /// </summary>
    public const double ImplausibleThermalResistance = Temperature.ImplausibleThermalResistanceCPerW;

    /// <summary>
    /// How far a thermal node's reference may sit from the ambient before it is not the ambient.
    /// A degree is well below any real difference between an ambient and a heatsink base, and well
    /// above the numerical slack in reading one out of a linear solve.
    /// </summary>
    private const double AmbientReferenceSlackC = 1.0;

    /// <summary>What the circuit alone does to one thermal node, with the device contributing nothing.</summary>
    /// <param name="ReferenceC">
    /// The temperature the node is held at with no dissipation — what the network references it to.
    /// </param>
    /// <param name="ResistanceCPerW">
    /// The driving-point thermal resistance seen looking into the node: the rise it takes per watt.
    /// </param>
    /// <param name="DeviceReferenced">
    /// The node's only thermal path is the DEVICE'S OWN: the model carries a real thermal
    /// conductance on this node while the network around it carries none.
    ///
    /// <para>It is recorded because <see cref="ReferenceC"/> cannot describe such a node. That
    /// number is read from the linear network, and a model's own thermal resistance is not in it —
    /// so a node referenced entirely by its model reads as referenced to zero, which is exactly how
    /// a network wrongly tied to electrical ground reads. The two are only distinguishable by which
    /// side the path is on.</para>
    /// </param>
    private readonly record struct ThermalMeasurement(
        double ReferenceC, double ResistanceCPerW, bool DeviceReferenced = false);

    /// <summary>
    /// Measures what the circuit does to each thermal node, from the linear network the components
    /// already stamped. Empty when that network has no solution to read.
    ///
    /// <para><b>Both numbers come out of one factorization, and both are solves rather than
    /// estimates.</b> The reference is the linear solve itself — the nonlinear devices left out IS
    /// "no dissipation", so what a thermal row reads there is the temperature the network holds it
    /// at. The resistance is the same matrix against a unit current injected at that row, which is
    /// the driving-point resistance by definition.</para>
    ///
    /// <para><b>Why the resistance is not read off the diagonal.</b> `1/G[row,row]` looks like a
    /// safe lower bound and is not one: a node held by an IDEAL source has no conductance on its
    /// diagonal at all, because a voltage source lives in a branch row. The diagonal reads zero, the
    /// bound reads infinity, and the best-referenced node possible — a perfect isothermal boundary,
    /// which is exactly how a bench pins a part at a stated case temperature — draws the loudest
    /// "no path at all" warning in the file. Observed on a kit's own reference bench, where the
    /// answer was correct to six figures. A solve has no such blind spot.</para>
    /// </summary>
    private Dictionary<int, ThermalMeasurement> MeasureThermalNodes(int size)
    {
        var measured = new Dictionary<int, ThermalMeasurement>();
        if (_thermalNodes.Count == 0) return measured;

        var ownConductance = DeviceThermalConductance();

        var j = new List<(int R, int C, double V)>(size * 4);
        for (int i = 0; i < size; i++)
            for (int k = 0; k < size; k++)
            {
                double g = _gAug[i, k];
                if (i == k && i < _nodeCount) g += DefaultGmin;
                if (g != 0.0) j.Add((i, k, g));
            }

        var x     = new double[size];
        var probe = new double[size];
        try
        {
            var csc  = AssembleCsc(j, size);
            var perm = AMD.Generate(csc, ColumnOrdering.MinimumDegreeAtA);
            var lu   = SparseLU.Create(csc, perm, 1.0);
            if (lu is null) return measured;

            lu.Solve(_bSource, x);

            foreach (int row in _thermalNodes.Keys)
            {
                if (row >= size || !double.IsFinite(x[row])) continue;

                Array.Clear(probe);
                probe[row] = 1.0;                       // one watt in, at this node only
                var rise = new double[size];
                lu.Solve(probe, rise);
                if (!double.IsFinite(rise[row])) continue;

                // The device's own path back, in parallel: it shunts this node exactly as a
                // resistor to ground would, so the two combine as conductances and nothing more.
                double network = Math.Abs(rise[row]);
                double gOwn    = ownConductance.TryGetValue(row, out double g0) ? g0 : 0.0;
                double total   = double.IsPositiveInfinity(gOwn)
                               ? 0.0
                               : 1.0 / (SafeReciprocal(network) + gOwn);

                // WHICH SIDE THE PATH IS ON, kept separately from how good it is. A device that
                // carries its own thermal resistance and a design that wired one produce the same
                // total; what differs is that the first leaves nothing to read the node's reference
                // from, because a Jacobian entry is not in the linear system this was solved out of.
                // An infinite gOwn is the device REFUSING the point — nothing was learned there, so
                // nothing is claimed.
                bool networkPath = network <= ImplausibleThermalResistance;
                bool devicePath  = double.IsFinite(gOwn) && gOwn > 1.0 / ImplausibleThermalResistance;

                measured[row] = new ThermalMeasurement(x[row], total, devicePath && !networkPath);
            }
        }
        catch
        {
            // A diagnostic that cannot be computed is not a failure to report — the solve itself is
            // what has to work here, and it has its own singularity handling.
            return measured;
        }

        return measured;
    }

    /// <summary>1/x, with an infinite resistance reading as no conductance rather than as NaN.</summary>
    private static double SafeReciprocal(double x)
        => double.IsPositiveInfinity(x) ? 0.0 : (x <= 0.0 ? double.PositiveInfinity : 1.0 / x);

    /// <summary>
    /// How strongly each thermal node is held by the DEVICES on it, rather than by the network
    /// around them — the sum of each device's own positive conductance on that net, through its own thermal network
    /// (<see cref="ExternalThermalPaths"/>), in W/°C.
    ///
    /// <para><b>Why it has to be asked for separately.</b> The measurement above solves the LINEAR
    /// system, and a device's own internal thermal resistance is not in it: the device is nonlinear,
    /// so its conductance lives in a Jacobian the linear stamp never sees. A provider is entitled to
    /// carry one, and one that does has already referenced the node — the rise it solves for is the
    /// answer the design wanted, and treating the node as unreferenced would silently delete the
    /// part's self-heating.</para>
    ///
    /// <para><b>A real path is a POSITIVE conductance, not a non-zero one.</b> An electrothermal
    /// model's thermal diagonal is routinely non-zero and NEGATIVE: that entry is its self-heating
    /// FEEDBACK, which pushes the node away from a solution rather than holding it near one. Reading
    /// "non-zero" as "referenced" leaves the exact devices this exists for unreferenced, so the sign
    /// is the test — the same rule <c>Elaborator.SelfReferencedThermalNodes</c> draws, at the same
    /// all-zero point, which is where the solve's own ramp starts and therefore where any device
    /// that can be solved at all will answer.</para>
    ///
    /// <para>A device that refuses that point returns an INFINITE conductance: nothing was learned,
    /// and the conservative reading is that the node is fine as it is.</para>
    /// </summary>
    private Dictionary<int, double> DeviceThermalConductance()
    {
        var byRow = new Dictionary<int, double>();
        if (_thermalNodes.Count == 0) return byRow;

        foreach (var ec in _nl.Components)
        {
            if (ec.Model is not ExternalDeviceModel ed) continue;

            var thermalPins = ed.Descriptor.Nodes
                .Where(n => n.QuantityKind == NodeQuantityKind.Thermal)
                .ToList();
            if (thermalPins.Count == 0) continue;

            double[,]? dg;
            try   { dg = ec.Evaluate(new PortVoltages(new double[ec.Model.PortCount]),
                                     ControlCurrents.Empty).Dg; }
            catch { dg = null; }   // refused the point: nothing learned, so nothing claimed

            // Per NET, through the device's own thermal network (ExternalThermalPaths): a pin collapsed onto an internal
            // node has its 1/Rth at that node's index, not on its own diagonal (issue 67).
            var nets = dg is null
                ? thermalPins.Select(n => ec.Nodes.Length > 2 * n.Index ? ec.Nodes[2 * n.Index] : 0).Distinct()
                             .ToDictionary(np => np, _ => double.PositiveInfinity)
                : ExternalThermalPaths.HeldByDevice(ec, ed, dg);
            foreach (var (np, held) in nets)
            {
                if (np <= 0 || np - 1 >= _nodeCount) continue;
                int row = np - 1;
                double g = Math.Max(0.0, held);
                byRow[row] = byRow.TryGetValue(row, out double had) ? had + g : g;
            }
        }

        return byRow;
    }

    /// <summary>
    /// Reports the two ways a thermal node ends up somewhere nothing intended: too weakly referenced
    /// to be a thermal path at all, and referenced to GROUND rather than to the ambient.
    ///
    /// <para><b>Neither is refused, and both are easy to miss.</b> Where the solve converges the
    /// network is well conditioned, it takes the same number of iterations, and every number that
    /// comes back is finite and plausible. What is wrong is the temperature the model was evaluated
    /// at, and there is no symptom to notice — which is precisely the case a user cannot see and the
    /// solver cannot object to.</para>
    ///
    /// <para><b>Weakly referenced</b> — the device's own dissipated power sets the node to P × R, and
    /// with R at keep-alive scale that is tens of thousands of degrees, which a model clamps and
    /// evaluates without complaint. Where it does NOT converge, that same reading is what
    /// <see cref="Run"/> retries against, so the rows measured this way are recorded on the way past
    /// — recorded only: what to do about them is a decision the solve's own outcome makes.</para>
    ///
    /// <para><b>Referenced to ground</b> — the standard electrothermal sub-network is a thermal
    /// resistance and capacitance in parallel, connected NOT to ground but to a source whose value is
    /// the ambient temperature; the node's voltage is then the junction temperature itself, ambient
    /// plus rise. Tie the same R to ground instead and the node carries the RISE alone, so the model
    /// runs short by the whole ambient — typically 25 °C, which on a part with real temperature
    /// coefficients moves the answer by several percent.</para>
    ///
    /// <para>The ground test is deliberately narrow. It is not "the reference differs from the
    /// ambient" — a heatsink base or a second thermal stage legitimately sits at its own temperature,
    /// and a check that fired there would go off loudest on the designs that modelled most carefully.
    /// It is "the reference is zero WHILE the ambient is not". A design whose ambient really is 0 °C
    /// says so and is silent. And a node that has no usable reference at all is left to the
    /// resistance case above rather than being reported twice for one condition.</para>
    ///
    /// <para>Narrower still since: a node whose only thermal path is the DEVICE'S OWN is skipped
    /// entirely. Some compiled electrothermal models carry their own RC and add the ambient
    /// internally, so what they solve for is the rise above a thermal ground — correct by design,
    /// and indistinguishable from a mis-wired network in the linear reference alone. Which side the
    /// path is on is what separates them.</para>
    /// </summary>
    private void ReportThermalNodes(int size)
    {
        var measured = MeasureThermalNodes(size);
        double ambient = _nl.AmbientC;

        foreach (var (row, owner) in _thermalNodes.OrderBy(e => e.Key))
        {
            string node = NodeName(row);

            if (!measured.TryGetValue(row, out var m)) continue;

            if (m.ResistanceCPerW > ImplausibleThermalResistance)
            {
                // Remembered, not acted on. Run() reaches for this only if the solve then fails.
                if (!_heldThermalRows.Contains(row)) _unreferencedThermalRows.Add(row);

                // A NOTE, not a warning: this is a MEASUREMENT of what the design's own network
                // does to this node, reported on every run whether or not anything came of it.
                // Whether it cost the run an operating point — and what was done about that — is
                // said separately, by the one message that only appears when it did.
                _nl.AddNoteOnce(
                    $"thermal-resistance:{owner}:{row}",
                    $"{owner}: the thermal node '{node}' reaches its reference only through " +
                    $"{(double.IsPositiveInfinity(m.ResistanceCPerW) ? "no path at all" : $"{m.ResistanceCPerW:G3} °C/W")}, " +
                    $"which is not a thermal resistance — real values are a few hundred °C/W at most. " +
                    $"The device's own dissipated power sets this node's temperature, so the model " +
                    $"will run at whatever that resistance implies. Connect it to the thermal network " +
                    $"the rest of the design uses.");
                continue;   // no usable reference — the reading below would be meaningless
            }

            // A NODE REFERENCED BY ITS OWN MODEL IS NOT A NETWORK TIED TO GROUND, however alike the
            // two read here. Some compiled electrothermal models carry their own thermal RC and add
            // the ambient to it themselves, so the node they solve for is the RISE, referenced to the
            // thermal ground — which is correct, and is the whole design of the model. The reference
            // read below comes out of the LINEAR network, where such a model contributes nothing, so
            // it reads zero for exactly the reason it should.
            //
            // Warning here would fire on every correctly-modelled part of that kind, on every run,
            // and a warning that fires when nothing is wrong is worse than no warning at all: it is
            // what stops the real one being read. The check the design still needs is untouched — a
            // design that wires its OWN thermal network to ground has a network path, and lands
            // below.
            if (m.DeviceReferenced) continue;

            if (Math.Abs(ambient) <= AmbientReferenceSlackC) continue;   // the ambient IS ground here
            if (Math.Abs(m.ReferenceC) > AmbientReferenceSlackC) continue;

            _nl.AddWarningOnce(
                $"thermal-ground-reference:{owner}:{row}",
                $"{owner}: the thermal node '{node}' is referenced to {m.ReferenceC:0.###} °C, but the " +
                $"design's ambient is {ambient:0.##} °C. A thermal network carries the junction " +
                $"temperature, so its resistance belongs between this node and a source holding the " +
                $"ambient — tied to ground instead, this node carries only the rise and the model " +
                $"runs {ambient:0.##} °C cold.");
        }
    }

    /// <summary>
    /// Resolve C[n] references to branch indices for all SDD components.
    /// Must run after the linear stamp loop so LastBranchIndex / PortBranchIndices are valid.
    /// </summary>
    private void ResolveControlCurrentBranches()
    {
        foreach (var ec in _nl.Components)
        {
            if (ec.Model is not SddModel sdd) continue;
            if (sdd.ControlRefs.Length == 0) continue;
            ResolveForSdd(sdd, ec);
        }
    }

    private void ResolveForSdd(SddModel sdd, ElaboratedComponent owner)
    {
        for (int i = 0; i < sdd.ControlRefs.Length; i++)
        {
            var (n, refInst, port) = sdd.ControlRefs[i];

            var target = FindControlTarget(_nl, owner, refInst)
                ?? throw new InvalidOperationException(
                    $"SDD '{sdd.Name}': C[{n}]={refInst} — no sibling component named '{refInst}' " +
                    $"found in the netlist. Check the instance name.");

            sdd.ControlBranchIndices[i] = GetControlBranchIndex(sdd.Name, n, port, target);
        }
    }

/// <summary>
/// Finds the component a <c>C[n]</c> reference names, SIBLING-FIRST.
///
/// <para><b>A control-current reference is written in the netlist that declares it, so it names a
/// SIBLING</b> — <c>C[1]=V_sense</c> inside a cell means that cell's own <c>V_sense</c>. After
/// flattening every instance carries its path (<c>X1.V_sense</c>), so matching the bare name against
/// the full path finds a top-level device and nothing else: an imported subcircuit whose behavioural
/// source reads a sensed current would resolve at the top level and fail the moment the same
/// definition was placed as a cell, which is the ordinary way to use it.</para>
///
/// <para>The device's own path prefix is tried first, then the name as written — so a reference that
/// already states a full path, and every top-level design that works today, is unchanged.</para>
/// </summary>
    internal static ElaboratedComponent? FindControlTarget(
        ElaboratedNetlist nl, ElaboratedComponent owner, string refInst)
        => HeldVoltages.ControlTarget(nl, owner.InstancePath, refInst);

    private static int GetControlBranchIndex(string sddName, int n, int port, ElaboratedComponent target)
    {
        const string AllowedKinds = "Vdc, VCVS, V_1Tone/V_nTone, IProbe, WSProbe, L (Inductor), SRLC, PRLC, SRL, SLC, PRL, PLC, SnP, Z_Port";
        return target.Model switch
        {
            VdcModel        vdc  => ValidateSinglePortBranch(sddName, n, port, vdc.LastBranchIndex,  "Vdc"),
            ToneSourceModel tone => ValidateSinglePortBranch(sddName, n, port, tone.LastBranchIndex, "V_1Tone/V_nTone"),
            // An ideal current source's current is an INPUT, not a solved unknown — it allocates no
            // branch to point at. Named explicitly because "the other tone source works" is exactly
            // the wrong inference to leave the user to draw from a generic list of allowed kinds.
            CurrentToneSourceModel => throw new InvalidOperationException(
                $"SDD '{sddName}': C[{n}]={target.InstancePath} is an ideal current source (I_1Tone/I_nTone): " +
                $"its current is an input, not a solved unknown, so it has no branch to reference. " +
                $"Put an IProbe in series with it and reference that instead."),
            SeriesProbeModelBase probe => ValidateSinglePortBranch(sddName, n, port, probe.LastBranchIndex, target.ComponentType),
            // The ideal voltage-GAIN source. Its branch current is a solved unknown exactly as a
            // Vdc's is, so it is referenceable for the same reason — and a behavioural source that
            // reads the current out of another behavioural source is an ordinary thing to write.
            VcvsModel   vcvs  => ValidateSinglePortBranch(sddName, n, port, vcvs.LastBranchIndex, "VCVS"),
            // L, SRLC and PRLC — every model carrying an inductor branch (IInductiveBranch).
            IInductiveBranch ind => ValidateSinglePortBranch(sddName, n, port, ind.LastBranchIndex, target.ComponentType),
            SnpModel    snp   => ValidateMultiPortBranch(sddName, n, port, snp.PortBranchIndices,  snp.Inverse ? "Deembed" : "SnP"),
            ZPortModel  zp    => ValidateMultiPortBranch(sddName, n, port, zp.PortBranchIndices,   "Z_Port"),
            _ => throw new InvalidOperationException(
                $"SDD '{sddName}': C[{n}]={target.InstancePath} references a '{target.ComponentType}' " +
                $"which is not a referenceable device class. Allowed: {AllowedKinds}.")
        };
    }

    private static int ValidateSinglePortBranch(string sddName, int n, int port, int branchIdx, string kind)
    {
        if (port > 1)
            throw new InvalidOperationException(
                $"SDD '{sddName}': Cport[{n}]={port} — {kind} is a two-terminal device; " +
                $"Cport must be absent or 1.");
        if (branchIdx < 0)
            throw new InvalidOperationException(
                $"SDD '{sddName}': C[{n}] — {kind} branch index not yet assigned. " +
                $"Ensure the referenced device is stamped before resolution.");
        return branchIdx;
    }

    private static int ValidateMultiPortBranch(string sddName, int n, int port, int[] indices, string kind)
    {
        if (port == 0)
            throw new InvalidOperationException(
                $"SDD '{sddName}': C[{n}] references a {kind} device; " +
                $"Cport[{n}]=<port> is required for multi-port references.");
        if (port < 1 || port > indices.Length)
            throw new InvalidOperationException(
                $"SDD '{sddName}': Cport[{n}]={port} is out of range for {kind} device " +
                $"with {indices.Length} port(s). Valid range: 1..{indices.Length}.");
        if (indices[port - 1] < 0)
            throw new InvalidOperationException(
                $"SDD '{sddName}': C[{n}] — {kind} port {port} branch index not yet assigned.");
        return indices[port - 1];
    }

    /// <summary>
    /// Capture each SDD's control-current values at the converged DC operating point into
    /// SddModel.ControlBias (using the DC-resolved branch indices, still in place here). The
    /// S-parameter engine reads these to seed its small-signal linearization, then re-resolves
    /// ControlBranchIndices against its own MNA. No-op when no SDD has control references.
    /// </summary>
    private void CaptureControlBias(double[] xFull)
    {
        foreach (var ec in _nl.Components)
        {
            if (ec.Model is not SddModel sdd || sdd.ControlRefs.Length == 0) continue;
            for (int i = 0; i < sdd.ControlBranchIndices.Length; i++)
            {
                int br = sdd.ControlBranchIndices[i];
                sdd.ControlBias[i] = (br >= 0 && br < xFull.Length) ? xFull[br] : 0.0;
            }
        }
    }

    /// <summary>R-wbt-4a0 — every wBond's array currents at <paramref name="x"/>, as <see cref="ExtractProbeCurrents"/>
    /// reads an IProbe's: the branch row the model's last Stamp was given.</summary>
    /// <summary>brief DOH-9 — each heated line's DC current into pin 1 per strip, per line of its multiplier: its DC shorts'
    /// branch rows (m shorts in parallel are one short, so a row carries all m), or for a line with no short, its own DC stamp's
    /// current.</summary>
    private IReadOnlyDictionary<string, double[]> ExtractTraceDcCurrents(double[] x)
    {
        var map = new Dictionary<string, double[]>(StringComparer.Ordinal);
        double M(ElaboratedComponent ec) => Math.Max(1.0, ec.Multiplicity);
        foreach (var ec in _nl.Components)
        {
            if (!TraceTemperatureCubes.IsHeated(ec)) continue;
            if (_traceShortRows.TryGetValue(ec.InstancePath, out var rows))
            {
                map[ec.InstancePath] = [.. rows.Select(br => br >= 0 && br < x.Length ? x[br] / M(ec) : 0.0)];
                continue;
            }
            System.Numerics.Complex V(int node) => node > 0 && node - 1 < x.Length ? x[node - 1] : 0.0;
            map[ec.InstancePath] = ec.Model switch
            {
                ICoupledTraceHeated c => [.. c.PinCurrents(0.0, [.. c.StripPins.Select(p => V(ec.Nodes[p.Near]))],
                                                                [.. c.StripPins.Select(p => V(ec.Nodes[p.Far]))]).Select(i => i.Real)],
                ITraceHeated line when line.CurrentRow is var r && r >= 0 && r < x.Length
                    => [line.PinCurrentFromRow(0.0, ec.Nodes.Length > 1 ? V(ec.Nodes[1]) : 0.0, x[r]).Real],
                ITraceHeated line => [line.PinCurrent(0.0, V(ec.Nodes[0]), ec.Nodes.Length > 1 ? V(ec.Nodes[1]) : 0.0).Real],
                _ => [],
            };
        }
        return map;
    }

    private IReadOnlyDictionary<string, double[]> ExtractWBondArrayCurrents(double[] x)
    {
        var map = new Dictionary<string, double[]>(StringComparer.Ordinal);
        foreach (var ec in _nl.Components)
        {
            if (ec.Model is not WBondModel wb) continue;
            var i = new double[wb.ArrayCount];
            for (int k = 0; k < i.Length; k++)
            {
                int br = wb.ArrayBranchIndices[k];
                i[k] = br >= _nodeCount && br < _systemSize && br < x.Length ? x[br] : 0.0;
            }
            map[ec.InstancePath] = i;
        }
        return map;
    }

    private IReadOnlyDictionary<string, double> ExtractProbeCurrents(double[] x)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var ec in _nl.Components)
        {
            if (ec.Model is not SeriesProbeModelBase probe) continue;
            int br = probe.LastBranchIndex;
            if (br >= _nodeCount && br < _systemSize)
                map[ec.InstancePath] = x[br];
        }
        return map;
    }

    /// <summary>
    /// Asks every external device what it computed at this solution, and labels each answer with the
    /// instance it came from.
    ///
    /// <para><b>Called from inside the solve, at the converged x, and not from the packer.</b> A
    /// compact model writes its operating-point variables during a LOAD, so what a read hands back
    /// describes whichever bias was evaluated last — which makes the whole of a read-back a question
    /// of position in time rather than of arithmetic. Read one step later, after the next sweep
    /// point has re-elaborated or a linearisation has probed the device at another bias, and every
    /// number is plausible and belongs to a different operating point. That is the failure this
    /// placement exists to make impossible.</para>
    ///
    /// <para><b>The evaluation is deliberate, not a side effect of asking.</b> The last thing a solve
    /// does happens to leave most devices at x already — but "happens to" is not a property anything
    /// holds shut, so the bias is stated here rather than inherited.</para>
    ///
    /// <para><b>Everyone pays for it, including the user who never plots one.</b> That is one worker
    /// round trip per external device per converged DC point, which is small beside the solve that
    /// produced the point and is not zero. The alternative — a per-run switch — makes a result
    /// present or absent depending on a setting, which is the single thing the Data Display's picker
    /// is worst at explaining. Revisit if it is ever MEASURED to matter; not before.</para>
    ///
    /// <para>A device that declares no op-vars is not asked at all, so a circuit with none adds no
    /// round trips and no cubes.</para>
    /// </summary>
    private Dictionary<string, double> CollectOperatingPointVars(double[] x)
    {
        var map = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var ec in _nl.Components)
        {
            // Declares some AND was left switched on: an instance whose read-back the user turned
            // off is never asked, so switching it off removes the round trip and not just the cube.
            if (ec.Model is not ExternalDeviceModel ed || !ed.ReportsOperatingPoint) continue;

            // Same port→node mapping the residual uses: port p spans Nodes[2p] and Nodes[2p+1], and
            // an external device's ports are laid out one per node against ground.
            int portCount = ed.PortCount;
            var portV     = new double[portCount];
            for (int p = 0; p < portCount; p++)
            {
                int np = ec.Nodes.Length > 2 * p     ? ec.Nodes[2 * p]     : 0;
                int nm = ec.Nodes.Length > 2 * p + 1 ? ec.Nodes[2 * p + 1] : 0;
                portV[p] = NodeV(x, np) - NodeV(x, nm);
            }

            IReadOnlyDictionary<string, double>? vals;
            try
            {
                vals = ed.ReadOperatingPointAt(portV);
            }
            catch (ExternalDeviceException)
            {
                // A read-back is a diagnostic, never the answer. A provider that will not report one
                // — an older worker, a model that refuses this bias on a second look — must not turn
                // a converged operating point into a failed run.
                continue;
            }
            if (vals is null) continue;

            foreach (var (name, value) in vals)
                map[$"{ec.InstancePath}.{name}"] = value;
        }

        return map;
    }

    private DcResult Solve()
    {
        DcResult result;
        try
        {
            result = _settings.DcBiasStepping switch
            {
                DcBiasSteppingMode.Always      => SolveRamped(),
                DcBiasSteppingMode.Never       => SolveDirect(throwOnFailure: true),
                DcBiasSteppingMode.IfNecessary => SolveIfNecessary(),
                _                              => throw new ArgumentOutOfRangeException(nameof(_settings))
            };
        }
        catch (NonlinearDcNotConvergedException) when (RefusedThroughout() is { } refusal)
        {
            throw refusal;
        }
        return !result.Converged && RefusedThroughout() is { } stopped ? throw stopped : result;
    }

    /// <summary>
    /// Brief vendorlib-15 R-vl15-2: a solve in which a model refused EVERY point it was asked to evaluate has no operating
    /// point to give, not a poor one — a compiled model that declines to run (an expiry date, a node lock, a licence file
    /// it cannot find) refuses the first point and every one after it. Returned as a non-converged result it reached the
    /// user as a node table of zeros and, headlessly, exit code 2, so it is raised as the model's own refusal instead.
    /// A model that refuses SOME points is untouched: a refusal is still an ordinary outcome of trying a bias, and the
    /// step is shortened as before. Null when any evaluation succeeded or nothing was refused.
    /// </summary>
    private ExternalDeviceException? RefusedThroughout()
        => _evaluations == 0 && _lastRefusal is { } refusal
            ? new ExternalDeviceException(
                "DC stopped: a model refused every point it was asked to evaluate, so there is no operating point. " + refusal)
            : null;

    /// <summary>How many residual-and-Jacobian builds evaluated every device without a refusal.</summary>
    private long _evaluations;

    /// <summary>
    /// IfNecessary: try direct cold-start first; fall back to ramp if it fails.
    /// </summary>
    private DcResult SolveIfNecessary()
    {
        var direct = SolveDirect(throwOnFailure: false);
        if (direct.Converged) return _unsettled is null ? direct : SolveSettledRamp(direct);
        // Direct failed — fall back to ramped continuation, and to conductance stepping when that fails too.
        bool deferred = _deferFailureReport;
        _deferFailureReport = true;
        var ramped = SolveRamped();
        _deferFailureReport = deferred;
        if (!ramped.Converged && SolveByConductance(ramped) is { } stepped) { _deferredFailureReport = null; return stepped; }
        if (!deferred) EmitDeferredFailureReport();
        return ramped;
    }

    /// <summary>
    /// The operating point by conductance stepping, or null: every node gets the same conductance to ground, large enough that the circuit is
    /// nearly linear, which is then removed a step at a time with each solution starting the next. A source ramp stops at the bias where a switch
    /// or a hard limit flips, since the solution jumps there; here the sources are at full value throughout and there is no such bias to pass. A circuit with a temperature among its nodes is left alone:
    /// a conductance to ground would tie it to 0 °C, and with heat feeding back on itself what that settles on is no operating point.
    /// Where this stops at such a jump too, <see cref="FollowInTime"/> goes on from the last conductance that solved, and then <see cref="GiveBack"/>.
    /// </summary>
    private DcResult? SolveByConductance(DcResult ramped)
    {
        const double Start = 1e-2, Last = 1e-13, Finest = 1.0005, Shortest = 1e-7;
        const int MaxConductanceBuilds = 4000;
        if (_thermalNodes.Count > 0) return null;
        double[]? solved = null;
        double done = double.PositiveInfinity, g = Start, factor = 10;
        int builds = 0;
        int[]? perm = null;
        while (builds < MaxConductanceBuilds)
        {
            var y = solved ?? new double[_systemSize];
            bool ok = false;
            double[]? from = null, step = null;
            double lambda = 1, was = 0;
            for (int inner = 0; inner < _settings.NonlinearMaxIter && builds < MaxConductanceBuilds; inner++)
            {
                builds++;
                bool read = TryBuildResidualAndJacobian(y, 1.0, out var f, out var j);
                if (read && g > 0)
                    for (int i = 0; i < _nodeCount; i++) { f[i] += g * y[i]; j.Add((i, i, g)); }
                double now = read ? L2(f) : double.PositiveInfinity;
                // a switch a millivolt wide is stepped over and back again for ever by full steps, the residual leaping each time
                if (from is not null && !(now < 10 * was) && now > _settings.NonlinearAbsTol && lambda > Shortest)
                {
                    lambda *= 0.5;
                    y = Advance(from, step!, lambda);
                    continue;
                }
                if (!read || NewtonStep(f, j, ref perm) is not { } dx) break;
                if (IsSettled(y, dx)) { ok = true; break; }
                (from, step, lambda, was) = (y, dx, 1, now);
                y = Advance(y, dx, 1.0);
            }
            if (ok)
            {
                solved = y;
                if (g <= 0) break;
                done = g;
                g = g <= Last ? 0 : g / factor;
                factor = Math.Min(10, factor * factor);
                continue;
            }
            if (solved is null)
            {
                g *= 10;                       // the start itself is too light a hold
                if (g > 1e3) return null;
                continue;
            }
            factor = Math.Sqrt(factor);
            if (factor < Finest) break;
            g = done / factor;
        }
        if (solved is null) return null;
        if (g > 0)
        {
            // the solution jumps as the conductance leaves too: a switch or a limit flips. In time it goes where its currents push it.
            var (past, more) = FollowInTime(solved, 1.0);
            builds += more;
            if (past is null) { (past, more) = GiveBack(solved); builds += more; }
            if (past is null) { (past, more) = GiveBack(new double[_systemSize]); builds += more; }
            if (past is null) return null;
            solved = past;
        }
        // a current with no DC return settles on gmin alone, at a voltage no circuit has
        for (int i = 0; i < _nodeCount; i++) if (!(Math.Abs(solved[i]) < 1e9)) return null;
        if (SafeResidualVector(solved, 1.0) is not { } last || !ResidualConverged(solved, last)) return null;
        CaptureControlBias(solved);
        return new DcResult(solved[.._nodeCount], true, ramped.Iterations + builds, L2(last), ramped.Trace, ExtractProbeCurrents(solved), last, _branchOwners,
                            CollectOperatingPointVars(solved))
            { WBondArrayCurrents = ExtractWBondArrayCurrents(solved), TraceDcCurrents = ExtractTraceDcCurrents(solved) };
    }

    /// <summary>
    /// For a direct solve that met the residual tolerance at a point Newton's next step still leaves: the ramp, settled at
    /// every step, so a node held by a very large resistance never gets far from its answer. When that does not settle
    /// either, the direct point is returned as before, with a warning naming the unknown that is still moving.
    /// </summary>
    private DcResult SolveSettledRamp(DcResult direct)
    {
        string moving = _unsettled!;
        bool deferred = _deferFailureReport;
        string? held = _deferredFailureReport;
        _deferFailureReport = _settleEveryStep = true;
        var ramped = SolveRamped();
        _settleEveryStep = false;
        _deferFailureReport = deferred;
        _deferredFailureReport = held;
        if (ramped.Converged && _unsettled is null) return ramped;
        CaptureControlBias(_unsettledX);
        _nl.AddWarningOnce("dc-unsettled", $"DC: the currents balance, but {moving}. The operating point may be wrong: a node " +
            "held only by a very large resistance settles better with a smaller one to the node it should follow.");
        return direct;
    }

    /// <summary>The unknown the last full-bias solve left moving, or null when it settled.</summary>
    private string? _unsettled;
    private double[] _unsettledX = [];

    /// <summary>Settle each step of the ramp, not only full bias.</summary>
    private bool _settleEveryStep;

    /// <summary>
    /// Direct cold-start Newton solve (sources at full bias, single-step attempt).
    /// </summary>
    private DcResult SolveDirect(bool throwOnFailure)
    {
        double[] x = new double[_systemSize];   // cold start: all zero, unless the caller handed a warm one
        if (_initialNodeVoltages is { } warm)
            Array.Copy(warm, x, Math.Min(warm.Length, _nodeCount));
        var      trace = new ConvergenceTrace();

        var (ok, iters, xNew, stepTrace) = NewtonAtFrac(x, 1.0);
        trace.Add(new StepRecord(1.0, iters, ok, stepTrace));

        double[] nodeV  = xNew[.._nodeCount];
        // A point the models refuse has no residual to report — asking for one throws the refusal
        // back out of the engine, which turns "did not converge" into an unhandled exception.
        double[]? fv    = SafeResidualVector(xNew, 1.0);
        double finalRes = fv is not null ? L2(fv) : double.PositiveInfinity;
        bool converged  = ok && fv is not null && ResidualConverged(xNew, fv);

        if (!converged && throwOnFailure)
            throw new NonlinearDcNotConvergedException(iters, finalRes);

        CaptureControlBias(xNew);   // seed SDD.ControlBias for a downstream S-param linearization
        // Only for a point that HAS an operating point. A failed direct attempt is routinely
        // followed by the ramp under IfNecessary, so collecting here would spend a round trip per
        // device on an answer that is about to be thrown away — and reporting a read-back for a
        // bias the solve did not reach is worse than reporting none.
        return new DcResult(nodeV, converged, iters, finalRes, trace, ExtractProbeCurrents(xNew),
                            operatingPointVars: converged ? CollectOperatingPointVars(xNew) : null)
            { WBondArrayCurrents = ExtractWBondArrayCurrents(xNew), TraceDcCurrents = ExtractTraceDcCurrents(xNew) };
    }

    /// <summary>
    /// Ramped continuation: walk sources 0→1 in DcBiasRampSteps equal steps with step-halving backoff.
    /// </summary>
    private DcResult SolveRamped()
    {
        double[] x          = new double[_systemSize];  // cold start: all zero
        int      rampSteps  = Math.Max(1, _settings.DcBiasRampSteps);
        double   targetFrac = 0.0;
        double   stepFrac   = 1.0 / rampSteps;
        int      totalIters = 0;
        var      trace      = new ConvergenceTrace();
        int      budget     = IterationBudget();

        while (targetFrac < 1.0 - 1e-12)
        {
            // THE BUDGET IS ENFORCED HERE, not just described in the settings. A ramp step that
            // succeeds only after halving leaves `targetFrac` barely moved, so the outer loop runs
            // again from almost the same place — and with nothing bounding it, a solve that creeps
            // can spend an unlimited number of Newton iterations arriving nowhere. Measured on a
            // real design whose thermal network cannot settle: 403,893 iterations, every one of them
            // a round trip to an external model, before the answer "did not converge" that was
            // already true at a few thousand.
            if (totalIters >= budget)
            {
                double[] nvOut     = x[.._nodeCount];
                double[] fOverrun  = SafeResidualVector(x, 1.0) ?? [];
                _lastX = x; ReportWorstResiduals(fOverrun);
                return new DcResult(nvOut, false, totalIters,
                                    fOverrun.Length > 0 ? L2(fOverrun) : double.PositiveInfinity, trace,
                                    ExtractProbeCurrents(x), fOverrun, _branchOwners)
                    { WBondArrayCurrents = ExtractWBondArrayCurrents(x), TraceDcCurrents = ExtractTraceDcCurrents(x) };
            }

            double nextFrac = Math.Min(targetFrac + stepFrac, 1.0);
            bool   stepped  = false;

            for (int attempt = 0; attempt < _settings.NonlinearMaxHalvings; attempt++)
            {
                var (ok, iters, xNew, stepTrace) = NewtonAtFrac(x, nextFrac);
                trace.Add(new StepRecord(nextFrac, iters, ok, stepTrace));
                totalIters += iters;
                if (ok)
                {
                    x          = xNew;
                    targetFrac = nextFrac;
                    stepped    = true;
                    break;
                }
                nextFrac = (targetFrac + nextFrac) * 0.5;
                if (nextFrac - targetFrac < 1e-12) break;
            }

            if (!stepped)
            {
                double[] nv    = x[.._nodeCount];
                double[] fFail = SafeResidualVector(x, 1.0) ?? [];
                _lastX = x; ReportWorstResiduals(fFail);
                return new DcResult(nv, false, totalIters,
                                    fFail.Length > 0 ? L2(fFail) : double.PositiveInfinity, trace,
                                    ExtractProbeCurrents(x), fFail, _branchOwners)
                    { WBondArrayCurrents = ExtractWBondArrayCurrents(x), TraceDcCurrents = ExtractTraceDcCurrents(x) };
            }
        }

        double[] nodeV = x[.._nodeCount];

        // ONE build, both answers. The norm is just the length of this vector, and
        // BuildResidualAndJacobian evaluates every nonlinear device — asking for the norm and the
        // vector separately doubles the cost of finishing a solve, which a timing budget notices.
        double[] fFinal  = SafeResidualVector(x, 1.0) ?? [];
        double   finalRes = fFinal.Length > 0 ? L2(fFinal) : double.PositiveInfinity;

        bool converged = fFinal.Length > 0 && ResidualConverged(x, fFinal);

        CaptureControlBias(x);   // seed SDD.ControlBias for a downstream S-param linearization
        return new DcResult(nodeV, converged, totalIters, finalRes, trace,
                            ExtractProbeCurrents(x), fFinal, _branchOwners,
                            converged ? CollectOperatingPointVars(x) : null)
            { WBondArrayCurrents = ExtractWBondArrayCurrents(x), TraceDcCurrents = ExtractTraceDcCurrents(x) };
    }

    /// <summary>
    /// The most Newton iterations a ramped solve may spend in total — exactly the budget the
    /// settings already describe: every ramp step, each retried down to its last halving, each
    /// running to the iteration limit. Nothing new is being decided here; it is the existing
    /// numbers being held to.
    /// </summary>
    private int IterationBudget()
        => Math.Max(1, _settings.DcBiasRampSteps)
         * Math.Max(1, _settings.NonlinearMaxHalvings)
         * Math.Max(1, _settings.NonlinearMaxIter);

    /// <summary>
    /// Reports the unknowns furthest from settling when a solve gives up.
    ///
    /// <para>A failure could otherwise only say "residual 6.83", which is a number with no address:
    /// it names neither the part of the circuit that will not settle nor how far off it is, leaving
    /// bisecting the schematic as the only way forward. A handful of rows are almost always
    /// enormously worse than the rest.</para>
    ///
    /// <para><b>The unit is part of the diagnosis.</b> A thermal row's residual is in WATTS, and a
    /// temperature that will not settle reads nothing like a bias problem — saying which one this is
    /// may be the most useful word in the message.</para>
    ///
    /// <para>This is the one place that renders it. <c>SParameterEngine</c> used to derive the same
    /// report itself for the DC solve it runs, which meant two implementations of one idea and two
    /// near-identical warnings whenever both fired; it now adds only what is specific to what an
    /// S-parameter run does about the failure.</para>
    /// </summary>
    private void ReportWorstResiduals(double[] f)
    {
        // No residual at all: a model refused the very point the report would be read at — as one does on every point
        // when its own @(initial_step) refuses the instance (brief-modelcomposer-27: a linear-charge switch with no bias
        // point). Its sentence is then the whole story, and without this nothing reached the user.
        if (f.Length == 0)
        {
            if (_lastRefusal is { } only)
                Report("DC did not converge: a model refused every point it was asked to evaluate. The last refusal: " + only);
            return;
        }

        var worst = f.Select((r, i) => (Residual: Math.Abs(r), Index: i))
                     .OrderByDescending(e => e.Residual)
                     .Take(3)
                     .Where(e => e.Residual > 0)
                     .ToList();
        if (worst.Count == 0) return;

        var parts = worst.Select(e =>
        {
            // Past the node count the unknown is a branch current, which has no node name to give.
            if (e.Index >= _nodeCount)
            {
                string owner = _branchOwners.TryGetValue(e.Index, out var o)
                    ? o
                    : $"branch unknown #{e.Index - _nodeCount}";
                return $"{owner} branch (residual {e.Residual:G3} A)";
            }

            int    node = e.Index + 1;                   // index 0 is circuit node 1
            string name = node < _nl.Nodes.Count ? _nl.Nodes.NameOf(node) : $"node {node}";

            return _thermalNodes.ContainsKey(e.Index)
                ? $"{name} = {_lastX[e.Index]:G4} °C — a TEMPERATURE, not a bias (residual {e.Residual:G3} W)"
                : $"{name} = {_lastX[e.Index]:G4} V (residual {e.Residual:G3} A)";
        });

        string message = "DC did not converge. Worst-unsettled: " + string.Join("; ", parts) + ".";
        if (_lastRefusal is { } refusal) message += " The last point a model refused: " + refusal;
        Report(message);
    }

    private void Report(string message)
    {
        if (_deferFailureReport) { _deferredFailureReport = message; return; }
        _nl.AddWarningOnce("dc-worst-unsettled", message);
    }

    /// <summary>
    /// Releases a failure report that was held back for a retry which did not, in the end, help.
    /// </summary>
    private void EmitDeferredFailureReport()
    {
        if (_deferredFailureReport is { } m) _nl.AddWarningOnce("dc-worst-unsettled", m);
    }

    /// <summary>
    /// What to say when the operating point only exists once the weakly-referenced thermal nodes are
    /// held at the ambient. The design did not ask for this, so it names every node it did it to.
    /// </summary>
    private string ThermalHoldRetryMessage()
    {
        var named = _unreferencedThermalRows
            .Select(r => $"'{NodeName(r)}'" +
                         (_thermalNodes.TryGetValue(r, out var o) ? $" ({o}, {HoldC(r):0.##} °C)" : ""))
            .ToList();

        bool one = named.Count == 1;

        // Leads with what circuitRF DID, not with the failure that prompted it. The run this
        // message accompanies has an operating point and is reported as converged; a headline of
        // "no operating point" on a successful run reads as the run having failed.
        return $"DC re-solved with the thermal " +
               $"{(one ? "node" : "nodes")} {string.Join(", ", named)} held at " +
               $"{(one ? "its part's" : "their parts'")} own temperature — this run DID find an operating point, with no temperature " +
               $"rise on {(one ? "that part" : "those parts")}. The design as written does not: " +
               $"{(one ? "that node is" : "those nodes are")} held only by a resistance that is not " +
               $"a thermal resistance, which leaves {(one ? "it" : "them")} with no temperature to " +
               $"settle at — either no convergence at all, or hundreds of thousands of degrees at a " +
               $"residual small enough to pass for one. To model self-heating, connect each of these " +
               $"nodes through the part's thermal resistance to a source holding the ambient.";
    }

    /// <summary>The iterate the report above reads its values from — set alongside every call.</summary>
    private double[] _lastX = [];

    /// <summary>
    /// One point solved to the residual tolerance and, at full bias, then settled (<see cref="Settle"/>).
    /// </summary>
    private (bool OK, int Iters, double[] X, List<IterationRecord> Trace)
        NewtonAtFrac(double[] xStart, double frac)
    {
        var solved = NewtonToResidual(xStart, frac);
        _unsettled = null;
        if (!solved.OK || (frac < 1.0 && !_settleEveryStep)) return solved;
        var (x, extra) = Settle(solved.X, frac);
        return (true, solved.Iters + extra, x, solved.Trace);
    }

    /// <summary>The largest change another Newton step may still make, as volts (or amperes, or °C) plus a share of the value.</summary>
    private const double SettledAbs = 1e-6, SettledRel = 1e-9;
    private const int MaxSettleSteps = 8;

    /// <summary>
    /// Newton steps from a point whose residual already passes, until a step no longer moves any unknown.
    ///
    /// <para><b>Why the residual is not enough.</b> It is a current. A node joined to the rest only through 1e12 Ω leaves
    /// 1e-12 A for each volt it is wrong by, far under any tolerance, so the solve stopped with the node wherever the last
    /// step had put it. When that node also steers a device, the device's current is then simply wrong: a transistor read
    /// as off that conducts milliamperes. The size of the next step sees what the residual cannot.</para>
    ///
    /// <para>Plain steps settle an ordinary circuit in one. When they do not, <see cref="FollowInTime"/> takes over. Only a
    /// point that settles with its residual still passing replaces the one given; anything else leaves it as it was.</para>
    /// </summary>
    private (double[] X, int Steps) Settle(double[] solved, double frac)
    {
        double[] x = solved;
        int[]? perm = null;
        int worst = -1;
        double move = 0;
        for (int step = 0; step < MaxSettleSteps; step++)
        {
            if (!TryBuildResidualAndJacobian(x, frac, out var f, out var j)) break;
            if (step > 0 && L2(f) >= _settings.NonlinearAbsTol) break;
            if (NewtonStep(f, j, ref perm) is not { } dx) return (solved, step);   // singular: nothing more to learn
            if (IsSettled(x, dx)) return (x, step);
            worst = IndexOfLargest(dx);
            move = dx[worst];
            x = Advance(x, dx, 1.0);
        }
        var (followed, builds) = FollowInTime(solved, frac);
        if (followed is null && worst >= 0)
        {
            _unsettled = $"{(worst < _nodeCount ? $"node '{NodeName(worst)}'" : "a branch current")} still moves by {Math.Abs(move):G3} a step";
            _unsettledX = solved;
        }
        return (followed ?? solved, MaxSettleSteps + builds);
    }

    private static int IndexOfLargest(double[] dx)
    {
        int at = 0;
        for (int i = 1; i < dx.Length; i++) if (Math.Abs(dx[i]) > Math.Abs(dx[at])) at = i;
        return at;
    }

    private static bool IsSettled(double[] x, double[] dx)
    {
        for (int i = 0; i < dx.Length; i++)
            if (!(Math.Abs(dx[i]) <= SettledAbs + SettledRel * Math.Abs(x[i]))) return false;
        return true;
    }

    /// <summary>The Newton step of a residual and its Jacobian, or null where the matrix is singular.</summary>
    private double[]? NewtonStep(double[] f, List<(int, int, double)> j, ref int[]? perm)
    {
        try
        {
            var csc = AssembleCsc(j, _systemSize);
            perm ??= AMD.Generate(csc, ColumnOrdering.MinimumDegreeAtA);
            if (SparseLU.Create(csc, perm, 1.0) is not { } lu) return null;
            var rhs = new double[_systemSize];
            for (int i = 0; i < _systemSize; i++) rhs[i] = -f[i];
            var dx = new double[_systemSize];
            lu.Solve(rhs, dx);
            return Array.TrueForAll(dx, double.IsFinite) ? dx : null;
        }
        catch { return null; }
    }

    /// <summary>Residual-and-Jacobian builds <see cref="FollowInTime"/> may spend on one point.</summary>
    private const int MaxFollowBuilds = 400;

    /// <summary>
    /// The operating point a circuit drifts to from <paramref name="start"/>, or null when it is not reached.
    ///
    /// <para>Every node is given the same capacitance to ground and time is stepped forward, each step implicit and longer
    /// than the last, until the capacitance no longer matters. It is for the node Newton's method walks the wrong way on:
    /// one that turns a device off as it moves away from its answer, so that its residual falls while its error grows. In
    /// time such a node goes where its current pushes it.</para>
    /// </summary>
    private (double[]? X, int Builds) FollowInTime(double[] start, double frac)
    {
        const int MaxInner = 12;
        double[] held = start;
        double g = 1e-3;   // the capacitance over the time step, in siemens
        int builds = 0;
        int[]? perm = null;

        while (builds < MaxFollowBuilds)
        {
            double[]? next = null;
            int inner = 0;
            var y = held;
            for (; inner < MaxInner && builds < MaxFollowBuilds; inner++)
            {
                builds++;
                if (!TryBuildResidualAndJacobian(y, frac, out var f, out var j)) break;
                if (g > 0)
                    for (int i = 0; i < _nodeCount; i++)
                    {
                        f[i] += g * (y[i] - held[i]);
                        j.Add((i, i, g));
                    }
                if (NewtonStep(f, j, ref perm) is not { } dx) break;
                if (IsSettled(y, dx)) { next = y; break; }
                y = Advance(y, dx, 1.0);
            }

            if (next is null)
            {
                g = g > 0 ? g * 4 : 1e-15;
                if (g > 1e3) return (null, builds);
                continue;
            }
            held = next;
            if (g <= 0) return (L2OfResidual(held, frac) < _settings.NonlinearAbsTol ? held : null, builds);
            g = g < 1e-15 ? 0 : g * (inner <= 4 ? 0.1 : 0.5);
        }
        return (null, builds);
    }

    /// <summary>
    /// The operating point reached from <paramref name="start"/> by degrees, or null: what is unbalanced there is taken off the sources and given
    /// back a part at a time, with plain Newton steps, which cross a switch that steps held to a falling residual stop at.
    /// </summary>
    private (double[]? X, int Builds) GiveBack(double[] start)
    {
        if (SafeResidualVector(start, 1.0) is not { } off) return (null, 1);
        int[]? perm = null;
        int builds = 1;
        var x = start;
        for (double done = 0, step = 0.25; done < 1;)
        {
            double next = Math.Min(1, done + step);
            double[]? got = null;
            var y = x;
            for (int inner = 0; inner < 50; inner++)
            {
                builds++;
                if (!TryBuildResidualAndJacobian(y, 1.0, out var f, out var j)) break;
                for (int i = 0; i < _systemSize; i++) f[i] -= (1 - next) * off[i];
                if (NewtonStep(f, j, ref perm) is not { } dx) break;
                if (IsSettled(y, dx)) { got = y; break; }
                y = Advance(y, dx, 1.0);
            }
            if (got is not null) { x = got; done = next; step *= 2; }
            else if ((step /= 4) < 1e-6) return (null, builds);
        }
        return (x, builds);
    }

    private double L2OfResidual(double[] x, double frac)
        => SafeResidualVector(x, frac) is { } f ? L2(f) : double.PositiveInfinity;

    private (bool OK, int Iters, double[] X, List<IterationRecord> Trace)
        NewtonToResidual(double[] xStart, double frac)
    {
        double[] x        = (double[])xStart.Clone();
        int[]?   perm     = null;
        var      iterTrace = new List<IterationRecord>();
        double   absTol   = _settings.NonlinearAbsTol;
        double   relTol   = _settings.NonlinearRelTol;
        double   f0Norm   = 0.0;  // residual norm at iter 0 (for relative tolerance)

        double[]? xAccepted = null;   // last point the models evaluated
        double[]? lastStep  = null;   // the full Newton step taken from it
        double    lambda    = 1.0;    // fraction of that step currently being tried

        for (int iter = 0; iter < _settings.NonlinearMaxIter; iter++)
        {
            double[] f; List<(int, int, double)> j;

            // A REFUSED POINT IS NOT A FAILED SOLVE. A compiled model states the bias range it is
            // valid over by refusing outside it, and a full Newton step is perfectly capable of
            // stepping outside on the way to a solution that is well inside. Backing off along the
            // same direction and trying again is the ordinary answer; treating the first refusal as
            // the end of the solve throws away a converging run.
            while (!TryBuildResidualAndJacobian(x, frac, out f, out j))
            {
                // Nothing to back off from: the point we were handed is itself refused. That is a
                // starting point outside the model's range, not a step that overshot.
                if (xAccepted is null || lastStep is null)
                {
                    iterTrace.Add(new IterationRecord(iter, double.NaN, double.NaN));
                    return (false, iter + 1, x, iterTrace);
                }

                lambda *= 0.5;
                if (lambda < MinRefusalLambda)
                {
                    iterTrace.Add(new IterationRecord(iter, double.NaN, lambda));
                    return (false, iter + 1, xAccepted, iterTrace);
                }

                x = Advance(xAccepted, lastStep, lambda);
            }

            double fNorm = L2(f);

            if (iter == 0) f0Norm = fNorm;

            // Convergence check: absolute tolerance (always) + optional relative tolerance.
            bool absOk = fNorm < absTol;
            bool relOk = relTol > 0 && f0Norm > 0 && fNorm < relTol * f0Norm;
            if (absOk || relOk)
            {
                iterTrace.Add(new IterationRecord(iter, fNorm, 0.0));
                return (true, iter + 1, x, iterTrace);
            }

            var csc = AssembleCsc(j, _systemSize);
            perm ??= AMD.Generate(csc, ColumnOrdering.MinimumDegreeAtA);

            SparseLU? lu;
            try   { lu = SparseLU.Create(csc, perm, 1.0); }
            catch { lu = null; }
            if (lu is null && RegularizeInductors()) { lambda = 1.0; continue; }   // the same point again, its loop settled
            if (lu is null) { iterTrace.Add(new IterationRecord(iter, fNorm, double.NaN)); return (false, iter + 1, x, iterTrace); }

            var rhs = new double[_systemSize];
            for (int i = 0; i < _systemSize; i++) rhs[i] = -f[i];
            var dx = new double[_systemSize];
            lu.Solve(rhs, dx);

            double dxNorm = L2(dx);
            iterTrace.Add(new IterationRecord(iter, fNorm, dxNorm, 1.0));

            // This point evaluated, so it is what a refusal after the next step backs off toward.
            xAccepted = x;
            lastStep  = dx;
            lambda    = 1.0;

            x = Advance(xAccepted, dx, lambda);   // λ=1, full Newton step

            if (dxNorm < DefaultVTol)
                return (true, iter + 1, x, iterTrace);
        }
        iterTrace.Add(new IterationRecord(
            _settings.NonlinearMaxIter,
            SafeResidualVector(x, frac) is { } fLast ? L2(fLast) : double.NaN, 0));
        return (false, _settings.NonlinearMaxIter, x, iterTrace);
    }

    /// <summary>
    /// Puts <see cref="AnalysisSettings.InductanceRegR"/> in series with every inductor, once, when the matrix has no pivot: two ideal
    /// inductors side by side, or any closed loop of them, are a loop of shorts whose currents have no one answer. False when it
    /// has been done or there is nothing to do it to.
    /// </summary>
    private bool RegularizeInductors()
    {
        if (_inductorsRegularized || _inductorRows.Count == 0 || _settings.InductanceRegularization == RegularizationMode.Never) return false;
        _inductorsRegularized = true;
        if (!AnInductorClosesALoop()) return false;   // the pivot is missing for another reason, and the resistance would only move the answer
        foreach (int row in _inductorRows) _gAug[row, row] -= _settings.InductanceRegR;
        return true;
    }

    /// <summary>Whether an inductor joins two nodes that other inductors, sources and shorts already join.</summary>
    private bool AnInductorClosesALoop()
    {
        var parent = Enumerable.Range(0, _nodeCount + 1).ToArray();   // the last is ground
        int Root(int n) { while (parent[n] != n) n = parent[n] = parent[parent[n]]; return n; }
        // the two nodes a branch's equation holds a voltage between; null where the equation says anything else
        (int A, int B)? Ends(int row)
        {
            int a = _nodeCount, b = _nodeCount, found = 0;
            for (int c = 0; c < _systemSize; c++)
            {
                if (_gAug[row, c] == 0) continue;
                if (c >= _nodeCount || ++found > 2) return null;
                if (found == 1) a = c; else b = c;
            }
            return found == 0 ? null : (a, b);
        }
        var inductors = _inductorRows.ToHashSet();
        foreach (int row in Enumerable.Range(_nodeCount, _systemSize - _nodeCount).OrderBy(inductors.Contains))
        {
            if (Ends(row) is not var (a, b)) continue;
            (a, b) = (Root(a), Root(b));
            if (a == b && inductors.Contains(row)) return true;
            parent[a] = b;
        }
        return false;
    }

    /// <summary>
    /// Smallest fraction of a Newton step worth retrying after a model refuses the result. Below
    /// this the direction itself is not usable, and halving further only spends worker round trips
    /// to arrive at the same answer.
    /// </summary>
    private const double MinRefusalLambda = 1.0 / 1024.0;

    /// <summary>
    /// Absolute zero, in the units a thermal node carries. The model's own convention is one unit
    /// per degree C referenced to its sink, so this is where the temperature stops being a
    /// temperature. Held a hair above it because a model evaluated exactly at −273.15 has zero
    /// absolute temperature to divide by.
    /// </summary>
    private const double AbsoluteZeroFloor = -273.0;

    /// <summary>
    /// One Newton step, scaled by <paramref name="lambda"/>, with thermal nodes kept physical.
    ///
    /// <para><b>The clamp is not a convergence trick.</b> A negative absolute temperature is not a
    /// bad guess, it is not a quantity — no model can evaluate one, and a step that produces one has
    /// left the domain rather than overshot within it. Stopping it at the floor keeps the iterate
    /// somewhere a model can answer, which is what lets the refusal backoff above work on the steps
    /// that genuinely have overshot instead of being spent on this.</para>
    ///
    /// <para>Applies to thermal rows only. A voltage has no such floor, and clamping one would be
    /// exactly the sort of quiet interference that makes a wrong answer look converged.</para>
    /// </summary>
    private double[] Advance(double[] from, double[] step, double lambda)
    {
        var next = new double[_systemSize];
        for (int i = 0; i < _systemSize; i++) next[i] = from[i] + lambda * step[i];

        foreach (int row in _thermalNodes.Keys)
            if (next[row] < AbsoluteZeroFloor) next[row] = AbsoluteZeroFloor;

        return next;
    }

    /// <summary>
    /// Builds the residual and Jacobian, reporting a model's refusal as false rather than as an
    /// exception — at this point it is an ordinary, expected outcome of trying a bias, and the
    /// caller's business is to try a smaller step, not to abandon the solve.
    /// </summary>
    /// <summary>
    /// The residual at <paramref name="x"/>, or null when a model refuses that point. Used wherever
    /// a residual is wanted for REPORTING rather than for stepping — a refusal there is not an error
    /// to raise, it is the reason the number cannot be given.
    /// </summary>
    private double[]? SafeResidualVector(double[] x, double sourceFrac)
    {
        try   { return ResidualVector(x, sourceFrac); }
        catch (ExternalDeviceException) { return null; }
    }

    private bool TryBuildResidualAndJacobian(
        double[] x, double sourceFrac,
        out double[] f, out List<(int R, int C, double V)> j)
    {
        // A Newton step that overflowed is a trial point no device can be asked about: refuse it, so a smaller step is
        // tried, rather than evaluating a model at an infinite voltage (review 7: a composed model threw at vgs = -inf
        // and took the whole validation report down with it).
        if (!Array.TrueForAll(x, double.IsFinite))
        {
            _lastRefusal = "a Newton step left the finite range";
            f = []; j = [];
            return false;
        }
        try
        {
            (f, j) = BuildResidualAndJacobian(x, sourceFrac);
            return true;
        }
        catch (DeviceWorkerExitedException)
        {
            // Not a refusal: the worker is gone, every smaller step would fail the same way against a dead pipe, and the
            // run — not this solve — restarts it (MC-30 R-mc30-6).
            throw;
        }
        catch (ExternalDeviceException ex)
        {
            _lastRefusal = ex.Message;
            f = []; j = [];
            return false;
        }
        catch (CircuitRF.Core.Devices.Composed.ComposedEvaluationException ex)
        {
            // A composed model's NaN at a trial point is the same refusal an external device gives.
            _lastRefusal = ex.Message;
            f = []; j = [];
            return false;
        }
    }

    private (double[] F, List<(int R, int C, double V)> J)
        BuildResidualAndJacobian(double[] x, double sourceFrac)
    {
        int sz = _systemSize;
        double[] f = new double[sz];
        var j = new List<(int, int, double)>(sz * 5);

        // ── 1. Linear part ────────────────────────────────────────────────────
        double gmin = _settings.ConductanceRegularization == RegularizationMode.Never
            ? 0.0 : DefaultGmin;

        for (int i = 0; i < sz; i++)
        {
            double fi = -_bSource[i] * sourceFrac;
            for (int k = 0; k < sz; k++)
            {
                double g = _gAug[i, k];
                // Add gmin to voltage-node diagonals.
                if (i == k && i < _nodeCount) g += gmin;
                if (g == 0.0) continue;
                fi += g * x[k];
                j.Add((i, k, g));
            }
            f[i] = fi;
        }

        // ── 2. Nonlinear devices ──────────────────────────────────────────────
        foreach (var ec in _nl.Components)
        {
            if (ec.Model.Kind != ModelKind.Nonlinear) continue;

            int   portCount = ec.Model.PortCount;
            var   portV     = new double[portCount];

            // Port voltage: v[p] = V(nodes[2p]) − V(nodes[2p+1])
            for (int p = 0; p < portCount; p++)
            {
                int np = ec.Nodes.Length > 2 * p     ? ec.Nodes[2 * p]     : 0;
                int nm = ec.Nodes.Length > 2 * p + 1 ? ec.Nodes[2 * p + 1] : 0;
                portV[p] = NodeV(x, np) - NodeV(x, nm);
            }

            // Build control-current vector for SDD devices with C[n] references.
            SddModel? sddModel = ec.Model as SddModel;
            ControlCurrents ctrl = ControlCurrents.Empty;
            if (sddModel is not null && sddModel.ControlRefs.Length > 0)
            {
                var cVals = new double[sddModel.ControlRefs.Length];
                for (int ci = 0; ci < cVals.Length; ci++)
                    cVals[ci] = x[sddModel.ControlBranchIndices[ci]];
                ctrl = new ControlCurrents(cVals);
            }

            var res = ec.Evaluate(new PortVoltages(portV), ctrl);

            for (int p = 0; p < portCount; p++)
            {
                int np = ec.Nodes.Length > 2 * p     ? ec.Nodes[2 * p]     : 0;
                int nm = ec.Nodes.Length > 2 * p + 1 ? ec.Nodes[2 * p + 1] : 0;
                double ip = res.I[p];

                // Port current flows into device at np, out at nm.
                if (np > 0) f[np - 1] += ip;
                if (nm > 0) f[nm - 1] -= ip;

                for (int q = 0; q < portCount; q++)
                {
                    int qp = ec.Nodes.Length > 2 * q     ? ec.Nodes[2 * q]     : 0;
                    int qm = ec.Nodes.Length > 2 * q + 1 ? ec.Nodes[2 * q + 1] : 0;
                    double dgpq = res.Dg[p, q];
                    if (dgpq == 0.0) continue;

                    StampDg(j, np, nm, qp, qm, dgpq);
                }
            }

            // Stamp DControl: ∂I[p]/∂_cn → referenced branch column (exact DC Jacobian entry).
            if (res.DControl is not null && sddModel is not null)
            {
                for (int p = 0; p < portCount; p++)
                {
                    int np = ec.Nodes.Length > 2 * p     ? ec.Nodes[2 * p]     : 0;
                    int nm = ec.Nodes.Length > 2 * p + 1 ? ec.Nodes[2 * p + 1] : 0;

                    for (int ci = 0; ci < sddModel.ControlRefs.Length; ci++)
                    {
                        double dc = res.DControl[p, ci];
                        if (dc == 0.0) continue;
                        int col = sddModel.ControlBranchIndices[ci]; // 0-based branch index
                        if (np > 0) j.Add((np - 1, col, +dc));
                        if (nm > 0) j.Add((nm - 1, col, -dc));
                    }
                }
            }

            // ── the BRANCH rows ───────────────────────────────────────────────
            //
            // The device states V(p+) − V(p−) = g(v, i) at the port it constrains. The left-hand
            // side is already in _gAug (stamped as a constant during the linear pass), so what is
            // left is to subtract the right-hand side from that row's residual and put its
            // derivatives into the row. The signs follow from moving g to the left: ∂/∂x of
            // (V(p+) − V(p−) − g) is the constant ±1 already stamped, minus ∂g/∂x.
            if (res.BranchResidual is { } branch)
            {
                var rows = ec.Model.BranchIndices;
                for (int k = 0; k < branch.Length && k < rows.Count; k++)
                {
                    int br = rows[k];
                    if (br < 0) continue;
                    f[br] -= branch[k];

                    if (res.DBranchV is { } dv)
                    {
                        for (int q = 0; q < portCount; q++)
                        {
                            double d = dv[k, q];
                            if (d == 0.0) continue;
                            int qp = ec.Nodes.Length > 2 * q     ? ec.Nodes[2 * q]     : 0;
                            int qm = ec.Nodes.Length > 2 * q + 1 ? ec.Nodes[2 * q + 1] : 0;
                            if (qp > 0) j.Add((br, qp - 1, -d));
                            if (qm > 0) j.Add((br, qm - 1, +d));
                        }
                    }

                    // ∂g/∂i_n — the entry a source whose expression reads ANOTHER source's branch
                    // current needs. Not an edge case: the first real device that works leans on it
                    // twice, and without it Newton is quasi-Newton at best on those circuits.
                    if (res.DBranchC is { } dcb && sddModel is not null)
                    {
                        for (int ci = 0; ci < sddModel.ControlRefs.Length; ci++)
                        {
                            double d = dcb[k, ci];
                            if (d == 0.0) continue;
                            int col = sddModel.ControlBranchIndices[ci];
                            if (col < 0) continue;
                            j.Add((br, col, -d));
                        }
                    }
                }
            }

            // w≥2 bucket contributions at DC (ω=0).
            // Weight(w,0) for most physical H[w] is zero (e.g. jω→0), but we ask rather than assume.
            foreach (var term in res.Terms)
            {
                double hwReal = ec.Model.Weight(term.W, 0.0).Real;
                if (hwReal == 0.0) continue;

                for (int p = 0; p < portCount; p++)
                {
                    int np = ec.Nodes.Length > 2 * p     ? ec.Nodes[2 * p]     : 0;
                    int nm = ec.Nodes.Length > 2 * p + 1 ? ec.Nodes[2 * p + 1] : 0;
                    double ip = hwReal * term.Value[p];
                    if (np > 0) f[np - 1] += ip;
                    if (nm > 0) f[nm - 1] -= ip;

                    for (int q = 0; q < portCount; q++)
                    {
                        int qp = ec.Nodes.Length > 2 * q     ? ec.Nodes[2 * q]     : 0;
                        int qm = ec.Nodes.Length > 2 * q + 1 ? ec.Nodes[2 * q + 1] : 0;
                        double dg = hwReal * term.Jac[p, q];
                        if (dg == 0.0) continue;
                        StampDg(j, np, nm, qp, qm, dg);
                    }

                    // ∂I[p,w]/∂_cn: a weighted term reading a control current (brief PCH-12). Its value was in the
                    // residual and its derivative was not, so a bias loop on a filtered weight (H[2] a low-pass, 1 at DC)
                    // was solved by a Newton blind to the loop's own gain and did not converge.
                    if (term.JacCtrl is not null && sddModel is not null)
                        for (int ci = 0; ci < sddModel.ControlRefs.Length; ci++)
                        {
                            double dc = hwReal * term.JacCtrl[p, ci];
                            if (dc == 0.0) continue;
                            int col = sddModel.ControlBranchIndices[ci];
                            if (col < 0) continue;
                            if (np > 0) j.Add((np - 1, col, +dc));
                            if (nm > 0) j.Add((nm - 1, col, -dc));
                        }
                }
            }
        }

        _evaluations++;
        return (f, j);
    }

    // Stamp dg[p,q] into Jacobian: ∂(KCL at np,nm) / ∂(V_qp - V_qm)
    private static void StampDg(List<(int, int, double)> j,
        int np, int nm, int qp, int qm, double dgpq)
    {
        if (np > 0 && qp > 0) j.Add((np - 1, qp - 1, +dgpq));
        if (np > 0 && qm > 0) j.Add((np - 1, qm - 1, -dgpq));
        if (nm > 0 && qp > 0) j.Add((nm - 1, qp - 1, -dgpq));
        if (nm > 0 && qm > 0) j.Add((nm - 1, qm - 1, +dgpq));
    }

    // Extract voltage for a circuit node from the state vector.
    // node is the 1-based circuit node; 0 = ground = 0.0.
    private static double NodeV(double[] x, int node)
        => node > 0 ? x[node - 1] : 0.0;

    private double ResidualNorm(double[] x, double frac)
    {
        var (f, _) = BuildResidualAndJacobian(x, frac);
        return L2(f);
    }

    /// <summary>The residual vector itself, for reporting WHICH unknowns did not settle.</summary>
    private double[] ResidualVector(double[] x, double frac)
    {
        var (f, _) = BuildResidualAndJacobian(x, frac);
        return f;
    }

    private static CompressedColumnStorage<double> AssembleCsc(
        List<(int R, int C, double V)> triples, int n)
    {
        var tri = new CoordinateStorage<double>(n, n, triples.Count);
        foreach (var (r, c, v) in triples) tri.At(r, c, v);
        return SparseMatrix.OfIndexed(tri);
    }

    /// <summary>
    /// Whether the residual <paramref name="f"/> at <paramref name="x"/> is converged: its norm under
    /// <c>NonlinearAbsTol</c>, or else every row at the rounding floor of the terms it sums.
    ///
    /// <para><b>Why the norm alone is not enough.</b> A microstrip junction is one node at DC and
    /// stamps it as a 1e9 S conductance (a tee, cross, bend, step, plan). With 2.8 A through it, its
    /// rows sum terms near 3e10 A, and the nearest representable answer leaves about 1e-6 A in them: a
    /// linear 28 V bias tee into a 10 Ω port stopped every Newton step at 1e-15 V and was still
    /// reported as not converged, residual 1.08e-6. A row is accepted when what is left is within
    /// <see cref="RoundoffRows"/> roundings of the largest of its terms, which no solve in double
    /// precision can improve on.</para>
    /// </summary>
    private bool ResidualConverged(double[] x, double[] f)
    {
        if (L2(f) < _settings.NonlinearAbsTol) return true;
        if (!TryBuildResidualAndJacobian(x, 1.0, out _, out var j)) return false;
        var scale = new double[f.Length];
        foreach (var (row, col, v) in j)
            if (row < scale.Length && col < x.Length) scale[row] = Math.Max(scale[row], Math.Abs(v * x[col]));
        double rowTol = _settings.NonlinearAbsTol / Math.Sqrt(f.Length);
        for (int i = 0; i < f.Length; i++)
            if (Math.Abs(f[i]) > rowTol + RoundoffRows * DoubleEpsilon * scale[i]) return false;
        return true;
    }

    /// <summary>How many roundings of a row's largest term its residual may keep and still be converged.</summary>
    private const double RoundoffRows = 64.0;
    private const double DoubleEpsilon = 2.220446049250313e-16;

    private static double L2(double[] v)
    {
        double s = 0;
        foreach (var x in v) s += x * x;
        return Math.Sqrt(s);
    }
}

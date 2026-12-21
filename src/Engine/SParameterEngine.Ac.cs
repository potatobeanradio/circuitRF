using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using RfCore.Data;

namespace CircuitRF.Engine;

/// <summary>
/// brief VCK-4 — the native AC analysis (<c>docs/design/vacask-and-snp2le.md</c> §3): the small-signal response of the circuit to its
/// sources' <c>AcMag</c>/<c>AcPhase</c>, about the DC operating point.
///
/// <para><b>It is the S-parameter engine's linear solve with the sources' AC values as the excitation instead of the ports.</b> It
/// shares that engine's assembly — <c>StampAll</c> with every nonlinear device linearised at the operating point, every port a
/// termination (its <c>1/Z0</c>), the same regularisation retry — and differs in one thing: the right-hand side. Every independent
/// source is stamped through <see cref="AcSourceMna"/>, which swallows what the source would have said about itself (its DC value, a
/// tone, a waveform at t = 0) and states <c>AcMag·e^(jAcPhase)</c> instead, so a source with no stimulus is off (a short for a voltage
/// source, an open for a current source) whatever else it plays in another analysis.</para>
/// </summary>
public static partial class SParameterEngine
{
    /// <summary>The independent sources an AC run excites: one branch (voltage) or two node injections (current).</summary>
    private static bool IsAcSource(ComponentModel m) => m is VdcModel or IdcModel or WaveformSourceModel or ToneSourceModelBase;

    private static void StampAcSource(MnaSystem mna, ElaboratedComponent ec, double omega)
    {
        var w = new AcSourceMna(mna);
        ec.Stamp(w, omega);
        if (ec.AcStimulus is not { } ac || ac == Complex.Zero) return;
        if (ec.ComponentType.StartsWith("I", StringComparison.OrdinalIgnoreCase))
        {
            // a current source injects into its first node and out of its second (Fixed conventions)
            mna.AddCurrentInjection(ec.Nodes[0], ac);
            mna.AddCurrentInjection(ec.Nodes[1], -ac);
        }
        else
        {
            if (w.Branch < 0) throw new InvalidOperationException(AcDiagnostics.NoBranch("AC", ec.InstancePath).Render());
            mna.AddSourceValue(w.Branch, ac);
        }
    }

    /// <summary>The context a source stamps into during an AC run: structure passes through, its own excitation is dropped, and the
    /// first branch it allocates is remembered so the engine can state the AC value on it.</summary>
    private sealed class AcSourceMna(MnaSystem inner) : IMnaContext
    {
        public int Branch { get; private set; } = -1;
        public int AddBranch() { int b = inner.AddBranch(); if (Branch < 0) Branch = b; return b; }
        public void AddAdmittance(int a, int b, Complex y) => inner.AddAdmittance(a, b, y);
        public void AddBlockAdmittance(int r, int c, Complex y) => inner.AddBlockAdmittance(r, c, y);
        public void AddBranchCurrent(int br, int from, int to) => inner.AddBranchCurrent(br, from, to);
        public void AddConstraint(int br, int node, Complex coeff) => inner.AddConstraint(br, node, coeff);
        public void AddNodeBranchCoupling(int node, int br, Complex coeff) => inner.AddNodeBranchCoupling(node, br, coeff);
        public void AddBranchConstraint(int br, int other, Complex coeff) => inner.AddBranchConstraint(br, other, coeff);
        public void AddCurrentInjection(int node, Complex j) { /* the source's own value is not an AC stimulus */ }
        public void AddSourceValue(int branch, Complex value) { /* likewise */ }
    }

    /// <summary>Whether any independent source of <paramref name="netlist"/> states a non-zero <c>AcMag</c>.</summary>
    public static bool HasAcStimulus(ElaboratedNetlist netlist)
        => netlist.Components.Any(c => IsAcSource(c.Model) && c.AcStimulus is { } a && a != Complex.Zero);

    /// <summary>
    /// The AC run: <c>V[freq, node]</c> and <c>I[freq, branch]</c> (complex; every labelled net — every net when none is labelled — and
    /// every IProbe, as a transient records them) and <c>OP.V[node]</c> (the operating point the devices were linearised at).
    /// Refused, naming <c>AcMag</c>, when no source states one.
    /// </summary>
    public static DataSet RunAc(ElaboratedNetlist netlist, double[] freqsHz, string analysisName = "AC",
                                AnalysisSettings? settings = null, RunControl? control = null)
    {
        settings ??= AnalysisSettings.Default;
        string who = $"AC '{analysisName}'";
        if (freqsHz.Length == 0) throw new InvalidOperationException(AcDiagnostics.NoPoints(who).Render());
        if (freqsHz.Any(f => !(f > 0) || double.IsInfinity(f)))
            throw new InvalidOperationException(AcDiagnostics.BadFrequency(who, freqsHz.Min()).Render());
        if (!HasAcStimulus(netlist))
            throw new InvalidOperationException(AcDiagnostics.NoStimulus(who).Render());

        int nonGround = netlist.Nodes.Count - 1;
        var (ports, branchLabels) = CollectPortsAndBranchLabels(netlist, nonGround, freqsHz);
        foreach (var port in ports)
            if (port.Z0 == Complex.Zero)
                throw new InvalidOperationException(AcDiagnostics.PortZ0(who, port.PortNum).Render());
        int N = ports.Count;

        // ── The operating point, once: every nonlinear device is linearised there; OP.V is it ─────────────────────────────
        NonlinearDcEngine.DcResult dc;
        try { dc = NonlinearDcEngine.Run(netlist, settings); }
        catch (NonlinearDcNotConvergedException ex)
        {
            throw new InvalidOperationException(AcDiagnostics.OperatingPoint(who, ex.Message).Render());
        }
        if (!dc.Converged)
            throw new InvalidOperationException(AcDiagnostics.OperatingPoint(who, $"residual {dc.FinalResidual:G3} after {dc.Iterations} iterations").Render());
        double[] dcV = dc.NodeVoltages;
        bool hasNonlinear = netlist.Components.Any(c => c.Model.Kind == ModelKind.Nonlinear);
        if (hasNonlinear) BiasFreeze.Apply(netlist, dcV);
        // the SDD control branches are resolved against THIS assembly, as the S-parameter run does
        ResolveSParamControlBranches(netlist, freqsHz, wavePath: true, ports, N, hasNonlinear ? dcV : null, settings);
        double[]? bias = hasNonlinear ? dcV : null;

        // ── The sweep ────────────────────────────────────────────────────────────────────────────────────────────────────
        var mna = new MnaSystem(nonGround);
        Func<int, string> nodeNamer = i => i + 1 < netlist.Nodes.Count ? netlist.Nodes.NameOf(i + 1) : $"node#{i + 1}";
        Func<int, string> branchNamer = i => branchLabels.TryGetValue(i, out var l) ? l : $"branch#{i - nonGround}";
        bool canRetry = settings.ConductanceRegularization == RegularizationMode.IfNecessary
                        || settings.InductanceRegularization == RegularizationMode.IfNecessary;

        var recorded = Transient.TransientEngine.RecordedNodes(netlist);
        int nn = recorded.Length;
        var vOut = new Complex[freqsHz.Length * nn];
        Complex[]? iOut = null;
        string[] probeNames = [];
        int[] probeRows = [];
        int np = 0;
        var x = Array.Empty<Complex>();

        for (int fi = 0; fi < freqsHz.Length; fi++)
        {
            control?.Tick();
            double omega = 2.0 * Math.PI * freqsHz[fi];

            void Assemble(bool regularise)
            {
                StampAll(mna, netlist, omega, skipPorts: true, dcNodeVoltages: bias, ac: true);
                StampPortConductances(mna, ports, N);
                ApplyRegularization(mna, netlist, nonGround, settings, applyIfNecessary: regularise);
            }

            Assemble(false);
            CSparse.Complex.Factorization.SparseLU lu;
            try { lu = mna.Factorize(nodeNamer: nodeNamer, branchNamer: branchNamer); }
            catch (SingularMatrixException ex) when (canRetry)
            {
                netlist.AddWarningOnce("ac-regularization",
                    $"{who}: the matrix was singular, so a small conductance (gmin) was added to every node. Likely floating node(s):\n{ex.Message}");
                Assemble(true);
                lu = mna.Factorize(nodeNamer: nodeNamer, branchNamer: branchNamer);
            }

            // The IProbe branches are known once a stamp has run (the first), not before; they do not move with frequency
            if (iOut is null)
            {
                var (names, rows, _) = Envelope.EnvelopeEngine.IProbesOf(netlist);
                probeNames = names; np = names.Length;
                probeRows = [.. rows];
                iOut = new Complex[freqsHz.Length * np];
            }

            var b = mna.BuildRhs();
            if (x.Length != mna.Size) x = new Complex[mna.Size];
            lu.Solve(b, x);

            for (int k = 0; k < nn; k++) vOut[fi * nn + k] = x[recorded[k].row];
            for (int k = 0; k < np; k++) iOut![fi * np + k] = x[probeRows[k]];
        }

        double[] opV = new double[nn];
        for (int k = 0; k < nn; k++) opV[k] = recorded[k].row < dcV.Length ? dcV[recorded[k].row] : 0.0;
        return PackAc(netlist, freqsHz, [.. recorded.Select(r => r.name)], vOut, probeNames, iOut, opV);
    }

    /// <summary>
    /// The AC cubes, from whoever solved them (the native run above, ngspice, VACASK): <c>V[freq, node]</c>, <c>I[freq, branch]</c>
    /// (complex, a transient's records with a frequency axis where its time axis is) and <c>OP.V[node]</c>. One packer, so a plot, a
    /// measurement or an overlay of one solver on another reads them identically.
    /// </summary>
    internal static DataSet PackAc(ElaboratedNetlist netlist, double[] freqsHz, string[] nodeNames, Complex[] v,
                                   string[] probeNames, Complex[]? i, double[]? opV)
    {
        var ds = new DataSet();
        int nn = nodeNames.Length, np = probeNames.Length;
        var freq = new Axis("freq", (double[])freqsHz.Clone(), "Hz");
        double[] Idx(int n) { var a = new double[n]; for (int k = 0; k < n; k++) a[k] = k; return a; }
        if (nn > 0)
        {
            var nodeAxis = new Axis("node", Idx(nn), "V", nodeNames);
            ds.Add("V", new DataCube([freq, nodeAxis], v));
            if (opV is not null) ds.Add("OP.V", new DataCube([nodeAxis], opV));
        }
        if (np > 0)
        {
            ds.Add("I", new DataCube([freq, new Axis("branch", Idx(np), "A", probeNames)], i!));
            ds.Add("__ProbeBranches", new DataCube([new Axis("probe", Idx(np), "", probeNames)], new double[np]));
        }
        var labeled = nodeNames.Where(nm => netlist.Nodes.LabeledNames.Contains(nm)).Distinct().ToArray();
        if (labeled.Length > 0)
            ds.Add("__LabeledNodes", new DataCube([new Axis("label", Idx(labeled.Length), "", labeled)], new double[labeled.Length]));
        return ds;
    }
}

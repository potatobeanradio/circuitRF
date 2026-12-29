using System.Numerics;
using CircuitRF.Core;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Elaboration;
using System.Text;
using CSparse.Complex.Factorization;
using CSparse.Storage;

namespace CircuitRF.Engine.HarmonicBalance;

/// <summary>
/// Extracts the linear-partition interface data at each harmonic (linear-engine §10, §2.1).
///
/// At harmonic k (frequency kω₀), this engine provides two things:
///   Y_{N×N}(kω₀) — admittance seen by nonlinear devices at the interface nodes.
///   I_src         — Norton source excitation: I_src = -Y_{N×N} · V_oc
///                   where V_oc = open-circuit voltage (sources active, no NL load).
///
/// The HB error function is then:
///   F(V) = Y_{N×N}·V + I_src + I_nl(V) = 0
///   which is Y_{N×N}·(V − V_oc) + I_nl(V) = 0  (Newton balance condition).
///
/// Extraction method (per linear-engine §9/§10):
///   1. Zero sources → factor → N unit-current solves → Z_{N×N} → invert → Y_{N×N}.
///   2. Active sources → single solve → V_oc at interface → I_src = −Y_{N×N}·V_oc.
/// </summary>
public sealed class HbLinearExtractor
{
    private readonly ElaboratedNetlist _netlist;
    private readonly AnalysisSettings  _settings;
    private readonly int[]             _interfaceNodes;  // non-ground circuit nodes at interface
    private readonly int               _nonGroundCount;
    private readonly int               _N;               // number of interface ports

    private readonly Func<int, string> _nodeNamer;
    private readonly Func<int, string> _branchNamer;

    /// <summary>
    /// One cached factorization of the linear partition at one frequency, together with the exact
    /// matrix it was built from.
    ///
    /// <para><c>G</c> is not merely an export convenience (though the exporter still reads it):
    /// it is the VALIDITY CERTIFICATE for <c>Lu</c>. Every path that wants the factorization
    /// re-stamps the matrix first — it has to, because the right-hand side changes with the drive —
    /// and then asks <see cref="MnaSystem.MatchesCsc"/> whether what it just stamped is what was
    /// factored. Bit-identical means the LU is still the LU of this matrix; anything else means a
    /// value in the linear partition moved and the entry is replaced. See §"Cache lifetime".</para>
    ///
    /// <para><c>YNN</c> is null when the entry was created by a path that never needed the
    /// interface admittance (the back-solver, the control-sensitivity row); it is filled in on
    /// demand from the SAME <c>Lu</c>, without refactorizing.</para>
    /// </summary>
    private sealed class LuEntry
    {
        public required SparseLU Lu;
        public required int      Size;
        public required CompressedColumnStorage<Complex> G;
        public Complex[,]? YNN;
    }

    // ── Cache lifetime (HB-P2) ────────────────────────────────────────────────
    //
    // An extractor now OUTLIVES a single solve: HbEngine keeps one per (netlist, settings) and
    // every Run / RunSinglePoint takes it, so a loadpull's hundreds of Pin steps against one
    // topology factor each harmonic ONCE instead of once per solve.
    //
    // What can go stale is a value in the linear partition — a loadpull tuner's per-grid-point
    // impedance override, a re-configured termination. That is detected, not declared: each entry
    // stores the matrix it was factored from and every use compares it, bit for bit, against the
    // matrix just stamped. The comparison is O(nnz) int/complex compares against a stamp the caller
    // was going to pay for anyway, and it needs no cooperation from any caller — which is the point,
    // since an "invalidate after you mutate" protocol is silently wrong the first time someone
    // forgets. InvalidateLinear() exists for callers that KNOW (and for tests); correctness does
    // not depend on it being called.
    //
    // Keyed by omega = k·ω₀. The DC entry here is the UNREGULARIZED one — it is what
    // SolveFullNetwork and ControlSensitivityRow have always used at ω = 0. ExtractDC's
    // inductance-regularized factorization, when one is needed, lives in _dcRegEntry instead, so
    // engaging regularization does not change the back-solve's matrix (it never did).
    private readonly Dictionary<double, LuEntry> _luCache = new();

    // ExtractDC's factorization when inductance regularization is applied — a DIFFERENT matrix
    // from _luCache[0], and deliberately kept apart from it.
    private LuEntry? _dcRegEntry;

    // Sticky once IfNecessary mode has engaged: the DC interface was voltage-pinned, so every later
    // ExtractDC stamps with regularization from the start rather than re-discovering it.
    private bool _dcIndRegEngaged;
    private bool _dcInductorLoop;
    // brief PCH-12: sticky once Z_NN(0) stayed rank-deficient after regularization; every later ExtractDC takes Y_NN(0) and
    // I_src(0) from ForcedDc rather than by inverting Z_NN(0).
    private bool _dcForcedEngaged;

    // One MnaSystem per (omega, regularized?), reused across solves so MnaSystem's own sparsity
    // pattern and AMD ordering (SP-P2) survive — a repeat stamp then writes straight into the CSC
    // value array with no rebuild, no hashing, and no AMD. A fresh instance per stamp, which is what
    // this used to do, threw all of that away every call.
    private readonly Dictionary<double, MnaSystem> _mnaCache = new();
    private MnaSystem? _mnaDcReg;

    /// <summary>
    /// How many times a harmonic's MNA has actually been LU-factorized by this extractor. Test-facing:
    /// the structural property HB-P2 is about is "one factorization per harmonic per topology, not per
    /// solve", and that is a count, not a time. A tuner override at one harmonic should add exactly one.
    /// </summary>
    public int Factorizations => _factorizations;
    private int _factorizations;

    // Branch-name map built lazily after the first BuildMna() call.
    // index b (0-based branch offset) → human-readable name for export.
    private string[]? _branchNames;
    private int       _cachedMnaSize = -1;

    /// <param name="extraInterfaceNodes">
    /// Circuit nodes to add to the interface set beyond the nonlinear-facing ones, so the extracted
    /// N-port also has ports where they sit.
    ///
    /// <para><b>Why this exists.</b> harmonicaRF extracts the linear partition ONCE per harmonic with
    /// its termination ports left OPEN, then closes them algebraically when a marker moves
    /// (harmonicarf.md §6.2) — which needs the termination planes to be ports of the extracted
    /// network, not just internal nodes. Null, the default, is the shipped behaviour exactly: the
    /// interface is the nonlinear-facing nodes and nothing else. A node already in that set is
    /// ignored rather than duplicated, so a termination that lands directly on a device terminal
    /// (no embedding at all) needs no special case here or in the caller.</para>
    /// </param>
    public HbLinearExtractor(ElaboratedNetlist netlist, AnalysisSettings settings,
                             IEnumerable<int>? extraInterfaceNodes = null)
    {
        _netlist = netlist;
        _settings = settings;

        _interfaceNodes = netlist.NonlinearNodes
            .Concat(extraInterfaceNodes ?? [])
            .Where(n => n > 0)
            .Distinct()
            .OrderBy(n => n)
            .ToArray();
        _N = _interfaceNodes.Length;
        _nonGroundCount = netlist.Nodes.Count - 1;

        var nodeTouchers = new Dictionary<int, List<string>>();
        foreach (var ec in netlist.Components)
            foreach (var n in ec.Nodes)
            {
                if (n == 0) continue;
                if (!nodeTouchers.TryGetValue(n, out var lst))
                    nodeTouchers[n] = lst = [];
                lst.Add($"{ec.ComponentType}:{ec.InstancePath}");
            }

        _nodeNamer = matIdx =>
        {
            int node = matIdx + 1;
            string nm = node < netlist.Nodes.Count ? netlist.Nodes.NameOf(node) : $"node#{node}";
            if (nodeTouchers.TryGetValue(node, out var t) && t.Count > 0)
                nm += $" (touched by: {string.Join(", ", t.Take(4))})";
            return nm;
        };

        _branchNamer = idx => $"branch#{idx - _nonGroundCount}";
    }

    public int   InterfaceCount       => _N;
    public int[] InterfaceNodes       => _interfaceNodes;
    public int   InterfaceNode(int p) => _interfaceNodes[p];
    /// <summary>Number of non-ground circuit nodes (solution x[0..NonGroundCount-1] = node voltages).</summary>
    public int   NonGroundCount       => _nonGroundCount;

    /// <summary>
    /// Returns Y_{N×N}(0) and I_src(0) for the DC (k=0) harmonic using the REAL
    /// DC admittance of the linear partition (Maas 3.10–3.14, ω=0 case).
    ///
    /// Follows the same two-step Z-column / active-source extraction as Extract(omega),
    /// evaluated at ω=0 (inductor→short, capacitor→open, gmin to ground).
    ///
    /// Voltage-pinned singularity handling (linear-engine §4.3.1):
    ///   An ideal-choke (L, no R=) through an ideal voltage source → Z(0)=0 at the
    ///   interface node. Behaviour by <see cref="AnalysisSettings.InductanceRegularization"/>:
    ///   - Always:      apply series R=InductanceRegR to all inductors from the start.
    ///   - IfNecessary: try without first; if singular, apply + warn + retry.
    ///   - Never:       throw SingularMatrixException with the diagnostic.
    /// This is the inductive dual of the gmin (ConductanceRegularization) pattern.
    /// </summary>
    public (Complex[,] YNN, Complex[] ISrc) ExtractDC()
    {
        bool reg = _settings.InductanceRegularization == RegularizationMode.Always || _dcIndRegEngaged;

        // ONE stamp serves both halves. The matrix is the same whether the independent sources are
        // zeroed or not — ZeroDriveMna suppresses only AddSourceValue/AddCurrentInjection, which
        // land in the right-hand side — so the Z-column pass and the V_oc pass have always been
        // factorizations of the same matrix, built twice.
        var mna = StampDc(reg);
        var entry = EnsureDcFactorization(mna, reg);

        if (entry.YNN is null)
        {
            var (zNN, singularIdxs) = ZColumns(entry.Lu, entry.Size);
            // An ideal inductor BETWEEN two interface nodes (a choke from a nonlinear bias source to a device's gate) makes
            // them one node at DC: Z_NN(0) is rank-deficient though no diagonal is zero, and inverting it decoupled the two
            // (a bias controller's node at -4 V, the gate it fed through 100 nH at 0 V). The inductors' series R cures it as
            // it cures a pinned node.
            if (singularIdxs.Count == 0 && !reg && RankDeficientAt(zNN) is int deficient and >= 0)
                singularIdxs.Add(deficient);

            if (singularIdxs.Count > 0 && !reg)
            {
                if (_settings.InductanceRegularization == RegularizationMode.Never)
                    ThrowSingularDiagnostic(zNN);

                // IfNecessary: regularize and retry. The notice is a per-solve diagnostic (it would
                // otherwise repeat every point of a sweep) — gate it behind HbConsoleDiagnostics. The
                // regularization itself always runs; it converges to the exact answer as R→0.
                if (_settings.HbConsoleDiagnostics) WarnInductanceReg(singularIdxs);
                _dcIndRegEngaged = true;
                reg   = true;
                mna   = StampDc(true);
                entry = EnsureDcFactorization(mna, true);
                (zNN, _) = ZColumns(entry.Lu, entry.Size);
            }

            var zr = RegularizePinned(zNN);
            if (RankDeficientAt(zr) >= 0 && TryForcedDc() is { } forced)
            {
                _dcForcedEngaged = true;
                return forced;
            }
            entry.YNN = InvertNN(zr, _N);
        }
        if (_dcForcedEngaged) return TryForcedDc() ?? throw new SingularMatrixException("The DC interface could not be held: its held network is singular.");

        // V_oc with the bias sources active, against the SAME factorization.
        var bSrc = mna.BuildRhs();
        var xSrc = new Complex[entry.Size];
        entry.Lu.Solve(bSrc, xSrc);
        var yNN = entry.YNN!;
        return (yNN, ISrcFromVoc(yNN, xSrc));
    }

    // ── DC extraction helpers ─────────────────────────────────────────────────

    /// <summary>Stamp the linear partition at ω = 0, optionally regularized, into the persistent
    /// MnaSystem that belongs to that (frequency, regularization) pair.</summary>
    private MnaSystem StampDc(bool applyIndReg)
    {
        if (!applyIndReg) return StampAt(0.0);

        // The regularized stamp is a LONGER call sequence than the plain one, so it gets its own
        // MnaSystem: sharing one instance between the two would invalidate and rebuild the sparsity
        // pattern on every alternation, which is exactly what the persistent instance exists to avoid.
        if (_mnaDcReg is null) _mnaDcReg = new MnaSystem(_nonGroundCount);
        else                   _mnaDcReg.Reset();
        StampInto(_mnaDcReg, 0.0, zeroDrive: false);
        ApplyInductanceReg(_mnaDcReg);
        return _mnaDcReg;
    }

    /// <summary>The DC factorization for the given regularization state, reused when the freshly
    /// stamped matrix is the one it was built from.</summary>
    private LuEntry EnsureDcFactorization(MnaSystem mna, bool applyIndReg)
    {
        if (!applyIndReg) return EnsureFactorization(0.0, mna);

        if (_dcRegEntry is not null && mna.MatchesCsc(_dcRegEntry.G)) return _dcRegEntry;
        return _dcRegEntry = Factorize(mna);
    }

    /// <summary>
    /// Z-column extraction against an existing factorization: inject 1 A at each interface node in
    /// turn and read the interface voltages. Also reports which diagonal entries came back at zero —
    /// a voltage-pinned interface node (ideal choke through an ideal voltage source).
    /// </summary>
    private (Complex[,] ZNN, List<int> SingularIdxs) ZColumns(SparseLU lu, int size)
    {
        var zNN  = new Complex[_N, _N];
        var xBuf = new Complex[size];
        var b    = new Complex[size];

        for (int j = 0; j < _N; j++)
        {
            Array.Clear(b);
            int nodeJ = _interfaceNodes[j];
            if (nodeJ > 0) b[nodeJ - 1] = Complex.One;
            lu.Solve(b, xBuf);
            for (int k = 0; k < _N; k++)
            {
                int nodeK = _interfaceNodes[k];
                zNN[k, j] = nodeK > 0 ? xBuf[nodeK - 1] : Complex.Zero;
            }
        }

        // Detect voltage-pinned singularity: Z[i,i] ≈ 0 means V is rigid.
        var singular = new List<int>();
        for (int i = 0; i < _N; i++)
            if (Complex.Abs(zNN[i, i]) < 1e-15) singular.Add(i);

        return (zNN, singular);
    }

    /// <summary>
    /// brief PCH-12 — Y_NN(0) and I_src(0) with every interface node held by an ideal source, for a DC interface whose Z_NN
    /// is singular even regularized: a group of interface nodes with no DC path to ground but gmin (a gate fed through a
    /// choke from a nonlinear bias source) has Z of order 1/gmin = 1e12 Ω, and the inductors' 1 µΩ is 18 decades below it,
    /// so the two nodes' columns stay equal in double precision. Held at known voltages, the network's currents are the
    /// admittance directly, with the inductors' series R regularized as ever (Y of order 1e6 S between the two nodes). The
    /// source on node k carries I_k = −(Y·V + I_src)_k: all held at 0 V with the bias sources on gives −I_src; node j at
    /// 1 V and every source zeroed gives −Y[:, j].
    /// </summary>
    /// <summary>
    /// <see cref="ForcedDc"/> with ideal holds; when those are singular, held through <see cref="AnalysisSettings.InductanceRegR"/>.
    /// Two interface nodes an IDEAL branch joins (a current probe from a device's drain to a loadpull tuner's net, which the loadpull
    /// carries as an interface node) are one node at every frequency, and holding both at known voltages is a loop of ideal sources.
    /// Each hold's series R breaks the loop and reads the pair as a link of 2·R, Y of order 1/(2R) = 5e5 S: the regularized choke's
    /// scale, which the Newton is conditioned for. Every other node sees R against an admittance six or more decades smaller.
    /// Null when even that is singular, and the caller inverts Z_NN as before PCH-12.
    /// </summary>
    private (Complex[,] YNN, Complex[] ISrc)? TryForcedDc()
    {
        if (!_dcHoldThroughR)
        {
            try { return ForcedDc(0); }
            catch (SingularMatrixException) { _dcHoldThroughR = true; }
        }
        try { return ForcedDc(_settings.InductanceRegR); }
        catch (SingularMatrixException) { return null; }
    }

    // Sticky once the ideal holds were found singular, so a sweep does not rediscover it at every point.
    private bool _dcHoldThroughR;

    private (Complex[,] YNN, Complex[] ISrc) ForcedDc(double holdR)
    {
        var held = new MnaSystem(_nonGroundCount);
        StampInto(held, 0.0, zeroDrive: false);
        ApplyInductanceReg(held);
        var branch = new int[_N];
        for (int k = 0; k < _N; k++)
        {
            branch[k] = -1;
            int node = _interfaceNodes[k];
            if (node <= 0) continue;
            branch[k] = held.AddBranch();
            held.AddConstraint(branch[k], node, Complex.One);
            held.AddBranchCurrent(branch[k], node, 0);
            if (holdR > 0) held.AddBranchConstraint(branch[k], branch[k], new Complex(-holdR, 0));
        }
        var sources = held.BuildRhs();
        var lu = held.Factorize(nodeNamer: _nodeNamer, branchNamer: _branchNamer);
        int size = held.Size;
        var x = new Complex[size];

        lu.Solve(sources, x);
        var iSrc = new Complex[_N];
        for (int k = 0; k < _N; k++) iSrc[k] = branch[k] >= 0 ? -x[branch[k]] : Complex.Zero;

        var yNN = new Complex[_N, _N];
        var b = new Complex[size];
        for (int j = 0; j < _N; j++)
        {
            if (branch[j] < 0) continue;
            Array.Clear(b);
            b[branch[j]] = Complex.One;
            lu.Solve(b, x);
            for (int k = 0; k < _N; k++) yNN[k, j] = branch[k] >= 0 ? -x[branch[k]] : Complex.Zero;
        }
        return (yNN, iSrc);
    }

    /// <summary>
    /// brief PCH-12 — the interface index at which Gaussian elimination of <paramref name="zNN"/> (partial pivoting) finds a
    /// pivot below 1e-12 of the matrix's largest entry, or -1 when it is of full rank. Two interface nodes the network joins
    /// with no impedance (an ideal inductor at DC) give two equal columns.
    /// </summary>
    internal static int RankDeficientAt(Complex[,] zNN)
    {
        int n = zNN.GetLength(0);
        var a = (Complex[,])zNN.Clone();
        double scale = 0;
        foreach (var z in a) scale = Math.Max(scale, Complex.Abs(z));
        if (!(scale > 0)) return -1;
        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            for (int row = col + 1; row < n; row++)
                if (Complex.Abs(a[row, col]) > Complex.Abs(a[pivot, col])) pivot = row;
            if (Complex.Abs(a[pivot, col]) < 1e-12 * scale) return col;
            if (pivot != col)
                for (int j = 0; j < n; j++) (a[col, j], a[pivot, j]) = (a[pivot, j], a[col, j]);
            for (int row = col + 1; row < n; row++)
            {
                Complex f = a[row, col] / a[col, col];
                for (int j = col; j < n; j++) a[row, j] -= f * a[col, j];
            }
        }
        return -1;
    }

    /// <summary>
    /// A port the linear network holds rigidly — an ideal source, or an ideal short to one, directly on it — has a zero
    /// row and column in Z_NN at that frequency, and Z_NN cannot be inverted. Inductance regularization cures only the
    /// DC case of an ideal choke through a source; a source ON the port pins it at every harmonic, and Gauss-Jordan,
    /// skipping the singular row, left that node with no equation the device current could balance against (an ideal
    /// 0 V source on an SDD's thermal port let the node sit at 22.7 K, where DC holds it at 0). The pinned port takes
    /// <see cref="AnalysisSettings.InductanceRegR"/> in series instead, Y = 1/R: the same R → 0 limit the inductive pass
    /// converges to. A port that is not pinned, and a grounded interface node, are untouched.
    /// </summary>
    internal Complex[,] RegularizePinned(Complex[,] zNN)
    {
        for (int i = 0; i < _N; i++)
            if (_interfaceNodes[i] > 0 && IsPinned(zNN, i))
                zNN[i, i] = new Complex(_settings.InductanceRegR, 0);
        return zNN;
    }

    /// <summary>
    /// Whether port <paramref name="i"/> is held rigidly. A rigid node's own impedance is 0, but it is read off a solve whose round-off
    /// follows the largest entry of the row: an ideal source that copies a 1 MΩ node reads 1e-11 Ω, and dividing by that noise put 1e44 S
    /// in the inverse. So below 1 nΩ, which no network has, an impedance the row's round-off accounts for is 0 as well.
    /// </summary>
    internal static bool IsPinned(Complex[,] zNN, int i)
    {
        double own = Complex.Abs(zNN[i, i]);
        if (own < 1e-15) return true;
        if (own >= 1e-9) return false;
        double row = 0;
        for (int j = 0; j < zNN.GetLength(1); j++) row = Math.Max(row, Complex.Abs(zNN[i, j]));
        return own < 1e-12 * row;
    }

    /// <summary>I_src[k] = −Σ_j Y_{N×N}[k,j]·V_oc[j], with V_oc read off a full solution vector.</summary>
    private Complex[] ISrcFromVoc(Complex[,] yNN, Complex[] xSrc)
    {
        var vOc = new Complex[_N];
        for (int k = 0; k < _N; k++)
        {
            int nodeK = _interfaceNodes[k];
            vOc[k] = nodeK > 0 ? xSrc[nodeK - 1] : Complex.Zero;
        }

        var iSrc = new Complex[_N];
        for (int k = 0; k < _N; k++)
        {
            Complex sum = Complex.Zero;
            for (int j = 0; j < _N; j++) sum += yNN[k, j] * vOc[j];
            iSrc[k] = -sum;
        }
        return iSrc;
    }

    /// <summary>
    /// Apply inductance regularization to an already-assembled MNA.
    /// Mirrors <c>SParameterEngine.ApplyRegularization</c> for the inductive path.
    /// Adds −InductanceRegR to every inductor branch diagonal (series R at DC).
    /// </summary>
    private void ApplyInductanceReg(MnaSystem mna)
    {
        var rReg = new Complex(-_settings.InductanceRegR, 0.0);
        foreach (var ec in _netlist.Components)
        {
            // Every model carrying an inductor branch — L, SRLC, PRLC, a Match's arms.
            foreach (int br in InductorBranch.Of(ec.Model))
                mna.AddBranchConstraint(br, br, rReg);

            // TunerModel's internal RF choke (stamped inline by TunerModel.StampInductor)
            // must also be regularized — it does NOT implement IInductiveBranch, so the check above
            // won't catch it. ChokeBranchIndex is set during the most recent Stamp() call.
            if (ec.Model is TunerModel tm && tm.ChokeBranchIndex >= 0)
                mna.AddBranchConstraint(tm.ChokeBranchIndex, tm.ChokeBranchIndex, rReg);
        }
    }

    /// <summary>
    /// Warn to stderr that inductance regularization engaged at the DC interface
    /// (IfNecessary mode only — Always mode doesn't need to warn; Never mode throws).
    /// </summary>
    private void WarnInductanceReg(List<int> singularIdxs)
    {
        var names = string.Join(", ", singularIdxs.Select(i =>
        {
            int nodeK = _interfaceNodes[i];
            return _nodeNamer(nodeK - 1);
        }));
        Console.Error.WriteLine(
            $"[HB] ExtractDC: InductanceRegularization=IfNecessary engaged. " +
            $"DC interface node(s) voltage-pinned: [{names}]. " +
            $"Added series R={_settings.InductanceRegR:G3} Ω to all inductor branches " +
            $"(inductive dual of gmin; converges to exact answer as R→0).");
    }

    /// <summary>
    /// Throw SingularMatrixException with full diagnostic (Never mode).
    /// Performs the V_oc active-source solve to name the bias voltages.
    /// </summary>
    private void ThrowSingularDiagnostic(Complex[,] zNN)
    {
        var mnaVoc = BuildMna(0.0, zeroDrive: false);
        var luVoc  = mnaVoc.Factorize(nodeNamer: _nodeNamer, branchNamer: _branchNamer);
        var bVoc   = mnaVoc.BuildRhs();
        var xVoc   = new Complex[mnaVoc.Size];
        luVoc.Solve(bVoc, xVoc);

        var sb = new StringBuilder();
        sb.AppendLine("[HB] ExtractDC: Z_NN(0) is singular — one or more interface nodes are voltage-pinned at DC.");
        sb.AppendLine("  Cause: ideal inductor (no series R) + ideal voltage source = zero-impedance DC path.");
        sb.AppendLine("  Interface node diagnostics:");
        for (int k = 0; k < _N; k++)
        {
            int    nodeK = _interfaceNodes[k];
            double vOcK  = nodeK > 0 && nodeK - 1 < xVoc.Length ? xVoc[nodeK - 1].Real : 0.0;
            sb.AppendLine(
                $"    [{k}] {_nodeNamer(nodeK - 1)}: Z_NN[{k},{k}] = {zNN[k, k].Magnitude:E3} Ω" +
                $"  V_oc(0) = {vOcK:F4} V");
        }
        sb.AppendLine("  Fix: use InductanceRegularization=IfNecessary (default) or Always,");
        sb.AppendLine("       or add series R to bias-tee inductors (e.g. L:Lchoke R=1e-6).");
        throw new SingularMatrixException(sb.ToString());
    }

    // ── Per-harmonic extraction ───────────────────────────────────────────────

    /// <summary>
    /// Extract (Y_{N×N}, I_src) at the given angular frequency.
    /// omega = k * 2π * f0 exactly (the HB exact-harmonic guarantee, linear-engine §4.4).
    /// </summary>
    public (Complex[,] YNN, Complex[] ISrc) Extract(double omega)
    {
        // ONE stamp, sources ACTIVE. It supplies both halves at once:
        //   • the MATRIX, which is what step 1 factorizes — the zeroed-source build this used to
        //     make separately produced the SAME matrix (ZeroDriveMna suppresses only the two
        //     right-hand-side channels), so building it twice was building it twice;
        //   • the RIGHT-HAND SIDE, which is what step 2 solves against and is the only part that
        //     actually changes between Pin steps.
        // It is also the cache's validity certificate: if this matrix is bit-identical to the one
        // the stored LU was built from, that LU is still this matrix's LU.
        var mna   = StampAt(omega);
        var entry = EnsureFactorization(omega, mna);

        // ── Step 1: Y_{N×N} via Z-column extraction ───────────────────────────
        // Only on a genuine miss, or when the entry was created by a path that did not need Y
        // (the back-solver, the control-sensitivity row) — never a refactorization either way.
        entry.YNN ??= InvertInterface(RegularizePinned(ZColumns(entry.Lu, entry.Size).ZNN));

        // ── Step 2: V_oc with sources active → I_src = −Y_{N×N}·V_oc ─────────
        var bSrc = mna.BuildRhs();
        var xSrc = new Complex[entry.Size];
        entry.Lu.Solve(bSrc, xSrc);

        return (entry.YNN, ISrcFromVoc(entry.YNN, xSrc));
    }

    /// <summary>
    /// The factored linear partition at one frequency as a HANDLE a caller may back-solve against
    /// repeatedly — one stamp, one factorisation-or-cache-hit, then as many back-substitutions as it
    /// likes (WSP-5 R-wsp5-5).
    ///
    /// <para><b>Why this exists rather than a loop over <see cref="SolveFullNetwork"/>.</b> The
    /// WSProbe small-signal solve performs <c>4N</c> back-substitutions against ONE matrix at each
    /// probe frequency — two per injection, of which there are two per probe. Every call to
    /// <see cref="Extract"/> or <see cref="SolveFullNetwork"/> re-stamps the whole network to compare
    /// it against the cache, so routing those <c>4N</c> solves through them would stamp the network
    /// <c>4N</c> times for a matrix that cannot have changed in between. The handle stamps once and
    /// the cache-validity certificate is checked once, which is the same guarantee at 1/4N the
    /// stamping.</para>
    /// </summary>
    public sealed class LinearPartition
    {
        private readonly SparseLU _lu;
        internal LinearPartition(SparseLU lu, int size, Complex[,] yNN)
        { _lu = lu; Size = size; YNN = yNN; }

        /// <summary>Full MNA size — the length every right-hand side must have.</summary>
        public int Size { get; }

        /// <summary>The interface admittance matrix at this frequency. The extractor's own array —
        /// do not mutate.</summary>
        public Complex[,] YNN { get; }

        /// <summary>One back-substitution. <paramref name="x"/> is filled with the solution.</summary>
        public void Solve(Complex[] b, Complex[] x) => _lu.Solve(b, x);

        /// <summary><c>Aᴴ·x = b</c> on the same factorisation — CSparse's transposed solve is Hermitian
        /// (src/Engine/RESOLVED.md). HB noise's adjoint rows (brief NZ-5).</summary>
        public void SolveHermitian(Complex[] b, Complex[] x) => _lu.SolveTranspose(b, x);
    }

    /// <summary>
    /// The linear partition at <paramref name="omega"/> — one stamp, one factorisation-or-cache-hit,
    /// <c>Y_NN</c> included. See <see cref="LinearPartition"/> for why a caller wanting many
    /// back-solves at one frequency takes this rather than calling <see cref="SolveFullNetwork"/>
    /// repeatedly.
    /// </summary>
    public LinearPartition LinearPartitionAt(double omega)
    {
        var entry = EnsureFactorization(omega, StampAt(omega));
        entry.YNN ??= InvertInterface(RegularizePinned(ZColumns(entry.Lu, entry.Size).ZNN));
        return new LinearPartition(entry.Lu, entry.Size, entry.YNN);
    }

    // ── Factorization cache ───────────────────────────────────────────────────

    /// <summary>
    /// The factorization for <paramref name="omega"/>, reused when <paramref name="mna"/> — the
    /// matrix just stamped — is bit-identical to the one the cached LU was built from, and rebuilt
    /// when it is not. This is the whole invalidation mechanism; see §"Cache lifetime".
    /// </summary>
    private LuEntry EnsureFactorization(double omega, MnaSystem mna)
    {
        if (omega == 0.0 && _dcInductorLoop) return EnsureDcFactorization(StampDc(true), true);
        if (_luCache.TryGetValue(omega, out var entry) && mna.MatchesCsc(entry.G)) return entry;
        try { return _luCache[omega] = Factorize(mna); }
        catch (SingularMatrixException) when (omega == 0.0 && _settings.InductanceRegularization == RegularizationMode.IfNecessary)
        {
            // Two ideal inductors side by side, or any closed loop of them, are a loop of shorts at DC whose currents have no one
            // answer. The same matrix with their series R; one that is singular for another reason still throws here.
            entry = EnsureDcFactorization(StampDc(true), true);
            _dcInductorLoop = true;
            return entry;
        }
    }

    /// <summary>Factorize the currently-stamped matrix, snapshotting it as the entry's certificate.</summary>
    private LuEntry Factorize(MnaSystem mna)
    {
        // Snapshot the sparse G BEFORE factorization, for export (data-export.md §4.2) and as the
        // cache-validity certificate. BuildCsc() reads the same assembled matrix Factorize() will
        // consume — safe, and the snapshot is a copy the entry owns.
        var g  = mna.BuildCsc();
        var lu = mna.Factorize(nodeNamer: _nodeNamer, branchNamer: _branchNamer);
        _factorizations++;

        // Lazy-build branch name map on first successful MNA (size is stable).
        if (_branchNames is null && mna.BranchCount > 0)
        {
            _branchNames   = BuildBranchNamesFromMna(mna);
            _cachedMnaSize = mna.Size;
        }

        return new LuEntry { Lu = lu, Size = mna.Size, G = g };
    }

    /// <summary>
    /// Drop every cached factorization. Not needed for correctness — a stale entry is detected by
    /// the matrix comparison in <see cref="EnsureFactorization"/> — but available to a caller that
    /// wants the memory back, and to a test that wants to force the cold path.
    /// </summary>
    public void InvalidateLinear()
    {
        _luCache.Clear();
        _dcRegEntry = null;
    }

    /// <summary>Drop the cached factorization for one harmonic. Same status as the parameterless
    /// overload: an optimisation and a test hook, never the thing that keeps an answer correct.</summary>
    public void InvalidateLinear(double omega)
    {
        _luCache.Remove(omega);
        // The stamped MnaSystem for that frequency goes with it. Reusing the instance is what keeps
        // its sparsity-pattern and AMD caches alive across solves (see StampAt), which is worth
        // holding for a frequency that recurs — and pure cost for one that will not. The WSProbe
        // small-signal sweep visits 2·K_ss + 2 frequencies PER probe frequency and revisits none of
        // them, so a cache never released would hold the whole network's assembled matrix once for
        // every sideband of every point.
        _mnaCache.Remove(omega);
        if (Math.Abs(omega) < 1e-12) { _dcRegEntry = null; _mnaDcReg = null; }
    }

    /// <summary>
    /// The same extraction as <see cref="Extract"/> and <see cref="ExtractDC"/>, stopped one step
    /// earlier: the open-circuit IMPEDANCE matrix over the interface, and the open-circuit voltages
    /// the circuit's own sources produce there.
    ///
    /// <para><b>Why the intermediate is worth exposing.</b> <c>Y = Z⁻¹</c> is the right form for the
    /// Newton loop, whose interface is always TERMINATED and therefore well conditioned. It is the
    /// wrong form for a network whose ports are deliberately left OPEN — harmonicaRF's
    /// pre-terminated extraction (harmonicarf.md §6.2) — because an open port's driving-point
    /// impedance runs to the ideal bias choke's ~10 GΩ while a terminated one sits at tens of ohms,
    /// so <c>Z</c> spans eight or nine decades and inverting it spends them. Measured on
    /// harmonicaRF's own fixture: closing the terminations after the inversion agreed with direct
    /// extraction to only 1e-4…1e-7, and closing them in the impedance domain agrees to 1e-13.</para>
    ///
    /// <para>Nothing else in the repository calls this, and no existing path changed to add it —
    /// <see cref="Extract"/> and <see cref="ExtractDC"/> still compute exactly what they did.</para>
    /// </summary>
    /// <param name="omega">
    /// Angular frequency. Zero takes the DC path, including its inductance-regularisation retry.
    /// </param>
    public (Complex[,] ZNN, Complex[] VOc) ExtractImpedance(double omega)
    {
        bool indReg = _settings.InductanceRegularization == RegularizationMode.Always;
        Complex[,] zNN;

        if (Math.Abs(omega) < 1e-12)
        {
            (zNN, var singular) = ComputeZnnFresh(indReg);
            if (singular.Count > 0)
            {
                if (_settings.InductanceRegularization == RegularizationMode.Never)
                    ThrowSingularDiagnostic(zNN);
                if (_settings.HbConsoleDiagnostics) WarnInductanceReg(singular);
                (zNN, _) = ComputeZnnFresh(applyIndReg: true);
                indReg = true;
            }
            return (zNN, ComputeVoc(0.0, indReg || _dcInductorLoop));
        }

        var mnaZ = BuildMna(omega, zeroDrive: true);
        var lu   = mnaZ.Factorize(nodeNamer: _nodeNamer, branchNamer: _branchNamer);

        zNN = new Complex[_N, _N];
        var xBuf = new Complex[mnaZ.Size];
        for (int j = 0; j < _N; j++)
        {
            var b = new Complex[mnaZ.Size];
            int nodeJ = _interfaceNodes[j];
            if (nodeJ > 0) b[nodeJ - 1] = Complex.One;
            lu.Solve(b, xBuf);
            for (int k = 0; k < _N; k++)
            {
                int nodeK = _interfaceNodes[k];
                zNN[k, j] = nodeK > 0 ? xBuf[nodeK - 1] : Complex.Zero;
            }
        }

        return (zNN, ComputeVoc(omega, applyIndReg: false));
    }

    /// <summary>
    /// A standalone DC Z-column extraction on its OWN throwaway MnaSystem and factorization — the
    /// open-port path (<see cref="ExtractImpedance"/>) only. It deliberately does not touch the
    /// shared factorization cache: that cache belongs to the TERMINATED extraction the Newton loop
    /// runs on, and this one asks a different question of the same netlist.
    /// </summary>
    private (Complex[,] ZNN, List<int> SingularIdxs) ComputeZnnFresh(bool applyIndReg)
    {
        var mnaZ = BuildMna(0.0, zeroDrive: true);
        if (applyIndReg) ApplyInductanceReg(mnaZ);
        SparseLU luZ;
        try { luZ = mnaZ.Factorize(nodeNamer: _nodeNamer, branchNamer: _branchNamer); }
        catch (SingularMatrixException) when (!applyIndReg && _settings.InductanceRegularization == RegularizationMode.IfNecessary)
        {
            _dcInductorLoop = true;
            return ComputeZnnFresh(applyIndReg: true);
        }
        return ZColumns(luZ, mnaZ.Size);
    }

    /// <summary>Open-circuit interface voltages with the circuit's own sources active.</summary>
    private Complex[] ComputeVoc(double omega, bool applyIndReg)
    {
        var mna = BuildMna(omega, zeroDrive: false);
        if (applyIndReg) ApplyInductanceReg(mna);
        var lu = mna.Factorize(nodeNamer: _nodeNamer, branchNamer: _branchNamer);
        var x  = new Complex[mna.Size];
        lu.Solve(mna.BuildRhs(), x);

        var vOc = new Complex[_N];
        for (int k = 0; k < _N; k++)
        {
            int nodeK = _interfaceNodes[k];
            vOc[k] = nodeK > 0 ? x[nodeK - 1] : Complex.Zero;
        }
        return vOc;
    }

    // ── MNA assembly ──────────────────────────────────────────────────────────

    /// <summary>
    /// Stamp the linear partition at <paramref name="omega"/> into the persistent MnaSystem for that
    /// frequency, sources ACTIVE. Reusing the instance is what keeps MnaSystem's own sparsity-pattern
    /// and AMD caches (SP-P2) alive across solves — a fresh instance per stamp discards both, and
    /// then every stamp pays a pattern rebuild and every factorization pays a fresh AMD ordering.
    /// </summary>
    private MnaSystem StampAt(double omega)
    {
        if (!_mnaCache.TryGetValue(omega, out var mna))
            _mnaCache[omega] = mna = new MnaSystem(_nonGroundCount);
        else
            mna.Reset();

        StampInto(mna, omega, zeroDrive: false);
        return mna;
    }

    /// <summary>
    /// A fresh <see cref="MnaSystem"/> sized for this netlist, for a caller that wants ONE system it
    /// stamps many frequencies into — brief-wsprobe-8 R-wsp8-6. The extractor's own
    /// <c>_mnaCache</c> is keyed per omega, which is right for the handful of harmonics an HB solve
    /// visits and wrong for a small-signal sweep that visits thousands of frequencies once each: it
    /// would build the sparsity pattern and the AMD ordering once per frequency, and hold every
    /// assembled matrix for the life of the run.
    /// </summary>
    internal MnaSystem NewSmallSignalMna() => new(_nonGroundCount);

    /// <summary>
    /// Stamp the linear partition at <paramref name="omega"/> into <paramref name="mna"/>, sources
    /// ACTIVE — the same assembly <see cref="StampAt"/> performs, into a system the caller owns.
    /// The component visit order is the same, so the branch numbering is the same and a probe's
    /// <c>LastBranchIndex</c> means what it means everywhere else.
    /// </summary>
    internal void StampSmallSignal(MnaSystem mna, double omega)
    {
        mna.Reset();
        StampInto(mna, omega, zeroDrive: false);
    }

    private MnaSystem BuildMna(double omega, bool zeroDrive)
    {
        var mna = new MnaSystem(_nonGroundCount);
        StampInto(mna, omega, zeroDrive);
        return mna;
    }

    private void StampInto(MnaSystem mna, double omega, bool zeroDrive)
    {
        // Non-mutual, non-nonlinear components first.
        foreach (var ec in _netlist.Components)
        {
            if (ec.IsNonlinear)       continue;  // linear partition only
            if (ec.Model is MutualInductanceModel) continue;
            // A Term/Port's 0 V branch is the S-parameter engine's drive and is never stamped here. What
            // harmonic balance sees is the termination: 1/Z to its reference at every harmonic and mixing
            // product, 1/Re(Z) at DC — the same operating point NonlinearDcEngine seeds this solve from
            // (PortModel.TerminationAdmittance). Inert until 2026-10-05: a current whose only return was a
            // Term drove an open circuit.
            if (ec.Model is PortModel or TermModel)
            {
                if (PortModel.TerminationAdmittance(ec, omega) is { } yPort)
                    mna.AddAdmittance(ec.Nodes[0], ec.Nodes[1], yPort);
                continue;
            }

            if (zeroDrive && IsIndependentSource(ec))
                ec.Stamp(new ZeroDriveMna(mna), omega);
            else
                ec.Stamp(mna, omega);

            // The one drain on the HB side. Every other engine collects a model's queued messages
            // right after stamping it (IReportsWarnings' own remarks name this file as a call site);
            // this loop did not, so a microstrip out of its validity range, or a System block whose
            // S is not passive, reported nothing at all in a harmonic-balance run. Cheap: a list
            // that is empty on all but the first stamp of the run.
            _netlist.DrainModelWarnings(ec.Model);
        }
        // Mutual coupling after inductors are stamped.
        foreach (var ec in _netlist.Components)
            if (ec.Model is MutualInductanceModel)
            {
                ec.Stamp(mna, omega);
                _netlist.DrainModelWarnings(ec.Model);
            }

        // Gmin regularization.
        if (_settings.ConductanceRegularization != RegularizationMode.Never)
        {
            double gmin = _settings.Gmin;
            for (int n = 1; n <= _nonGroundCount; n++)
                mna.AddAdmittance(n, 0, new Complex(gmin, 0));
        }
    }

    // Every component whose DRIVE must be suppressed for the source-zeroed Y_NN extraction.
    // ToneSourceModelBase covers both flavours: the voltage tone source's drive is a branch source
    // value, the current tone source's is an RHS injection, and ZeroDriveMna zeroes both.
    private static bool IsIndependentSource(ElaboratedComponent ec) =>
        ec.Model is VdcModel or IdcModel or WaveformSourceModel or ToneSourceModelBase or TunerModel;
    // TunerModel contains an internal V_1Tone drive (SourceTuner) and a bias supply
    // (both roles) — it must be stamped via ZeroDriveMna in the zeroDrive=true path
    // so its source values are zeroed for the Y_NN extraction. The ZeroDriveMna passes
    // all AddBranch/AddConstraint/AddBranchConstraint/AddAdmittance through to the real
    // MNA, zeroing only AddSourceValue — so the impedance topology (Z_Port, choke, cap)
    // is correctly included in Y_NN while the independent sources are suppressed.

    // ── Full-network back-solve (Correction 1: lazy linear interior recovery) ──

    /// <summary>
    /// Returns the full-MNA right-hand-side vector for the given frequency with
    /// all sources active.  Caller must snapshot this during the sweep loop while
    /// the component state (ToneSource phasors, bias values) is correct for that
    /// sweep point — the RHS is NOT stable after UpdateSweepPoint advances.
    /// </summary>
    public Complex[] BuildSourceRhs(double omega) => StampAt(omega).BuildRhs();

    /// <summary>
    /// Solve the full linear network at <paramref name="omega"/> using a pre-built
    /// source RHS (snapshotted during the sweep loop at the correct sweep state)
    /// and injecting the converged NL currents at the interface nodes.
    ///
    /// The returned solution vector x has:
    ///   x[0 .. NonGroundCount-1]  = node voltages (1-based node n → index n-1)
    ///   x[NonGroundCount .. Size-1] = branch currents (e.g. IProbe, inductors)
    ///
    /// The matrix topology (G) is independent of zeroDrive, so BuildMna with
    /// zeroDrive=true gives the same G that was used to build bSrc — only b differs.
    /// Gmin regularization (always applied via BuildMna) prevents singularity.
    /// </summary>
    public Complex[] SolveFullNetwork(double omega, Complex[] iNlAtInterface, Complex[] bSrc)
    {
        // Reuse the exact factorization built during Extract() so the back-solve and the HB solve
        // use the SAME linear system (machine-precision agreement, ~1e-12). If omega was never
        // Extract()ed (e.g. DC k=0), the stamp below builds and caches it now, including the sparse
        // G snapshot for export. Either way the matrix is re-stamped and compared, so an entry that
        // no longer describes the network is replaced rather than reused.
        var entry = EnsureFactorization(omega, StampAt(omega));

        var b = (Complex[])bSrc.Clone();  // don't modify caller's copy

        for (int j = 0; j < _N; j++)
        {
            int nodeJ = _interfaceNodes[j];
            if (nodeJ > 0 && nodeJ - 1 < b.Length)
                b[nodeJ - 1] -= iNlAtInterface[j];  // NL device draws iNl FROM the node
        }

        var x = new Complex[entry.Size];
        entry.Lu.Solve(b, x);
        return x;
    }

    /// <summary>
    /// Control-current sensitivity row (brief #3 §1): for the referenced branch
    /// <paramref name="branchIdx"/> at frequency <paramref name="omega"/>, returns
    /// <c>rRef[j] = ∂(x[branchIdx]) / ∂(iNl_at_interface[j])</c> for each interface
    /// node j = 0..N-1, i.e. <c>rRef[j] = −(G⁻¹)_{branchIdx, node_j}</c>.
    ///
    /// The minus sign matches SolveFullNetwork's injection convention
    /// (<c>b[node_j] -= iNl[j]</c>), so the §4 functional reproduces the forward solve:
    /// <c>x[branchIdx] = c0 + Σ_j rRef[j]·iNl[j]</c> with
    /// <c>c0 = SolveFullNetwork(omega, 0, bSrc)[branchIdx]</c>.
    ///
    /// Computed by N forward solves against the cached LU (the EXACT factorization
    /// SolveFullNetwork uses — guaranteed consistent with the residual): for each
    /// interface node j, solve <c>G z = e_{node_j}</c> and read <c>rRef[j] = −z[branchIdx]</c>.
    /// Reuses (and lazily populates) the per-omega <c>_luCache</c> entry.
    /// </summary>
    public Complex[] ControlSensitivityRow(double omega, int branchIdx)
    {
        var entry = EnsureFactorization(omega, StampAt(omega));

        var rRef = new Complex[_N];
        var bvec = new Complex[entry.Size];
        var z    = new Complex[entry.Size];
        for (int j = 0; j < _N; j++)
        {
            int nodeJ = _interfaceNodes[j];
            Array.Clear(bvec, 0, bvec.Length);
            if (nodeJ > 0 && nodeJ - 1 < bvec.Length) bvec[nodeJ - 1] = Complex.One;
            entry.Lu.Solve(bvec, z);
            rRef[j] = branchIdx >= 0 && branchIdx < z.Length ? -z[branchIdx] : Complex.Zero;
        }
        return rRef;
    }

    // ── Export accessors (data-export.md §4, §8) ─────────────────────────────

    /// <summary>
    /// Size of the full MNA system (nonGroundCount + branchCount).
    /// Available after the first Extract() or SolveFullNetwork() call.
    /// Returns −1 if no stamp has occurred yet.
    /// </summary>
    internal int MnaSize => _cachedMnaSize;

    /// <summary>
    /// Node-index → name map for export.
    /// Index i (0-based) → name of circuit node (i+1).
    /// Length = NonGroundCount.
    /// </summary>
    internal string[] NodeNames
    {
        get
        {
            var names = new string[_nonGroundCount];
            for (int i = 0; i < _nonGroundCount; i++)
                names[i] = _netlist.Nodes.NameOf(i + 1);
            return names;
        }
    }

    /// <summary>
    /// Branch-index → name map for export.
    /// Index b (0-based branch offset from NonGroundCount) → human-readable name.
    /// Built lazily on first Extract()/SolveFullNetwork() call; returns empty array
    /// before any stamp has occurred.
    /// </summary>
    internal string[] BranchNames => _branchNames ?? [];

    /// <summary>
    /// Return the sparse G(ω_k) matrix in triplet (COO) form for export.
    /// omega = k == 0 ? 0.0 : k * 2π * f0.
    ///
    /// The G matrix is topology-invariant: the same nonzero pattern and values are
    /// produced for every call with the same omega.  The caller must have called
    /// Extract(omega) or triggered SolveFullNetwork(omega, …) at least once so the
    /// cache entry exists.  Returns ([], [], []) if the cache has no entry for this omega.
    /// </summary>
    internal (int[] Rows, int[] Cols, System.Numerics.Complex[] Data) GetSparseG(double omega)
    {
        if (!_luCache.TryGetValue(omega, out var entry))
            return ([], [], []);

        var g = entry.G;
        // CSparse CSC: ColumnPointers[j] .. ColumnPointers[j+1]-1 hold row indices for col j.
        int n   = g.ColumnCount;
        int nnz = g.Values.Length;
        var rows = new int[nnz];
        var cols = new int[nnz];
        var data = new System.Numerics.Complex[nnz];

        int idx = 0;
        for (int j = 0; j < n; j++)
        {
            for (int ptr = g.ColumnPointers[j]; ptr < g.ColumnPointers[j + 1]; ptr++)
            {
                rows[idx] = g.RowIndices[ptr];
                cols[idx] = j;
                data[idx] = g.Values[ptr];
                idx++;
            }
        }
        return (rows, cols, data);
    }

    /// <summary>
    /// Build the branch-index→name map by inspecting LastBranchIndex on stamped models.
    /// Called once after the first BuildMna(); the map is stable (branch indices are
    /// topology-invariant across frequencies and sweep points).
    /// </summary>
    private string[] BuildBranchNamesFromMna(MnaSystem mna)
    {
        int branchCount = mna.BranchCount;
        var names       = new string[branchCount];

        foreach (var ec in _netlist.Components)
        {
            if (ec.IsNonlinear) continue;

            switch (ec.Model)
            {
                // L, SRLC and PRLC alike — the label names the component TYPE rather than always
                // saying "L", because a singularity diagnostic that calls an SRLC an inductor sends
                // the reader looking for a component the schematic does not contain.
                case IInductiveBranch im when im.LastBranchIndex >= _nonGroundCount:
                    names[im.LastBranchIndex - _nonGroundCount] = $"{ec.ComponentType}:{ec.InstancePath}";
                    break;

                case VdcModel vm when vm.LastBranchIndex >= _nonGroundCount:
                    names[vm.LastBranchIndex - _nonGroundCount] = $"V:{ec.InstancePath}";
                    break;

                case WaveformSourceModel wm when wm.LastBranchIndex >= _nonGroundCount:
                    names[wm.LastBranchIndex - _nonGroundCount] = $"{ec.ComponentType}:{ec.InstancePath}";
                    break;

                // IProbe and WSProbe — the label names the TYPE, as the inductive branches do.
                case SeriesProbeModelBase ipm when ipm.LastBranchIndex >= _nonGroundCount:
                    names[ipm.LastBranchIndex - _nonGroundCount] = $"{ec.ComponentType}:{ec.InstancePath}";
                    break;

                case TunerModel tm:
                    if (tm.ChokeBranchIndex >= _nonGroundCount)
                        names[tm.ChokeBranchIndex - _nonGroundCount]      = $"Tuner:{ec.InstancePath}:choke";
                    if (tm.BiasSupplyBranchIndex >= _nonGroundCount)
                        names[tm.BiasSupplyBranchIndex - _nonGroundCount] = $"Tuner:{ec.InstancePath}:bias";
                    break;
            }
        }

        // Fill any unnamed slots (SnpModel multi-branch Z-expansion, Short, etc.)
        for (int b = 0; b < branchCount; b++)
            if (names[b] is null) names[b] = $"branch#{b}";

        return names;
    }

    // ── Dense N×N matrix inversion (Gauss-Jordan with partial pivoting) ───────

    /// <summary>
    /// Y_NN(ω) = Z_NN(ω)⁻¹, or (Z_NN + R·I)⁻¹ with R = <see cref="AnalysisSettings.InductanceRegR"/> when Z_NN is rank-deficient. Two
    /// interface nodes an IDEAL branch joins (a current probe from a device's drain to a loadpull tuner's net, which the loadpull carries
    /// as an interface node) are one node at every harmonic, so their Z columns are equal. Inverting that divided by whatever rounding
    /// left in the pivot: a very large conductance between the two at most loads, a zero row at a few (the pivot exactly zero), where
    /// the Newton's Jacobian was singular — three loads of the Phased Array example's PA loadpull never converged. R·I is what holding
    /// each node through R measures (ForcedDc's regularized hold, the DC twin of this): the pair is a link of 2·R, a regularized
    /// choke's scale, added only at the nodes so joined. A Z_NN of full rank is inverted exactly as before.
    /// </summary>
    private Complex[,] InvertInterface(Complex[,] zNN)
    {
        var joined = JoinedNodes(zNN);
        if (joined is null) return InvertNN(zNN, _N);
        var z = (Complex[,])zNN.Clone();
        foreach (int i in joined) z[i, i] += _settings.InductanceRegR;
        return InvertNN(z, _N);
    }

    /// <summary>
    /// The interface indices Z_NN makes one node — null when it is of full rank. Judged on Z_NN scaled by its diagonal (z_ij/√|z_ii·z_jj|),
    /// so nodes of very different impedance are not mistaken for a deficiency: two nodes an ideal branch joins have equal columns, a
    /// scaled off-diagonal of magnitude 1. Every node when the deficiency is not such a pair.
    /// </summary>
    internal static List<int>? JoinedNodes(Complex[,] zNN)
    {
        int n = zNN.GetLength(0);
        var scale = new double[n];
        for (int i = 0; i < n; i++) { double d = Complex.Abs(zNN[i, i]); scale[i] = d > 0 ? Math.Sqrt(d) : 1; }
        var a = new Complex[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) a[i, j] = zNN[i, j] / (scale[i] * scale[j]);
        if (RankDeficientAt(a) < 0) return null;
        var joined = new List<int>();
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++)
                if (Complex.Abs(a[i, j]) >= (1 - 1e-9) * Math.Sqrt(Complex.Abs(a[i, i]) * Complex.Abs(a[j, j])))
                {
                    if (!joined.Contains(i)) joined.Add(i);
                    if (!joined.Contains(j)) joined.Add(j);
                }
        return joined.Count > 0 ? joined : [.. Enumerable.Range(0, n)];
    }

    private static Complex[,] InvertNN(Complex[,] src, int n)
    {
        var a = (Complex[,])src.Clone();
        var inv = new Complex[n, n];
        for (int i = 0; i < n; i++) inv[i, i] = Complex.One;

        for (int col = 0; col < n; col++)
        {
            // Partial pivot.
            int pivot = col;
            double best = Complex.Abs(a[col, col]);
            for (int row = col + 1; row < n; row++)
            {
                double mag = Complex.Abs(a[row, col]);
                if (mag > best) { best = mag; pivot = row; }
            }
            if (pivot != col)
            {
                for (int j = 0; j < n; j++)
                {
                    (a[col, j],   a[pivot, j])   = (a[pivot, j],   a[col, j]);
                    (inv[col, j], inv[pivot, j]) = (inv[pivot, j], inv[col, j]);
                }
            }

            Complex diag = a[col, col];
            if (Complex.Abs(diag) < 1e-30) continue;  // singular row — skip (leaves zeros)
            for (int j = 0; j < n; j++) { a[col, j] /= diag; inv[col, j] /= diag; }

            for (int row = 0; row < n; row++)
            {
                if (row == col) continue;
                Complex factor = a[row, col];
                for (int j = 0; j < n; j++)
                {
                    a[row, j]   -= factor * a[col, j];
                    inv[row, j] -= factor * inv[col, j];
                }
            }
        }
        return inv;
    }
}

/// <summary>
/// IMnaContext proxy that zeros every excitation — AddSourceValue AND AddCurrentInjection — for
/// the source-zeroed Y extraction. All structural stamps (branches, constraints, admittances) pass
/// through unchanged.
/// </summary>
file sealed class ZeroDriveMna(MnaSystem inner) : IMnaContext
{
    public int  AddBranch() => inner.AddBranch();
    public void AddAdmittance(int a, int b, Complex y) => inner.AddAdmittance(a, b, y);
    public void AddBlockAdmittance(int r, int c, Complex y) => inner.AddBlockAdmittance(r, c, y);
    public void AddBranchCurrent(int br, int from, int to) => inner.AddBranchCurrent(br, from, to);
    public void AddConstraint(int br, int node, Complex coeff) => inner.AddConstraint(br, node, coeff);
    public void AddNodeBranchCoupling(int node, int br, Complex coeff) => inner.AddNodeBranchCoupling(node, br, coeff);
    public void AddBranchConstraint(int br, int other, Complex coeff) => inner.AddBranchConstraint(br, other, coeff);
    // BOTH excitation channels are zeroed. A Group-2 source (Vdc, V_1Tone, the Tuner's internal
    // drive) states its excitation through AddSourceValue; a Group-1 source (I_1Tone) states it
    // through AddCurrentInjection, and a proxy that zeroed only the first would not be
    // source-zeroed at all once a current source is in the netlist.
    //
    // Today that is belt AND braces rather than a live bug: every zeroDrive=true caller
    // (ComputeZnn, the Z-column pass, SolveFullNetwork's cached factorization) uses only the
    // MATRIX and builds its own right-hand side, so a leaked injection would never be read. The
    // point is that nothing about "zeroDrive" says so — the first caller to ask a zero-drive MNA
    // for its own BuildRhs() would get a silently live drive back.
    public void AddCurrentInjection(int node, Complex j) { /* zeroed for Y extraction */ }
    public void AddSourceValue(int branch, Complex value) { /* zeroed for Y extraction */ }
}

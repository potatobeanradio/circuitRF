using System.Numerics;
using CircuitRF.Core.Elaboration;
using RfCore;
using RfCore.Data;

namespace CircuitRF.Core.Devices;

/// <summary>
/// Frequency-domain N-port backed by a Touchstone (.sNp) file.
/// Stamps via Z(ω) branch-current expansion (linear-engine §4.1):
///   - One branch-current unknown per port.
///   - Constraint row k: V_{port_k} − V_{ref} − Σ_j Z[k,j]·I_j = 0
///   - KCL: branch k current flows from port node → reference node.
///
/// The reference node is ground (node 0) for ground-referenced blocks (N nets)
/// or the last net for floating-reference blocks (N+1 nets), per the N-or-N+1 rule.
/// The model receives the reference node index via ElaboratedComponent.ReferenceNode
/// and stamps it the same way regardless — the engine does not special-case it.
/// </summary>
public sealed class SnpModel : ComponentModel, IReportsWarnings
{
    public override int       PortCount => _portCount;
    public override ModelKind Kind      => ModelKind.Linear;

    private readonly int                 _portCount;
    private readonly string              _filePath;
    private readonly InterpolationMethod _interpMethod;
    private readonly OutOfRangePolicy    _extrapPolicy;
    private readonly InterpolationFormat _interpFormat;

    private SNP?             _snp;
    private SnpInterpolator? _interp;

    /// <summary>
    /// Branch indices per port, set during each Stamp call.
    /// PortBranchIndices[k] = branch index for port k (0-based).
    /// -1 before first stamp.
    /// </summary>
    public int[] PortBranchIndices { get; private set; }

    /// <summary>The Touchstone file this block reads, as the factory resolved it (absolute; blank when none was set).
    /// brief-em3d-79 reads it to find the instance whose model is a 3D view's EM result.</summary>
    public string FilePath => _filePath;

    /// <summary>
    /// brief-de-2 — true for a <c>Deembed</c>: the block is the network that UNDOES the file's, <c>F⁻¹</c>, wired as an SnP
    /// on the same file would be. It reads the file through the same interpolator with the same settings and inverts that
    /// interpolated S at each frequency, so an SnP and a Deembed on one file cancel to rounding at every frequency, the
    /// file's own or not. False stamps exactly as an SnP always has.
    /// </summary>
    public bool Inverse { get; init; }

    /// <summary>The <c>.cemr</c> of an EM Field Data block, absolute; null on a plain SnP, which is a Touchstone file and nothing more.
    /// What the Fields analysis finds its data through (brief-cosim-pattern-2 R-cp2-3).</summary>
    public string? RecordPath { get; }

    /// <summary>The S-parameter entry offsets this instance states (brief-sens-2), expanded over the tie; null when it
    /// states none or every one is 0 — then nothing about the block differs from a block with no such parameters.
    /// A reader of the block's S that does not go through <see cref="Stamp"/> must apply these through
    /// <see cref="SnpPerturbation.Apply"/> or refuse a nonzero one by name (<see cref="OffsetsNotAppliedBy"/>).</summary>
    public SnpOffsets? Offsets { get; }

    /// <summary>
    /// The refusal of a path that reads this block's FILE rather than its stamp, when the instance states offsets:
    /// "SnP 'SNP3''s S-parameter offsets are not applied by the envelope's rational fit". Null when there are none —
    /// using the unperturbed file silently is the defect this exists to prevent (brief-sens-2 R-sens2-2).
    /// </summary>
    public string? OffsetsNotAppliedBy(string instancePath, string path)
        => Offsets is null ? null : $"{Describe(instancePath)}'s S-parameter offsets are not applied by {path}; " +
                                    "set them to 0 to run it, or use an analysis that stamps the block";

    public SnpModel(
        int                  portCount,
        string               absoluteFilePath,
        InterpolationMethod  interpMethod = InterpolationMethod.CubicSpline,
        OutOfRangePolicy     extrapPolicy = OutOfRangePolicy.WarnClamp,
        InterpolationFormat  interpFormat = InterpolationFormat.RealImag,
        SnpOffsets?          offsets      = null,
        string?              recordPath   = null)
    {
        RecordPath    = recordPath;
        Offsets       = offsets is { Any: true } ? offsets : null;
        _portCount    = portCount;
        _filePath     = absoluteFilePath;
        _interpMethod = interpMethod;
        _extrapPolicy = extrapPolicy;
        _interpFormat = interpFormat;
        PortBranchIndices = new int[portCount];
        for (int k = 0; k < portCount; k++) PortBranchIndices[k] = -1;
    }

    /// <summary>
    /// Loads the backing Touchstone, or refuses in a way that NAMES THE COMPONENT.
    ///
    /// <para>Owner-reported, 2026-08-26: an SnP with no file set reported only
    /// <c>"SnP: Touchstone file not found: '&lt;the workspace folder&gt;'"</c>. Two things were missing.
    /// The component was not identified at all — the only name in the line was the ANALYSIS's
    /// (<c>SchematicRunService</c> prefixes every analysis failure with its result name), so on a
    /// design with several SnPs, one of them nested, there was nothing to search for. And a blank
    /// <c>File</c> read as a wrong PATH rather than as a missing one, because an empty relative path
    /// combines to its own base directory.</para>
    ///
    /// <para>The instance path is the elaborated one — dotted, top-down, e.g. <c>X1.X2.SP1</c> — so it
    /// already IS the route through the hierarchy. That is why the refusal is raised HERE rather than
    /// in the factory: <see cref="ElaboratedComponent.InstancePath"/> exists only once the design is
    /// flattened, and the factory sees resolved parameters with no idea who they belong to. A blank
    /// path therefore reaches the model instead of being refused at construction (see
    /// <c>ComponentModelFactory.CreateSnpModel</c>).</para>
    /// </summary>
    private SNP LoadSnp(ElaboratedComponent c)
    {
        if (_snp is not null) return _snp;

        string who = Who(c.InstancePath);

        if (string.IsNullOrWhiteSpace(_filePath))
            throw new FileNotFoundException(
                $"{who}: no Touchstone file is specified. Open the component's parameters and set " +
                "'File' to a Touchstone (.sNp) file.");

        // A folder is what a blank path used to turn into, and it can still be typed or pasted. It
        // is not "not found" — the path is right there — so saying so separately stops the user
        // hunting for a file that was never named.
        if (Directory.Exists(_filePath))
            throw new FileNotFoundException(
                $"{who}: its 'File' parameter names a folder, not a Touchstone file: '{_filePath}'.",
                _filePath);

        if (!File.Exists(_filePath))
            throw new FileNotFoundException(
                $"{who}: Touchstone file not found: '{_filePath}'.", _filePath);

        // one reference at every port: the stamp, the inverse and the waves below all read the scalar Z0
        return _snp = TouchstoneCache.GetOneReference(_filePath);
    }

    /// <summary>
    /// The model's spline fit over its Touchstone file, built once and evaluated per frequency.
    ///
    /// <para>SP-P1, 2026-08-30: <see cref="Stamp"/> used to call <c>RFNetwork.Interpolate</c> with a
    /// one-element target array at every frequency point, and that call re-fits all 2·N² splines
    /// from scratch — the same coefficients, every point. On a ladder with twenty 2001-point SnPs
    /// that was 98 % of the S-parameter run. The fit depends only on (file, method, format, domain),
    /// none of which vary over a sweep, so it is built once per model and shared process-wide
    /// through <see cref="TouchstoneCache"/> — <see cref="Elaboration.Elaborator"/> news a fresh
    /// model at every point of a parametric sweep, so a per-instance field alone would not survive
    /// the sweep.</para>
    ///
    /// <para>The interpolator WRAPPER is per model, not shared: its out-of-range warning fires
    /// once per model per run rather than once per process, which is what keeps a re-run telling
    /// the user the same thing the first run did.</para>
    /// </summary>
    private SnpInterpolator LoadInterpolator(ElaboratedComponent c)
    {
        if (_interp is not null) return _interp;
        LoadSnp(c); // refuse here, naming the component, before the cache is asked for a fit
        return _interp = TouchstoneCache.GetInterpolator(
            _filePath, _interpMethod, _interpFormat, MatrixType.S, _extrapPolicy);
    }

    /// <summary>
    /// "SnP 'X1.X2.SP1'" — the elaborated instance path, verbatim. Nested or not, the dotted path IS
    /// the route through the hierarchy, read left to right, so it needs no gloss (owner, 2026-08-26 —
    /// an earlier "(inside 'X1' then 'X2')" suffix said the same thing twice). An unnamed instance
    /// (nothing but a type) gets just "SnP", so the caller never has to test for one.
    /// </summary>
    internal static string Describe(string instancePath)
        => string.IsNullOrWhiteSpace(instancePath) ? "SnP" : $"SnP '{instancePath}'";

    /// <summary><see cref="Describe"/>, saying "Deembed" for an inverse block, so every refusal the two share names the right part.</summary>
    private string Who(string instancePath)
        => !Inverse ? Describe(instancePath)
         : string.IsNullOrWhiteSpace(instancePath) ? ComponentModelFactory.DeembedTypeName : $"{ComponentModelFactory.DeembedTypeName} '{instancePath}'";

    // ── The NDF passivation contract (brief-wsprobe-6 §3) ────────────────────

    /// <summary>
    /// <see cref="Core.Activity.BlackBox"/> at the TYPE level, because "an S-parameter block with
    /// gain hides its dependent sources": there is no transconductance to zero, only data. The
    /// answer is refined by <see cref="ActivityFor"/>, which measures the FILE.
    /// </summary>
    public override Activity Activity => Activity.BlackBox;

    /// <inheritdoc/>
    public override string? PassivationNote => _passivationNote;
    private string? _passivationNote;

    /// <summary>
    /// σ_max(S) at every sampled frequency of the file: at or below <c>1 + 1e-6</c> the block is
    /// passive and contributes nothing to <c>Δ − Δ0</c>; above it, the block has gain somewhere and
    /// the run is refused by name.
    ///
    /// <para><b>The FILE's own grid, not the run's</b> (which is why <paramref name="freqsHz"/> is
    /// unread here). Interpolating between two passive points cannot manufacture gain, and a file
    /// with gain outside the swept band still has it — a block that is an amplifier at 12 GHz is not
    /// made passive by sweeping to 6.</para>
    /// </summary>
    public override Activity ActivityFor(ElaboratedComponent c, IReadOnlyList<double> freqsHz)
    {
        // brief-de-2 D6 — the network that undoes a lossy one has gain wherever that one has loss, so there is nothing to
        // measure: it is never passive, and saying why is the whole note.
        if (Inverse)
        {
            _passivationNote = "it is a Deembed, the inverse of the network in its file, and has gain wherever that network has loss";
            return Activity.BlackBox;
        }

        const double Tol = 1e-6;
        _sigmaMax = double.PositiveInfinity;
        try
        {
            // The PERTURBED matrix on the file's grid (brief-sens-2 R-sens2-2): a step that makes a passive file active
            // is refused by the analyses that refuse an active block, not hidden by measuring the file as written.
            var sig = RFNetwork.Passivity(SnpPerturbation.ApplyToFile(LoadSnp(c), Offsets));
            double worst = 0.0; int at = -1;
            for (int k = 0; k < sig.Length; k++)
                if (sig[k] > worst) { worst = sig[k]; at = k; }

            _sigmaMax = worst;
            if (worst <= 1.0 + Tol)
            {
                _passivationNote = $"σ_max = {worst:G4} ≤ 1 over its {sig.Length} sampled point(s)";
                return Activity.Passive;
            }

            double hz = at >= 0 ? LoadSnp(c).Frequencies[at] : double.NaN;
            _passivationNote =
                $"σ_max = {worst:G4} > 1 at {hz / 1e9:G6} GHz — the file has gain there, and an " +
                "S-parameter block with gain hides its dependent sources";
            return Activity.BlackBox;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            _passivationNote = $"its Touchstone file could not be read ({ex.Message})";
            return Activity.BlackBox;
        }
    }

    private double _sigmaMax = double.PositiveInfinity;

    /// <summary>σ_max a file may reach and still be a passive part for noise: 0.009 dB of gain, the size of an EM solver's or a
    /// Touchstone file's rounding on a nearly lossless part, and far below any amplifier.</summary>
    private const double NoiseGainTol = 1e-3;

    /// <summary>
    /// Whether the noise analysis takes this block as thermal: passive to within <see cref="NoiseGainTol"/>. The passivation
    /// contract (<see cref="ActivityFor"/>) keeps its own, far tighter, test: there a wrong "passive" changes an answer, while
    /// here calling a feed line noiseless for one part in 10⁴ of rounding drops all of its loss from the noise figure.
    /// </summary>
    public bool IsThermalOver(ElaboratedComponent c, IReadOnlyList<double> freqsHz) =>
        !Inverse && (ActivityFor(c, freqsHz) == Activity.Passive || _sigmaMax <= 1.0 + NoiseGainTol);

    private List<(string Key, string Message)>? _queued;

    /// <inheritdoc/>
    public IReadOnlyList<(string Key, string Message)> DrainWarnings()
    {
        var q = _queued ?? [];
        _queued = null;
        return q;
    }

    /// <summary>
    /// The sentence for a block stamped at 0 Hz whose file starts above it: the interpolation clamps to the lowest row, so a DC
    /// operating point — a DC analysis, or the bias an s-parameter, harmonic-balance or envelope run solves first — takes that
    /// row as the block's DC answer, with no word about it. A capacitor's 1 GHz row is not an open, and a bias current through
    /// the block can be far off. Null when the file has a 0 Hz row.
    /// </summary>
    internal static string? NoDcRow(string who, SNP snp)
    {
        if (snp.Frequencies.Length == 0 || !(snp.Frequencies[0] > 0)) return null;
        double f0 = snp.Frequencies[0];
        string at = f0 >= 1e9 ? $"{f0 / 1e9:G4} GHz" : f0 >= 1e6 ? $"{f0 / 1e6:G4} MHz" : f0 >= 1e3 ? $"{f0 / 1e3:G4} kHz" : $"{f0:G4} Hz";
        return $"{who} has no 0 Hz row: its lowest frequency is {at}, and the DC operating point takes that row as the block's DC " +
               "answer, so a bias current through it can be far off. Give the file a 0 Hz row (an EM setup writes one when its sweep " +
               "starts at 0 Hz), or bring the bias in around the block.";
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (omega == 0 && NoDcRow(Who(c.InstancePath), LoadSnp(c)) is { } noDc)
            (_queued ??= []).Add(("snp-no-dc:" + c.InstancePath, noDc));
        if (Inverse) { StampInverse(mna, c, omega); return; }

        var snp    = LoadSnp(c);
        double hz  = omega / (2.0 * Math.PI);

        // Interpolate the stored S-parameters to this frequency, then convert to Z.
        var sMat = StampedS(c, hz);
        var zMat = RFNetwork.SToZ(sMat, snp.Z0);

        int n       = _portCount;
        int refNode = c.ReferenceNode;

        // brief-emdc-2 — a block with no Z (an ideal open, S = I: a 3D EM result's 0 Hz row through a DC block) is stamped as
        // its S, the wave definition IdealSBlockModel stamps, which has no singular case. Only then: every block that HAS a Z
        // stamps exactly as before.
        //
        // Designer round 32 — and so is a block whose Z is merely enormous. A part measured in SERIES (the usual form of a
        // supplier's capacitor or inductor file: S11 + S21 = 1) has no impedance matrix, since I − S is singular for every
        // series element. Its converted Z was rounding noise of order 1e17 Ω: usually solvable by luck, and wherever a sweep
        // point fell exactly on one of the file's own samples, garbage — a 3.9 pF part read |S11|² + |S21|² = 3.86, so a
        // filter built from it showed +1 dB of gain at single frequencies. Above 1e6·Z0 the S stamp is used; it is exact for
        // any S, so the threshold only decides which of two correct forms a well-conditioned block keeps.
        if (!AllFinite(zMat) || MaxMagnitude(zMat) > IllConditionedZOverZ0 * snp.Z0.Magnitude)
        {
            var nodes = new int[2 * n];
            var sArr  = new Complex[n, n];
            for (int k = 0; k < n; k++)
            {
                nodes[2 * k] = c.Nodes[k];
                nodes[2 * k + 1] = refNode;
                for (int j = 0; j < n; j++) sArr[k, j] = sMat[k, j];
            }
            IdealSBlockModel.StampWaveConstraints(mna, nodes, sArr, Enumerable.Repeat(snp.Z0, n).ToArray(), PortBranchIndices);
            return;
        }

        // Allocate one branch-current unknown per port.
        var branches = new int[n];
        for (int k = 0; k < n; k++)
        {
            branches[k]           = mna.AddBranch();
            PortBranchIndices[k]  = branches[k];
        }

        for (int k = 0; k < n; k++)
        {
            // KCL: branch k current flows from port k node → reference node.
            mna.AddBranchCurrent(branches[k], c.Nodes[k], refNode);

            // Constraint row k: V_{port_k}(+1) + V_{ref}(-1) + Σ_j I_j(-Z[k,j]) = 0
            // When refNode = 0 (ground), AddConstraint with node 0 is silently dropped.
            mna.AddConstraint(branches[k], c.Nodes[k], Complex.One);
            mna.AddConstraint(branches[k], refNode,    -Complex.One);

            for (int j = 0; j < n; j++)
                mna.AddBranchConstraint(branches[k], branches[j], -zMat[k, j]);
        }
    }

    /// <summary>
    /// brief-de-2 — stamps <c>F⁻¹</c> in its CASCADE form, never its S-matrix. The inverse of an ordinary fixture often has no
    /// S-matrix (a series 100 Ω in 50 Ω has det S = 0, and the series −100 Ω that undoes it shorts the two reference terminations
    /// into each other); its cascade matrix needs only the fixture to transmit from one side to the other
    /// (<see cref="NetworkInverse.TryInverseCascade"/>).
    ///
    /// <para>One branch current per port, flowing from the port node into the block, exactly as the SnP stamp has, so every
    /// reader of <see cref="PortBranchIndices"/> works. With the power waves of <see cref="IdealSBlockModel.StampWaveConstraints"/>,
    /// <c>a = (v + Z0·i)/√Re Z0</c> and <c>b = (v − Z0*·i)/√Re Z0</c>, the 2K rows are</para>
    /// <code>
    ///   row r &lt; K :   b_r       − Σ_j T[r, j]·a_(K+j) − Σ_j T[r, K+j]·b_(K+j) = 0
    ///   row r ≥ K :   a_(r−K)   − Σ_j T[r, j]·a_(K+j) − Σ_j T[r, K+j]·b_(K+j) = 0
    /// </code>
    /// <para>which is <c>[b1; a1] = T·[a2; b2]</c>. Every port shares the file's one reference impedance, so the common
    /// 1/√Re Z0 is left out. Row r is given port r's branch: each row then carries a nonzero coefficient on its own branch
    /// for a through-like block, which is what a de-embedding fixture is.</para>
    /// </summary>
    private void StampInverse(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        var snp    = LoadSnp(c);
        var interp = LoadInterpolator(c);
        double hz  = omega / (2.0 * Math.PI);
        var sMat   = interp.Evaluate(hz);

        if (!NetworkInverse.TryInverseCascade(sMat, out var t, out var why))
        {
            string at = hz == 0 ? "0 Hz" : $"{hz / 1e9:G6} GHz";
            string dc = hz == 0
                ? " At 0 Hz this usually means the network has no DC path through it (a series capacitor): apply the bias outside " +
                  "the part being de-embedded, or use a file whose lowest frequency still passes through."
                : "";
            throw new DeviceRefusalException(DeembedDiagnostics.CannotUndo(Who(c.InstancePath), Path.GetFileName(_filePath), at, why!, dc));
        }

        int n = _portCount, k = n / 2;
        int refNode = c.ReferenceNode;
        Complex z0 = snp.Z0;
        Complex fwd  = z0;                                                 // a = v + Z0·i
        Complex back = z0.Imaginary == 0.0 ? z0 : Complex.Conjugate(z0);  // b = v − Z0*·i

        var br = new int[n];
        for (int p = 0; p < n; p++) { br[p] = mna.AddBranch(); PortBranchIndices[p] = br[p]; }
        for (int p = 0; p < n; p++) mna.AddBranchCurrent(br[p], c.Nodes[p], refNode);

        // Adds wA·a_p + wB·b_p to a row.
        void Wave(int row, int p, Complex wA, Complex wB)
        {
            Complex onV = wA + wB;
            if (onV != Complex.Zero)
            {
                mna.AddConstraint(row, c.Nodes[p], onV);
                mna.AddConstraint(row, refNode, -onV);   // dropped by the context when the reference is ground
            }
            Complex onI = wA * fwd - wB * back;
            if (onI != Complex.Zero) mna.AddBranchConstraint(row, br[p], onI);
        }

        for (int r = 0; r < n; r++)
        {
            int row = br[r];
            if (r < k) Wave(row, r, Complex.Zero, Complex.One);       // b_r
            else       Wave(row, r - k, Complex.One, Complex.Zero);   // a_(r−K)
            for (int j = 0; j < k; j++)
            {
                if (t[r, j] != Complex.Zero)     Wave(row, k + j, -t[r, j], Complex.Zero);
                if (t[r, k + j] != Complex.Zero) Wave(row, k + j, Complex.Zero, -t[r, k + j]);
            }
        }
    }

    /// <summary>
    /// The S-parameters <see cref="Stamp"/> stamps at <paramref name="hz"/>: the file's, interpolated (the splines were fitted
    /// once, see <see cref="LoadInterpolator"/>; this is the evaluation only), with the instance's entry offsets applied
    /// (brief-sens-2; the same instance back when there are none). Not a Deembed's, which stamps the inverse.
    /// </summary>
    public NumFlat.Mat<Complex> SAt(ElaboratedComponent c, double hz)
        => SnpPerturbation.Apply(LoadInterpolator(c).Evaluate(hz), Offsets, hz);

    /// <summary>
    /// <see cref="SAt"/>, real at 0 Hz. A file that starts above 0 Hz answers DC with its lowest row, whose imaginary parts are
    /// that frequency's reactances and mean nothing at DC. They have to go HERE, in S: the DC solver keeps the real part of the
    /// matrix it is handed, and the real part of a Z is not the Z of the real part of S. A through with no path to ground has a Z
    /// of nearly pure, enormous reactance, so what was left of it was rounding, and it leaked milliamps to ground.
    /// </summary>
    private NumFlat.Mat<Complex> StampedS(ElaboratedComponent c, double hz)
    {
        var s = SAt(c, hz);
        if (hz != 0) return s;
        var re = new NumFlat.Mat<Complex>(s.RowCount, s.ColCount);
        for (int i = 0; i < s.RowCount; i++)
            for (int j = 0; j < s.ColCount; j++) re[i, j] = s[i, j].Real;
        return re;
    }

    // ── Noise data, for the S-parameter noise analysis ───────────────────────

    private (double Hz, TwoPortNoise Noise)[]? _noise;

    /// <summary>
    /// The file's two-port noise rows as noise parameters, in frequency order: Fmin as a factor, Rn in ohms (the file's
    /// normalised rn times R), and Γopt and Rn referenced to the option line's R = Re Z0, which <see cref="TwoPortNoise.R"/>
    /// carries. Empty when the block states none: not a two-port, a file with no noise block, or a Deembed — the network
    /// that undoes a noisy fixture would need the fixture's noise taken away, which no noise source can do.
    /// </summary>
    public IReadOnlyList<(double Hz, TwoPortNoise Noise)> NoiseData(ElaboratedComponent c)
    {
        if (_noise is not null) return _noise;
        if (Inverse || _portCount != 2) return _noise = [];
        var snp = LoadSnp(c);
        double r = snp.Z0.Real;
        return _noise = [.. snp.NoiseParameters.OrderBy(p => p.FrequencyHz).Select(p =>
            (p.FrequencyHz, new TwoPortNoise(Math.Pow(10, p.NFminDb / 10), p.GammaOpt, p.RnNormalized * r, r)))];
    }

    /// <summary>
    /// The noise parameters at <paramref name="hz"/>: linear between rows in Fmin (as a factor), Re Γopt, Im Γopt and Rn,
    /// exact at a row, and the end row held outside them. Null when <see cref="NoiseData"/> is empty.
    /// </summary>
    public TwoPortNoise? NoiseAt(ElaboratedComponent c, double hz)
    {
        var rows = NoiseData(c);
        if (rows.Count == 0) return null;
        if (hz <= rows[0].Hz) return rows[0].Noise;
        if (hz >= rows[^1].Hz) return rows[^1].Noise;
        int k = 1;
        while (rows[k].Hz < hz) k++;
        var (f0, a) = rows[k - 1];
        var (f1, b) = rows[k];
        double t = (hz - f0) / (f1 - f0), u = 1 - t;   // u·a + t·b is exactly b at t = 1
        return new TwoPortNoise(u * a.Fmin + t * b.Fmin, u * a.GammaOpt + t * b.GammaOpt, u * a.Rn + t * b.Rn, a.R);
    }

    /// <summary>Designer round 32 — the |Z|/|Z0| above which a block is stamped as its S rather than its Z: an (I − S) that
    /// close to singular (a series-measured part, an open) makes the Z stamp rounding noise.</summary>
    internal const double IllConditionedZOverZ0 = 1e6;

    /// <summary>
    /// brief-pch-8b R-pch8b-4 — how <see cref="Stamp"/> writes this block at <paramref name="hz"/> (signed, as Stamp is given it): as its
    /// waves (rows 2b − 2S·a, <c>true</c>) or as its Z (rows v − Z·i), with the S it stamps and its reference. A Propagation Channel
    /// receiving into the block adds its received wave to those rows in the same form, so the block's own stamp is not touched.
    /// </summary>
    public bool StampsAsWaves(ElaboratedComponent c, double hz, out NumFlat.Mat<Complex> s, out Complex z0)
    {
        var snp = LoadSnp(c);
        s = StampedS(c, hz);
        z0 = snp.Z0;
        var z = RFNetwork.SToZ(s, snp.Z0);
        return !AllFinite(z) || MaxMagnitude(z) > IllConditionedZOverZ0 * snp.Z0.Magnitude;
    }

    private static double MaxMagnitude(NumFlat.Mat<Complex> m)
    {
        double max = 0;
        for (int i = 0; i < m.RowCount; i++)
            for (int j = 0; j < m.ColCount; j++)
                max = Math.Max(max, m[i, j].Magnitude);
        return max;
    }

    private static bool AllFinite(NumFlat.Mat<Complex> m)
    {
        for (int i = 0; i < m.RowCount; i++)
            for (int j = 0; j < m.ColCount; j++)
                if (!double.IsFinite(m[i, j].Real) || !double.IsFinite(m[i, j].Imaginary)) return false;
        return true;
    }
}

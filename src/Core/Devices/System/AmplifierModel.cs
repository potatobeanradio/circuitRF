using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using CircuitRF.Diagnostics;
using RfCore.Data;

namespace CircuitRF.Core.Devices;

/// <summary>Which port a stated <c>IP3</c> is referred to — brief-sys-5's decision D5.</summary>
public enum Ip3Reference
{
    /// <summary>The number is an IIP3: it is the intercept at the amplifier's own input port.</summary>
    Input,

    /// <summary>
    /// The number is an OIP3, the form a power-amplifier datasheet quotes, and the model converts it
    /// with <c>IIP3 = OIP3 − Gain</c>.
    /// </summary>
    Output,
}

/// <summary>
/// The ideal power amplifier: a two-port that makes a signal bigger and distorts it, and does
/// nothing else. Gain, return loss, reverse isolation, a third-order intercept — and <b>no DC power
/// consumption</b>, which is the owner's specification for it. There is no bias pin, no supply
/// parameter, no efficiency, no PAE and no thermal node; a component with those would be competing
/// with the FET models, which is the wrong tool for a system block diagram.
///
/// <para>Two ports, four nets, <c>[in+, in−, out+, out−]</c> — the 2N-net ± pair convention every
/// block in this family uses. The single-ended schematic tile ties each port's − net to ground at
/// extraction.</para>
///
/// <para><b>Its S-matrix, in full:</b></para>
/// <code>
///   S21 = 10^(Gain/20)               a gain is what the part is FOR, so it never snaps
///   S11 = 10^(−RLin/20)              0 exactly at RLin ≥ 150 dB — the default 200 means MATCHED
///   S22 = 10^(−RLout/20)             likewise
///   S12 = 10^(−S12/20)               0 exactly at S12 ≥ 150 dB — the default 200 means UNILATERAL
/// </code>
///
/// <para><b>Unilateral by default, and that is what makes it unconditionally stable.</b> With
/// <c>S12 = 0</c> the reverse path is ABSENT rather than small: no entry is stamped, no signal
/// returns from the load to the input, and no mismatch anywhere in the circuit can start an
/// oscillation. Setting <c>S12</c> to a finite number is what makes stability a question at all —
/// it is the parameter that creates a loop, and a loop with <c>|S12·S21| ≥ (1+S11)(1+S22)</c> has
/// no admittance form, which the constructor refuses BY NAME when a nonlinearity is also asked for
/// (see below). An amplifier left unilateral cannot reach that state.</para>
///
/// <para><b>Two things fall out of the form rather than being parameters, and a user should be told
/// rather than left to discover them.</b></para>
/// <list type="bullet">
/// <item><description><b>P1dB is not adjustable independently of the intercept.</b> An ideal
/// amplifier has ONE nonlinearity, and the compression point is that nonlinearity's own value:
/// <c>IIP3 − 8.9625 dB</c>, input-referred. (brief-sys-5 says 9.6 dB; 9.6357 dB is the textbook
/// CUBIC's value, and tanh's is 0.67 dB away from it — see <see cref="ThirdOrderLimiter"/>, where
/// both are derived.) A separate <c>P1dB</c> or <c>Psat</c> knob would be a second control over one
/// curve, which is how a model stops being falsifiable. A user who has the curve itself states it instead, with
/// <c>Model</c> (Rapp, Saleh or a table, <see cref="AmAmCurve"/>), and then the intercept is not read at all: still one
/// nonlinearity, one control.</description></item>
/// <item><description><b>There is gain at DC.</b> A memoryless block with a flat gain has it at
/// every frequency, ω = 0 included, and that is what makes the HB DC harmonic well behaved rather
/// than a special case. A design that needs the DC path broken should place a series capacitor,
/// exactly as hardware does.</description></item>
/// </list>
///
/// <para><b>The linear half is the family's wave-constraint stamp</b> (<see cref="IdealSBlockModel"/>),
/// so an amplifier with <c>IP3</c> left at its default is an ordinary <see cref="ModelKind.Linear"/>
/// block: it costs nothing in the HB nonlinear partition and it creates NOTHING — the "ideal is
/// exactly linear" gate asserts the absence of harmonics, not their smallness, and absence is only
/// available on this path.</para>
///
/// <para><b>The nonlinear half is the same S written as an admittance</b>, with the limiter on the
/// forward transfer only:</para>
/// <code>
///   i_in  = Y11·v_in + Y12·v_out
///   i_out = Y21·ψ(v_in) + Y22·v_out ,      ψ(x) = Vsat·tanh(x/Vsat)
/// </code>
/// <para>which is brief-sys-5's own "the input is a resistance, the output is a source behind Zout"
/// written for the general S: with <c>S11 = S22 = S12 = 0</c> the four entries reduce to exactly
/// <c>Y11 = 1/Zin</c>, <c>Y12 = 0</c>, <c>Y22 = 1/Zout</c> and <c>Y21 = −G/Zout</c> with
/// <c>G = 2·√(10^(Gain/10)·Zout/Zin)</c>, the brief's voltage gain. Only the forward term is
/// limited: the input really is a resistance, and it stays one at every drive.</para>
///
/// <para><b>Why the general S and not those four terms literally.</b> Because the four terms are
/// only correct when the amplifier is matched, and the return losses are parameters. A Thevenin
/// source of <c>G·ψ(v_in)</c> behind a resistance chosen to give <c>S11</c> and <c>S22</c> delivers
/// <c>|S21| = √(10^(Gain/10))·(1 + S11)·(1 − S22)</c> — so typing a 10 dB input return loss on a
/// 20 dB amplifier would silently make it a 22.4 dB amplifier, and a 10 dB OUTPUT return loss would
/// make it 17.3 dB. Neither is what the user typed, and a datasheet states gain and return loss as
/// independent measurements. Deriving Y from the S the parameters name makes all four entries
/// exactly the numbers on the netlist line, at every combination.</para>
///
/// <para><b>And the intercept is referred to AVAILABLE input power</b>, which is what a datasheet
/// means by IIP3, so <c>Vsat</c> carries the same correction: the port voltage at a given available
/// power is <c>(1 + S11)</c> times its matched value, and the factor is exactly 1 at the default
/// return loss. It is exact for the unilateral amplifier at any <c>RLin</c>; with a reverse path
/// turned on, the input voltage also depends on what the load reflects, and no memoryless
/// coefficient can carry that.</para>
/// </summary>
public sealed class AmplifierModel : IdealSBlockModel
{
    /// <summary>
    /// At or above this stated <c>IP3</c> (dBm) the forward path is left EXACTLY linear: no limiter,
    /// no nonlinear partition, <see cref="ModelKind.Linear"/>.
    ///
    /// <para>190 rather than the mixer's 90 because the sentinel differs — this component's default
    /// is 200 dBm, and the family's rule is that "off" begins 10 dB inside the default, which is
    /// nobody's real number either way. The test is applied to the number the user TYPED, before
    /// <see cref="Ip3Reference"/> is applied, so <c>IP3 = 200</c> means ideal whichever port it is
    /// referred to.</para>
    /// </summary>
    private const double InterceptOffDbm = 190.0;

    private readonly Complex _s11, _s12, _s21, _s22;
    private readonly double  _vsat;              // forward soft-limit scale, volts (0 = exactly linear)
    private readonly AmAmShaper? _shape;         // the forward law of a Model other than IP3, or null
    private readonly double[,] _y = new double[2, 2];
    private bool _degenerate;   // set once, by the BuildAdmittance the constructor calls

    /// <param name="gainDb">Small-signal power gain, input port to output port, dB.</param>
    /// <param name="ip3Dbm">
    /// Third-order intercept, dBm, referred to <paramref name="ip3Ref"/>. At or above 190 dBm the
    /// amplifier is exactly linear and never compresses.
    /// </param>
    /// <param name="ip3Ref">Whether <paramref name="ip3Dbm"/> is an IIP3 or an OIP3.</param>
    /// <param name="zIn">The impedance the input port PRESENTS, ohms. May be complex only while the
    /// amplifier is LINEAR (<c>IP3</c> at 200) — see <see cref="IdealSBlockModel.RefuseComplexZ0"/>,
    /// and note that the tile's own default IP3 is 40 dBm, so a freshly placed Amp is not.</param>
    /// <param name="zOut">The impedance the output port PRESENTS, ohms; the same restriction.</param>
    /// <param name="rlInDb">Input return loss; ≥ 150 dB means exactly matched.</param>
    /// <param name="rlOutDb">Output return loss; ≥ 150 dB means exactly matched.</param>
    /// <param name="s12Db">Reverse isolation; ≥ 150 dB means unilateral, and no entry is stamped.</param>
    /// <param name="noise">The noise specification (<c>NF</c>, <c>NFopt</c>, <c>Rn</c>, <c>Gopt</c>), or null: a noiseless
    /// amplifier, as one with no <c>NF=</c> has always been. See <see cref="AmplifierNoiseSpec"/>.</param>
    /// <param name="compression">The compression law of a <c>Model</c> other than IP3 (<see cref="AmAmCurve"/>), which
    /// then replaces the intercept's tanh; null: the IP3 law, exactly as before.</param>
    public AmplifierModel(double gainDb, double ip3Dbm, Ip3Reference ip3Ref,
                          Complex zIn, Complex zOut,
                          double rlInDb, double rlOutDb, double s12Db,
                          AmplifierNoiseSpec? noise = null, AmAmCurve? compression = null)
        // CONJUGATED, exactly as FilterModel's are and for the same reason: Zin/Zout name what the
        // port PRESENTS, and the stamp works in the reference impedance. A real pair is unchanged.
        : base([Complex.Conjugate(zIn), Complex.Conjugate(zOut)])
    {
        // A gain is not a suppression and never snaps to zero: an amplifier set to −200 dB is a
        // 200 dB pad, and stamping it as one is the honest answer. The other three ARE suppressions.
        _s21 = new Complex(Math.Pow(10.0, gainDb / 20.0), 0);
        _s11 = new Complex(SuppressedAmplitude(rlInDb),   0);
        _s22 = new Complex(SuppressedAmplitude(rlOutDb),  0);
        _s12 = new Complex(SuppressedAmplitude(s12Db),    0);

        if (compression is not null)
        {
            RefuseComplexZ0($"compression (Model={compression.Model})");
            // Volts at the input port for 0 dBm available, with the same (1 + S11) the intercept's Vsat carries.
            _shape = new AmAmShaper(compression, Math.Sqrt(2.0 * 1e-3 * Z0Of(0).Real) * (1.0 + _s11.Real));
        }
        else if (ip3Dbm < InterceptOffDbm)
        {
            // The compression below is a real i = f(v) built from a real admittance matrix, which a
            // complex reference impedance would make complex. Refused by name, here, where the
            // instance can be named — and NOT on the linear path, whose wave stamp takes any Z0.
            RefuseComplexZ0("compression (a finite IP3)");

            // D5: ONE intercept field plus a reference, because OIP3 = IIP3 + Gain is an identity
            // and two independent fields can be made to contradict each other. The limiter acts on
            // the INPUT-referred signal, so the conversion happens here, once.
            double iip3Dbm = ip3Ref == Ip3Reference.Output ? ip3Dbm - gainDb : ip3Dbm;

            // (1 + S11) refers the intercept to AVAILABLE input power rather than to the port
            // voltage — exactly 1 at the default return loss. See the class remarks.
            _vsat = ThirdOrderLimiter.SaturationVolts(iip3Dbm, Z0Of(0).Real) * (1.0 + _s11.Real);
        }

        BuildAdmittance();

        if (noise is { IsStated: true })
        {
            NoiseSpec  = noise;
            NoiseParameters = noise.Resolve(zIn);
        }
    }

    /// <summary>What the instance line stated about noise, or null when it stated nothing (a noiseless amplifier).</summary>
    public AmplifierNoiseSpec? NoiseSpec { get; }

    /// <summary>
    /// The amplifier's four noise parameters, or null when it has none: <see cref="AmplifierNoiseSpec.Resolve"/> of what the
    /// line stated, Γopt referenced to <c>Re Zin</c>. The block's noise is exactly a two-port with these parameters, all of
    /// it referred to the input; the S-parameter noise analysis turns them into port currents through the block's own Y.
    /// </summary>
    public TwoPortNoise? NoiseParameters { get; }

    /// <summary>
    /// Whether the block has an admittance matrix, which its noise currents are written through. False only when the
    /// reverse loop gain is unity (<c>(1+S11)(1+S22) = S12·S21</c>) — an oscillator, which the linear stamp still takes.
    /// </summary>
    public bool HasAdmittance => !_degenerate;

    /// <summary>
    /// The forward soft-limit scale in volts, or 0 when the forward path is exactly linear.
    /// Diagnostic only: no gate reads a level back out of it.
    /// </summary>
    public double SaturationVolts => _vsat;

    /// <inheritdoc/>
    protected override bool PortParameterIsPresentedImpedance => true;

    /// <inheritdoc/>
    protected override bool HasOwnNonlinearity => Compresses;

    private bool Compresses => _vsat > 0.0 || _shape is not null;

    /// <summary>Unilateral, so the two ports are NOT interchangeable and are named rather than numbered.</summary>
    public override string[] TerminalNames => ["in+", "in-", "out+", "out-"];

    /// <summary>The forward gain is a dependent source: an ideal amplifier IS one
    /// (brief-wsprobe-6 §3).</summary>
    public override Activity Activity => Activity.ActiveExact;

    /// <inheritdoc/>
    public override string? PassivationNote =>
        "forward gain → 0; matched terminations and the reverse isolation kept";

    /// <summary>
    /// Forward gain → 0. What is left is what the block's other three entries already say — matched
    /// terminations at both ports and the reverse isolation, kept — so the passivated block is an
    /// attenuator in the reverse direction and nothing in the forward one, whose <c>σ_max</c> is
    /// <c>|S12| ≤ 1</c>.
    /// </summary>
    protected override void PassivateS(Complex[,] s) => s[1, 0] = Complex.Zero;

    /// <summary>
    /// The compressing amplifier's own dependent source, in the linearised block: the forward
    /// transfer <c>∂I_out/∂V_in</c>. The reverse term <c>∂I_in/∂V_out</c> is the isolation and stays,
    /// exactly as <c>S12</c> does above.
    /// </summary>
    public override IReadOnlyList<(int P, int Q)> ControlledConductances => [(1, 0)];

    protected override void FillS(double omega, Complex[,] s)
    {
        s[0, 0] = _s11;  s[0, 1] = _s12;
        s[1, 0] = _s21;  s[1, 1] = _s22;
    }

    /// <summary>
    /// <c>Y = G·(I + S)⁻¹·(I − S)·G</c> with <c>G = diag(1/√Z0)</c>, written out for the 2×2 real
    /// case — the same identity <see cref="PimOverlay"/> inverts numerically, done in closed form
    /// here because a two-port has one.
    ///
    /// <para>The ONE refusal: <c>det(I + S) = (1+S11)(1+S22) − S12·S21</c> vanishes when the reverse
    /// loop gain reaches unity, and a component with no Y cannot be written as the memoryless
    /// <c>i = f(v)</c> that every nonlinearity in this repository is. It is raised HERE, naming the
    /// parameters that caused it, rather than as a NaN inside a Newton iteration where nothing on
    /// the stack could say which instance it was. Note where it is NOT raised: the LINEAR amplifier
    /// stamps the definition of S and has no such degeneracy, so the same numbers run perfectly well
    /// with <c>IP3</c> at its default — which is the honest answer, because an oscillator has a
    /// small-signal S-matrix and does not have a memoryless large-signal one.</para>
    /// </summary>
    private void BuildAdmittance()
    {
        double s11 = _s11.Real, s12 = _s12.Real, s21 = _s21.Real, s22 = _s22.Real;

        double det   = (1.0 + s11) * (1.0 + s22) - s12 * s21;
        double scale = Math.Max(1.0, Math.Max(Math.Abs(s12 * s21), (1.0 + s11) * (1.0 + s22)));
        if (Math.Abs(det) <= 1e-12 * scale)
        {
            _degenerate = true;
            if (Compresses) RefuseNoAdmittanceForm();
            return;                                  // linear: the wave stamp needs no Y at all
        }

        // The normalised admittance ỹ = (I + S)⁻¹(I − S), then de-normalised by 1/√(Z0p·Z0q).
        double y11 = ((1.0 - s11) * (1.0 + s22) + s12 * s21) / det;
        double y12 = -2.0 * s12 / det;
        double y21 = -2.0 * s21 / det;
        double y22 = ((1.0 + s11) * (1.0 - s22) + s12 * s21) / det;

        // .Real is exact rather than lossy here: a complex reference impedance is refused above
        // before _vsat is set, and this matrix is read only on the nonlinear path.
        double zi = Z0Of(0).Real, zo = Z0Of(1).Real, zm = Math.Sqrt(zi * zo);
        _y[0, 0] = y11 / zi;  _y[0, 1] = y12 / zm;
        _y[1, 0] = y21 / zm;  _y[1, 1] = y22 / zo;
    }

    /// <inheritdoc/>
    public override NonlinearResult Evaluate(in PortVoltages v)
    {
        var i  = new double[2];
        var q  = new double[2];
        var dg = new double[2, 2];
        var dc = new double[2, 2];
        EvaluateInto(v, i, q, dg, dc);
        return new NonlinearResult(i, q, dg, dc);
    }

    /// <inheritdoc/>
    public override bool PrefersGridEvaluate => Compresses;

    /// <inheritdoc/>
    protected override bool HasEvaluateInto => Compresses;

    /// <summary>
    /// The refusal, in one place because it is raised from two: at construction when a nonlinearity
    /// was asked for, and from <see cref="EvaluateInto"/> if a caller ever evaluates a LINEAR
    /// amplifier in this state — which no engine does, since a linear block goes through
    /// <see cref="IdealSBlockModel.Stamp"/> and never through <c>Evaluate</c> at all.
    /// </summary>
    [DoesNotReturn]
    private static void RefuseNoAdmittanceForm()
        => throw new InvalidOperationException(
            "Amp: this amplifier's reverse path closes a loop with unity gain, so it has no "
          + "admittance matrix and its compression cannot be written down - (1+S11)(1+S22) is "
          + "exactly S12*S21. That is an oscillator, not an amplifier. Raise S12 (200 dB, the "
          + "default, means unilateral and unconditionally stable), or lower Gain, or set IP3 "
          + "to 200 to keep the amplifier linear, where the same numbers stamp without trouble.");

    /// <inheritdoc/>
    protected override void EvaluateInto(in PortVoltages v, double[] i, double[] q, double[,] dg, double[,] dc)
    {
        if (_degenerate) RefuseNoAdmittanceForm();

        double vin = v[0], vout = v[1];
        double u, du;
        if (_shape is null) ThirdOrderLimiter.Apply(_vsat, vin, out u, out du);
        else _shape.Apply(vin, out u, out du);

        i[0] = _y[0, 0] * vin + _y[0, 1] * vout;
        i[1] = _y[1, 0] * u   + _y[1, 1] * vout;

        // Purely conductive — an ideal amplifier stores no charge, so it is frequency-flat at every
        // harmonic the solver retains, DC included.
        q[0] = q[1] = 0.0;

        dg[0, 0] = _y[0, 0];       dg[0, 1] = _y[0, 1];
        dg[1, 0] = _y[1, 0] * du;  dg[1, 1] = _y[1, 1];

        dc[0, 0] = dc[0, 1] = dc[1, 0] = dc[1, 1] = 0.0;
    }
}

/// <summary>
/// An amplifier's noise as its instance line states it (brief NZ-3). <c>NF</c> alone is the datasheet number: the noise
/// figure when the block is driven from a source equal to its own <c>Zin</c>, at T0. <c>NFopt</c>, <c>Rn</c> and
/// <c>Gopt</c> add the rest of the four noise parameters, for a block whose noise match is not its power match.
///
/// <para><b>NF alone is one input noise wave.</b> A wave of temperature <c>Te = T0·(F − 1)</c> entering port 1,
/// uncorrelated with anything, and nothing at port 2. From a source Zs its noise factor is
/// <c>F(Zs) = 1 + (Te/T0)·|Zs − Zin|² / (4·Re Zs·Re Zin) + Te/T0</c>, written as noise parameters: <c>Fmin = F</c>,
/// <c>Zopt = Zin</c>, and <c>Rn = (F − 1)·|Zin|² / (4·Re Zin)</c> — the correlation of the input noise voltage and current
/// is then complete (det C_A = 0), which is what one wave is. The NF comes back out of the analysis exactly, because at
/// <c>Zs = Zin</c> the mismatch term is zero.</para>
///
/// <para><b>The four-parameter form.</b> <c>Fmin = NFopt</c> (default NF); <c>Γopt = Gopt</c>, referenced to
/// <c>Re Zin</c> (default: the Γ of <c>Zin</c> itself, 0 for a real <c>Zin</c>); and <c>Rn</c>, when it is not stated:
/// with NF and NFopt both stated and a Γopt away from <c>Zin</c>, the Rn that makes the noise factor at <c>Zs = Zin</c>
/// equal NF; otherwise the one-wave value above, at <c>Fmin</c>. A set that describes no physical two-port
/// (<c>Fmin − 1 &gt; 4·Rn·Re Yopt</c>) or that contradicts itself is refused by name.</para>
/// </summary>
/// <param name="NfDb">The noise figure at <c>Zs = Zin</c>, dB, or null.</param>
/// <param name="NfOptDb">The minimum noise figure, dB, or null.</param>
/// <param name="RnOhm">The equivalent noise resistance, Ω, or null.</param>
/// <param name="GammaOpt">The optimum source reflection referenced to <c>Re Zin</c>, or null.</param>
public sealed record AmplifierNoiseSpec(double? NfDb, double? NfOptDb, double? RnOhm, Complex? GammaOpt)
{
    /// <summary>Whether the line stated a noise figure at all: <c>NF</c> or <c>NFopt</c>. <c>Rn</c> or <c>Gopt</c> alone
    /// describe no noise and are refused rather than ignored.</summary>
    public bool IsStated => NfDb is not null || NfOptDb is not null;

    /// <summary>The four noise parameters for an amplifier whose input presents <paramref name="zIn"/>, Γopt referenced to
    /// <c>Re zIn</c>. Throws, naming the keys, on a set that is not physical.</summary>
    public TwoPortNoise Resolve(Complex zIn)
    {
        if (NfDb is < 0 || NfOptDb is < 0)
            throw new InvalidOperationException(AmplifierNoiseDiagnostics.BelowZero(NfDb, NfOptDb).Render());
        if (NfDb is { } nf0 && NfOptDb is { } opt0 && nf0 < opt0 - 1e-12)
            throw new InvalidOperationException(AmplifierNoiseDiagnostics.BelowMinimum(nf0, opt0).Render());

        double r     = zIn.Real;
        double fmin  = Math.Pow(10, (NfOptDb ?? NfDb!.Value) / 10);
        var    yIn   = 1 / zIn;
        var    yopt  = GammaOpt is { } g ? (1 - g) / (r * (1 + g)) : yIn;
        var    gamma = GammaOpt ?? (1 - r * yIn) / (1 + r * yIn);
        // The one-wave Rn at Fmin: 4·Rn·Re Yin = Fmin − 1.
        double oneWave = (fmin - 1) / (4 * yIn.Real);

        double rn;
        if (RnOhm is { } given) rn = given;
        else if (NfDb is { } nf && NfOptDb is not null && nf - NfOptDb.Value > 1e-12)
        {
            double mis = Sq(yIn - yopt);
            if (!(mis > 1e-24 * Sq(yIn)))
                throw new InvalidOperationException(AmplifierNoiseDiagnostics.NoMinimumPlace(nf, NfOptDb.Value).Render());
            rn = (Math.Pow(10, nf / 10) - fmin) * yIn.Real / mis;
        }
        else rn = oneWave;

        var p = new TwoPortNoise(fmin, gamma, rn, r);
        if (!NoiseMetrics.IsRealizable(p, 1e-9 * Math.Max(1, fmin - 1)))
            throw new InvalidOperationException(
                AmplifierNoiseDiagnostics.Unphysical(10 * Math.Log10(fmin), rn, gamma.ToString("G6", System.Globalization.CultureInfo.InvariantCulture)).Render());
        return p;
    }

    private static double Sq(Complex z) => z.Real * z.Real + z.Imaginary * z.Imaginary;
}

/// <summary>The Amp's compression law, its <c>Model</c> key. IP3 is the default and the tanh limiter it has always been.</summary>
public enum AmplifierCompressionModel { IP3, Rapp, Saleh, Table }

/// <summary>
/// An amplifier's AM-AM law for a <c>Model</c> other than IP3: the gain compression ΔG, dB (0 at small signal), against
/// the AVAILABLE input power, dBm — the single-tone curve a datasheet or a power sweep states. The block reproduces it
/// as its fundamental in every engine (<see cref="AmAmShaper"/>), so its P1dB and its saturation here are what a run
/// measures.
/// <code>
///   Rapp   ΔG = −(10/p)·log10(1 + 10^(p·(Pin − Psat_in)/10))     Psat_in = Psat − Gain (output saturation, input-referred)
///   Saleh  ΔG = −20·log10(1 + 10^((Pin − Ps)/10)),  Ps = Psat − Gain + 6.02 dB   (peak output Psat at Pin = Ps)
///   Table  ΔG = Pout(Pin) − Pin − G0, monotone cubic (Fritsch–Carlson) between rows; G0 the first row's gain,
///          linear below the first row and Pout held at the last row's above it
/// </code>
/// <para>Rapp is the solid-state law (C. Rapp, 1991), Saleh's the travelling-wave tube's (A. A. M. Saleh, 1981), both
/// written for the envelope. AM-PM is not modelled: the block is a memoryless real <c>i = f(v)</c>, which cannot turn
/// a phase with drive, so neither the keys nor a table's phase column exist.</para>
/// </summary>
public sealed class AmAmCurve
{
    private readonly Func<double, double> _dg;

    private AmAmCurve(AmplifierCompressionModel model, Func<double, double> dg, double topDbm, double iip3Dbm, double? tableGainDb)
    {
        Model = model; _dg = dg; TopDbm = topDbm; Iip3Dbm = iip3Dbm; TableGainDb = tableGainDb;
        Ip1dbDbm = OneDb();
    }

    public AmplifierCompressionModel Model { get; }

    /// <summary>The input power at which the law is saturated, dBm: its grid reaches 30 dB above it.</summary>
    internal double TopDbm { get; }

    /// <summary>The input-referred 1 dB compression point, dBm.</summary>
    public double Ip1dbDbm { get; }

    /// <summary>The small-signal input intercept, dBm, from the law's own third-order term; +∞ where it has none (Rapp
    /// with p ≠ 1, a table), so a cascade's intercept leaves it out.</summary>
    public double Iip3Dbm { get; }

    /// <summary>A table's small-signal gain (its first row's), dB, which the block's S21 then is; null for a closed form.</summary>
    public double? TableGainDb { get; }

    /// <summary>
    /// The law an Amp's keys name, or null for IP3 (blank included): Rapp and Saleh at <paramref name="psatDbm"/>
    /// (output) with Rapp's <paramref name="smooth"/> (default 2), Table from <paramref name="file"/> (resolved). Throws a
    /// coded <see cref="ParameterRefusalException"/> naming what is missing or wrong. One reading for the block and the
    /// chain budget.
    /// </summary>
    public static AmAmCurve? Of(string model, double gainDb, double? psatDbm, double? smooth, string? file)
    {
        model = model.Trim();
        if (model.Length == 0) return null;
        if (!Enum.TryParse<AmplifierCompressionModel>(model, ignoreCase: true, out var law) || !char.IsLetter(model[0]))
            throw new ParameterRefusalException(AmplifierCompressionDiagnostics.UnknownModel(model));
        switch (law)
        {
            case AmplifierCompressionModel.IP3: return null;
            case AmplifierCompressionModel.Table:
                return string.IsNullOrWhiteSpace(file)
                    ? throw new ParameterRefusalException(AmplifierCompressionDiagnostics.NoFile())
                    : AmplifierTable.Read(file.Trim());
        }
        if (psatDbm is not { } psat || !double.IsFinite(psat))
            throw new ParameterRefusalException(AmplifierCompressionDiagnostics.NoPsat(law.ToString()));
        if (law == AmplifierCompressionModel.Saleh) return Saleh(psat - gainDb);
        double p = smooth ?? 2.0;
        return p > 0 && double.IsFinite(p) ? Rapp(psat - gainDb, p) : throw new ParameterRefusalException(AmplifierCompressionDiagnostics.BadSmooth(p));
    }

    /// <summary>ΔG at an available input power, dB.</summary>
    public double CompressionDb(double pinDbm) => _dg(pinDbm);

    /// <summary>log10(1 + 10^z) without overflow.</summary>
    private static double Log1p10(double z) => z > 0 ? z + Math.Log10(1 + Math.Pow(10, -z)) : Math.Log10(1 + Math.Pow(10, z));

    /// <summary>Rapp: <paramref name="psatInDbm"/> the output saturation referred to the input (Psat − Gain), p the
    /// smoothness. IIP3 is Psat_in + 3.01 dB at p = 1 and none otherwise.</summary>
    public static AmAmCurve Rapp(double psatInDbm, double p)
        => new(AmplifierCompressionModel.Rapp, pin => -10 / p * Log1p10(p * (pin - psatInDbm) / 10), psatInDbm,
               p == 1 ? psatInDbm + 10 * Math.Log10(2) : double.PositiveInfinity, null);

    /// <summary>Saleh with its peak output at Psat: <paramref name="psatInDbm"/> = Psat − Gain. A(r) = r/(1 + r²/rs²),
    /// rs at Psat_in + 6.02 dB, which is also its IIP3.</summary>
    public static AmAmCurve Saleh(double psatInDbm)
    {
        double ps = psatInDbm + 20 * Math.Log10(2);
        return new(AmplifierCompressionModel.Saleh, pin => -20 * Log1p10((pin - ps) / 10), ps, ps, null);
    }

    /// <summary>A table: Pin in dBm, strictly increasing, and Pout in dBm at each.</summary>
    public static AmAmCurve Table(double[] pinDbm, double[] poutDbm)
    {
        double g0 = poutDbm[0] - pinDbm[0], lo = pinDbm[0], hi = pinDbm[^1];
        // Sampled once on a fine grid, so the curve is read in O(1) as the shaper's grid is built.
        const double step = 0.005;
        int n = (int)Math.Ceiling((hi - lo) / step) + 1;
        var dg = new double[n];
        for (int k = 0; k < n; k++)
        {
            double p = Math.Min(lo + k * step, hi);
            dg[k] = Microstrip.MicrostripMiterBend.Pchip(pinDbm, poutDbm, p) - p - g0;
        }
        double last = poutDbm[^1] - g0;
        double Dg(double p)
        {
            if (!(p > lo)) return 0;
            if (p >= hi) return last - p;
            double t = (p - lo) / step;
            int k = Math.Min((int)t, n - 2);
            return dg[k] + (t - k) * (dg[k + 1] - dg[k]);
        }
        return new(AmplifierCompressionModel.Table, Dg, hi, double.PositiveInfinity, g0);
    }

    /// <summary>The first input power, from small signal up, at which ΔG reaches −1 dB.</summary>
    private double OneDb()
    {
        double a = TopDbm - 200, b = a;
        while (_dg(b) > -1)
        {
            a = b; b += 0.25;
            if (b > TopDbm + 200) return double.PositiveInfinity;
        }
        for (int i = 0; i < 60; i++)
        {
            double m = 0.5 * (a + b);
            if (_dg(m) > -1) a = m; else b = m;
        }
        return 0.5 * (a + b);
    }
}

/// <summary>
/// The memoryless odd waveshaper f whose single-tone fundamental is an <see cref="AmAmCurve"/>'s, so that harmonic
/// balance, envelope and transient all see the law's own AM-AM rather than the law applied to the instantaneous voltage
/// (a hard clip at V, for one, has a fundamental 4/π·V, 2.1 dB above it).
/// <para>The fundamental of f at amplitude r is <c>A(r) = (4/(π·r))·∫₀ʳ f(x)·x/√(r² − x²) dx</c>, an Abel equation, whose
/// inverse is <c>f(x) = ∫₀^(π/2) sin²φ · B(x·sinφ) dφ</c> with <c>B(u) = A(u) + u·A′(u)/2</c> (it returns x for A = r and
/// (4/3)·k·x³ for A = k·r³). It is tabulated with its slope on a grid uniform in log x, from 100 dB below saturation
/// (where every law is linear to well inside a part in 10⁹) to 30 dB above it, 0.064 dB apart, and read between nodes as
/// a cubic Hermite in log x, so u and du/dx are consistent; below the grid f is its own small-signal slope, above it f
/// is held.</para>
/// </summary>
internal sealed class AmAmShaper
{
    private const int N = 2048, M = 64;
    private readonly double _xLo, _xHi, _t0, _dt, _slope0;
    private readonly double[] _f = new double[N], _g = new double[N];   // f and df/d(ln x) at each node

    /// <param name="v0">Port volts at 0 dBm available input power.</param>
    public AmAmShaper(AmAmCurve law, double v0)
    {
        _xLo = v0 * Math.Pow(10, (law.TopDbm - 100) / 20);
        _xHi = v0 * Math.Pow(10, (law.TopDbm + 30) / 20);
        _t0 = Math.Log(_xLo);
        _dt = (Math.Log(_xHi) - _t0) / (N - 1);
        // A(u) = u·10^(ΔG/20) and A′ = 10^(ΔG/20)·(1 + ΔG′), ΔG′ in dB per dB, so B = A·(3 + ΔG′)/2.
        double B(double u)
        {
            if (!(u > 0)) return 0;
            double p = 20 * Math.Log10(u / v0), e = 1e-4;
            double slope = (law.CompressionDb(p + e) - law.CompressionDb(p - e)) / (2 * e);
            return u * Math.Pow(10, law.CompressionDb(p) / 20) * (3 + slope) / 2;
        }
        // The midpoint rule in φ: the integrand's odd derivatives vanish at π/2 and its first at 0, so it is O(h⁴).
        double F(double x)
        {
            double sum = 0;
            for (int k = 0; k < M; k++)
            {
                double s = Math.Sin((k + 0.5) * Math.PI / (2 * M));
                sum += s * s * B(x * s);
            }
            return sum * Math.PI / (2 * M);
        }
        const double eta = 1e-5;
        for (int j = 0; j < N; j++)
        {
            double x = Math.Exp(_t0 + j * _dt);
            _f[j] = F(x);
            _g[j] = (F(x * (1 + eta)) - F(x * (1 - eta))) / (2 * eta);
        }
        _slope0 = _f[0] / _xLo;
    }

    public void Apply(double x, out double u, out double du)
    {
        double a = Math.Abs(x);
        if (a < _xLo) { u = _slope0 * x; du = _slope0; return; }
        if (a >= _xHi) { u = Math.Sign(x) * _f[N - 1]; du = 0; return; }
        double t = (Math.Log(a) - _t0) / _dt;
        int j = Math.Min((int)t, N - 2);
        double s = t - j, f0 = _f[j], f1 = _f[j + 1], g0 = _g[j] * _dt, g1 = _g[j + 1] * _dt;
        double v = (1 + 2 * s) * (1 - s) * (1 - s) * f0 + s * (1 - s) * (1 - s) * g0 + s * s * (3 - 2 * s) * f1 + s * s * (s - 1) * g1;
        double dv = (6 * s * s - 6 * s) * (f0 - f1) + (3 * s * s - 4 * s + 1) * g0 + (3 * s * s - 2 * s) * g1;   // per unit of s
        du = dv / _dt / a;
        u = x < 0 ? -v : v;
    }
}

/// <summary>
/// An Amp's <c>File</c> for <c>Model=Table</c>: a text table, one row a line, comma- or white-space-separated, '#'
/// starting a comment. The first row names the columns: <c>Pin</c> and one of <c>Pout</c> or <c>Gain</c>, a unit in
/// brackets or parentheses allowed (<c>Pin [dBm], Gain [dB]</c>). Pin in dBm, strictly increasing, two rows at least.
/// </summary>
public static class AmplifierTable
{
    public static AmAmCurve Read(string path)
    {
        Diagnostic Bad(string why) => AmplifierCompressionDiagnostics.BadTable(path, why);
        if (!File.Exists(path)) throw new ParameterRefusalException(Bad("there is no such file"));
        string[]? head = null;
        var pin = new List<double>();
        var pout = new List<double>();
        int line = 0, cIn = -1, cOut = -1;
        bool gain = false;
        foreach (string raw in File.ReadLines(path))
        {
            line++;
            int hash = raw.IndexOf('#');
            string text = hash >= 0 ? raw[..hash] : raw;
            // A header's units, "[dBm]" or "(dB)", are dropped before it is split.
            if (head is null) text = System.Text.RegularExpressions.Regex.Replace(text, @"[\[(][^\])]*[\])]", " ");
            var f = text.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (f.Length == 0) continue;
            if (head is null)
            {
                head = [.. f.Select(c => c.ToLowerInvariant())];
                for (int i = 0; i < head.Length; i++)
                    switch (head[i])
                    {
                        case "pin": cIn = i; break;
                        case "pout": cOut = i; break;
                        case "gain": cOut = i; gain = true; break;
                        default: throw new ParameterRefusalException(Bad($"its column '{head[i]}' is not Pin, Pout or Gain (AM-PM is not modelled)"));
                    }
                if (cIn < 0 || cOut < 0 || head.Length != 2)
                    throw new ParameterRefusalException(Bad("its first row names two columns, Pin and one of Pout or Gain"));
                continue;
            }
            var nums = f.Select(c => double.TryParse(c, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : double.NaN).ToArray();
            if (nums.Length != 2 || nums.Any(double.IsNaN))
                throw new ParameterRefusalException(Bad($"line {line} is not two numbers"));
            if (pin.Count > 0 && !(nums[cIn] > pin[^1]))
                throw new ParameterRefusalException(Bad($"Pin does not increase at line {line}"));
            pin.Add(nums[cIn]);
            pout.Add(gain ? nums[cIn] + nums[cOut] : nums[cOut]);
        }
        if (pin.Count < 2) throw new ParameterRefusalException(Bad("it has fewer than two rows"));
        return AmAmCurve.Table([.. pin], [.. pout]);
    }
}

/// <summary>The Amp's compression-law refusals, coded (tests/Firewall.Tests/user-facing-text-allowlist.txt says why).</summary>
public static class AmplifierCompressionDiagnostics
{
    public static Diagnostic UnknownModel(string model) => Diagnostic.Create(
        "amp.model.unknown", DiagnosticSeverity.Error,
        "Amp: Model={model} is not a compression law; it is IP3, Rapp, Saleh or Table.", ("model", model));

    public static Diagnostic NoPsat(string model) => Diagnostic.Create(
        "amp.model.no-psat", DiagnosticSeverity.Error,
        "Amp: Model={model} saturates at Psat, the output power it approaches, and this amplifier states none. Add Psat (dBm).",
        ("model", model));

    public static Diagnostic BadSmooth(double p) => Diagnostic.Create(
        "amp.model.smooth", DiagnosticSeverity.Error,
        "Amp: Smooth={p} is the Rapp law's smoothness, a number above 0.",
        ("p", p.ToString("G6", System.Globalization.CultureInfo.InvariantCulture)));

    public static Diagnostic NoFile() => Diagnostic.Create(
        "amp.model.no-file", DiagnosticSeverity.Error,
        "Amp: Model=Table reads its AM-AM curve from File, and this amplifier names none.");

    public static Diagnostic BadTable(string file, string why) => Diagnostic.Create(
        "amp.model.table", DiagnosticSeverity.Error,
        "Amp: the AM-AM table {file} cannot be read: {why}.", ("file", file), ("why", why));
}

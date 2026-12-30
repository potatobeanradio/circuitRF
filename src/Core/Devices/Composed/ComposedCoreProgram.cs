using System.Globalization;
using CircuitRF.Core.Devices.Composed.Traps;
using CircuitRF.Core.Expressions;

namespace CircuitRF.Core.Devices.Composed;

/// <summary>
/// The constituents of one <c>.cmodel</c>, compiled ONCE when the file is loaded and shared by every
/// <see cref="ComposedCoreModel"/> built on it (R-mc1-3, R-mc2-1/2/3).
///
/// <para><b>Inputs are seeds.</b> <c>vgs</c> and <c>vds</c> always, <c>T</c> when the model is
/// over a temperature range, and the enabled trap states (MC-10) occupy the gradient lanes in that order, so one evaluation returns
/// a constituent's value and its derivative by each. An equation runs through the SDD's own
/// dual-number arithmetic (<see cref="CompiledSddExpr.CompileNamed"/>); a table or an ANN runs through
/// its evaluator inside its <see cref="GuidedExtrapolation"/>, its inputs gathered from the seeds and
/// its gradient scattered back into their lanes.</para>
/// </summary>
public sealed class ComposedCoreProgram
{
    /// <summary>The intrinsic gate–source voltage, V.</summary>
    public const string Vgs = "vgs";
    /// <summary>The intrinsic drain–source voltage, V.</summary>
    public const string Vds = "vds";
    /// <summary>The device temperature, °C — an input only of a <see cref="TemperatureMode.Range"/> model.</summary>
    public const string T   = "T";

    /// <summary>The device's own temperature, °C, without the rise a self-heating model's <see cref="T"/> carries: for a
    /// constituent that follows the surroundings and not the channel.</summary>
    public const string Tamb = "Tamb";

    /// <summary>The seed names in lane order.</summary>
    public IReadOnlyList<string> Seeds { get; }

    /// <summary>Gradient width: 2, 3 with <c>T</c>, plus one per enabled trap state.</summary>
    public int Width => Seeds.Count;

    /// <summary>Whether <c>T</c> is a lane (a <see cref="TemperatureMode.Range"/> model).</summary>
    public bool HasT { get; }

    /// <summary>The trap states' dynamics (MC-10), or null for a model without traps.</summary>
    public TrapDynamics? Traps { get; }

    /// <summary>The threshold-shift coupling (MC-19), or null when <c>Id</c> takes the states as inputs or there are none.</summary>
    public TrapShift? Shift { get; }

    /// <summary>The lane of the first trap state: 2, or 3 with <c>T</c>.</summary>
    public int TrapLane => HasT ? 3 : 2;

    /// <summary>The lane of <see cref="Tamb"/>, after the trap states; −1 when no constituent reads it.</summary>
    public int AmbientLane => Seeds[^1] == Tamb ? Seeds.Count - 1 : -1;

    /// <summary>The drain–source symmetry option (R-mc2-4).</summary>
    public DrainSourceSymmetry Symmetry { get; }

    /// <summary>[P1] eq. 6.52's time constant, seconds, when the model carries <c>IdRF</c>; else null.</summary>
    public double? DispersionTau { get; }

    /// <summary><see cref="CoreConstituents.TransitTime"/>, seconds; 0 for none.</summary>
    public double TransitTime { get; private set; }
    internal double TransitResistance { get; private set; }
    internal double TransitResistanceSlope { get; private set; }

    // One compiled function per payload entry, in a fixed order the core reads by field. IdRF is null
    // unless the model is dispersive, and then Id is the DC current.
    internal readonly ComposedFunction Id, IgGs, IgGd, Qg, Qd;
    internal readonly ComposedFunction? IdRF;

    /// <summary>The drift decomposition when <c>Qg</c> and <c>Qd</c> are <c>Drift</c> (MC-8); the core then takes the
    /// charges from it, and <see cref="Qg"/>/<see cref="Qd"/> are zero.</summary>
    public DriftCharges? Drift { get; }

    private readonly string _label;
    private readonly double _t0;   // the temperature a shift's DC states are read at when T is not a lane

    private ComposedCoreProgram(IReadOnlyList<string> seeds, bool hasT, TrapDynamics? traps, TrapShift? shift, double t0, string label,
                                DrainSourceSymmetry symmetry,
                                ComposedFunction id, ComposedFunction igGs, ComposedFunction igGd,
                                ComposedFunction qg, ComposedFunction qd, ComposedFunction? idRf, double? tau,
                                DriftCharges? drift)
    {
        Seeds = seeds; HasT = hasT; Traps = traps; Shift = shift; _t0 = t0; _label = label; Symmetry = symmetry;
        Id = id; IgGs = igGs; IgGd = igGd; Qg = qg; Qd = qd; IdRF = idRf; DispersionTau = tau; Drift = drift;
    }

    private static bool ReadsAmbient(CoreConstituents k)
        => new[] { k.Id, k.Ig, k.Qg, k.Qd, k.IdRF, k.Noise?.Tg?.Function, k.Noise?.Td?.Function, k.Noise?.TgRi?.Function }
            .Any(c => c is not null && c.Inputs.Contains(Tamb));

    /// <summary>Compiles a model already checked by <see cref="CmodelFile.Validate"/>.</summary>
    public static ComposedCoreProgram Compile(ComposedModel model, string label)
    {
        bool hasT = model.Temperature.Mode == TemperatureMode.Range;
        var traps = model.Traps is { } tb ? TrapModels.Build(tb, label) : null;
        IReadOnlyList<string> seeds = [Vgs, Vds, .. (hasT ? (string[])[T] : []), .. traps?.States ?? [], .. (ReadsAmbient(model.Core) ? (string[])[Tamb] : [])];

        ComposedFunction One(Constituent c, string name, string key, double[]? ownBranch, bool drain = false)
        {
            if (c.Method == Constituent.DriftMethod) return ZeroFunction.Instance;
            if (c.Method == Constituent.EquationMethod)
            {
                var parameters = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var p in c.Parameters) parameters[p.Key] = p.Value;
                var ast = Parser.Parse(c.Expression(key)!);
                return new EquationFunction(CompiledSddExpr.CompileNamed(ast, seeds, parameters, label), ast, seeds, parameters, label);
            }

            var evaluator = RuntimePayload.Build(model, c, key, $"Core.Constituents.{name}.{key}");
            double gx = ownBranch is null ? 0.0 : model.Extrapolation!.Gx[GxKey(name, key)];
            return new RuntimeFunction(
                new GuidedExtrapolation(evaluator, c.Domain!, c.Inputs, gx, ownBranch, model.Extrapolation?.Mode ?? ExtrapolationMode.Global,
                                        drain ? [IndexOf(c.Inputs, Vgs), IndexOf(c.Inputs, Vds)] : null),
                c.Inputs, seeds, c.ZeroAt);
        }

        var k = model.Core;
        ComposedFunction? Temp(NoiseValue? v, string key) => v?.Function is { } f ? One(f, $"Noise.{key}", f.PayloadKey, null) : null;
        var noise = k.Noise;
        var program = new ComposedCoreProgram(seeds, hasT, traps, traps is null ? null : TrapShift.Build(model.Traps!, traps),
            hasT ? double.NaN : model.Temperature.T0, label, k.Symmetry,
            One(k.Id, "Id", k.Id.PayloadKey, Branch(k.Id.Inputs, vgs: 0, vds: 1), drain: true),
            One(k.Ig, "Ig", "IgGs", Branch(k.Ig.Inputs, vgs: 1, vds: 0)),
            One(k.Ig, "Ig", "IgGd", Branch(k.Ig.Inputs, vgs: 1, vds: -1)),
            One(k.Qg, "Qg", k.Qg.PayloadKey, null),
            One(k.Qd, "Qd", k.Qd.PayloadKey, null),
            k.IdRF is { } rf ? One(rf, "IdRF", rf.PayloadKey, Branch(rf.Inputs, vgs: 0, vds: 1), drain: true) : null,
            k.Dispersion?.Tau,
            k.Qg.Method == Constituent.DriftMethod ? DriftCharges.Build(model) : null);
        program.TransitTime = k.TransitTime;
        program.TransitResistance = k.TransitResistance;
        program.TransitResistanceSlope = k.TransitResistanceSlope;
        if (noise is not null)
        {
            program.NoiseTg = Temp(noise.Tg, "Tg");
            program.NoiseTd = Temp(noise.Td, "Td");
            program.NoiseTgRi = Temp(noise.TgRi, "TgRi");
        }
        return program;
    }

    /// <summary>The <c>Core.Noise</c> temperatures that are constituents, compiled as the currents are (brief NZ-4); null for
    /// a constant or an absent one.</summary>
    internal ComposedFunction? NoiseTg { get; private set; }
    internal ComposedFunction? NoiseTd { get; private set; }
    internal ComposedFunction? NoiseTgRi { get; private set; }

    /// <summary>
    /// The seeds of a DC operating point: <paramref name="vgs"/>, <paramref name="vds"/>, <paramref name="t"/> (°C) when
    /// it is a lane, and every trap state at its DC value — what a caller outside the core evaluates a constituent at.
    /// </summary>
    /// <param name="ambientC">The device's own temperature where <paramref name="t"/> carries a rise; <paramref name="t"/>
    /// itself when absent.</param>
    public void DcSeeds(double vgs, double vds, double t, Span<double> seeds, double? ambientC = null)
    {
        if (AmbientLane is >= 0 and var ambient) seeds[ambient] = ambientC ?? t;
        seeds[0] = vgs;
        seeds[1] = vds;
        if (HasT) seeds[2] = t;
        if (Traps is { } traps)
            for (int k = 0; k < traps.States.Count; k++) seeds[TrapLane + k] = traps.DcValue(k, vgs, vds, t);
    }

    /// <summary>
    /// The channel current the core evaluates at an operating point — <c>IdRF</c> for a dispersive model, else
    /// <c>Id</c> — and its gradient over the seed lanes: what a drift charge reads (MC-8 R-mc8-3), and what the
    /// composer trains one against.
    /// </summary>
    public double Channel(ReadOnlySpan<double> seeds, Span<double> grad)
        => IdRF is { } rf ? Eval(rf, "IdRF", seeds, grad) : Drain(seeds, grad);

    /// <summary>
    /// The intrinsic small-signal conductances at an operating point, common source, as the core stamps them:
    /// <paramref name="g"/> = <c>[∂Ig/∂vgs, ∂Ig/∂vds, ∂Idrain/∂vgs, ∂Idrain/∂vds]</c>, the gate current <c>IgGs + IgGd</c>
    /// and the drain terminal's current <see cref="Channel"/> − <c>IgGd</c>. Each further lane (T, a trap state) is held,
    /// as it is at a frequency above its own time constant; no drain–source image is taken, which is the caller's to do.
    /// What a fit comparing the model's two-port with measured S reads (brief-mc-cg R-mccg-5).
    /// </summary>
    public void SmallSignal(ReadOnlySpan<double> seeds, Span<double> g)
    {
        Span<double> gc = stackalloc double[RuntimeEvaluator.MaxInputs];
        Span<double> gs = stackalloc double[RuntimeEvaluator.MaxInputs];
        Span<double> gd = stackalloc double[RuntimeEvaluator.MaxInputs];
        Channel(seeds, gc);
        Eval(IgGs, "IgGs", seeds, gs);
        Eval(IgGd, "IgGd", seeds, gd);
        g[0] = gs[0] + gd[0];
        g[1] = gs[1] + gd[1];
        g[2] = gc[0] - gd[0];
        g[3] = gc[1] - gd[1];
    }

    /// <summary>
    /// <c>Id</c> as the core conducts it: under a shift coupling (MC-19 R-mc19-1) <c>Id₀(vgs − ΔV, vds, T)</c>, its gradient
    /// by the chain rule through <c>ΔV</c> — <c>∂Id/∂x = ∂Id₀/∂x − gm₀·∂ΔV/∂x</c> over every lane, the states' included;
    /// otherwise <c>Id</c> itself.
    /// </summary>
    internal double Drain(ReadOnlySpan<double> seeds, Span<double> grad)
    {
        if (Shift is not { } shift) return Eval(Id, "Id", seeds, grad);
        int n = Traps!.States.Count;
        double t = HasT ? seeds[2] : _t0;
        Span<double> dBias = stackalloc double[3], dPhi = stackalloc double[TrapDynamics.MaxStates];
        double dv = shift.Delta(seeds.Slice(TrapLane, n), seeds[0], seeds[1], t, dBias, dPhi);
        Span<double> x = stackalloc double[RuntimeEvaluator.MaxInputs];
        seeds.CopyTo(x);
        x[0] -= dv;
        double id = Eval(Id, "Id", x[..Width], grad);
        double gm = grad[0];
        grad[0] -= gm * dBias[0];
        grad[1] -= gm * dBias[1];
        if (HasT) grad[2] -= gm * dBias[2];
        for (int k = 0; k < n; k++) grad[TrapLane + k] -= gm * dPhi[k];
        return id;
    }

    /// <summary><c>Core.TransitResistance</c> at these seeds' temperature, Ω at the base periphery, and its slope there.</summary>
    internal double TransitOhms(ReadOnlySpan<double> seeds, out double slope)
    {
        double r = TransitResistance + TransitResistanceSlope * ((HasT ? seeds[2] : _t0) - 25);
        slope = r > 0 ? TransitResistanceSlope : 0;
        return Math.Max(r, 0);
    }

    /// <summary>
    /// Both charges and their gradients over the seed lanes at one operating point, unscaled and before any
    /// drain–source image — what the composer's report and conservation checks read (MC-8). A transit time counts
    /// here as what it is to first order in frequency, and so as what a capacitance extracted from S-parameters holds:
    /// <c>−τ·Id</c> in the drain charge, its two voltage derivatives reduced by <c>1 − R·gds</c> when the late source sits behind
    /// a resistance. <paramref name="transit"/> false leaves it out, as the core itself does.
    /// </summary>
    public (double Qg, double Qd) Charges(ReadOnlySpan<double> seeds, Span<double> gQg, Span<double> gQd, bool transit = true)
    {
        Span<double> g = stackalloc double[RuntimeEvaluator.MaxInputs];
        if (Drift is not { } drift)
        {
            double q = Eval(Qg, "Qg", seeds, gQg), d = Eval(Qd, "Qd", seeds, gQd);
            if (transit && TransitTime != 0)
            {
                d -= TransitTime * Drain(seeds, g);
                double share = 1 - TransitOhms(seeds, out _) * g[1];
                for (int k = 0; k < Width; k++) gQd[k] -= TransitTime * (k < 2 ? share : 1) * g[k];
            }
            return (q, d);
        }
        double id = DriftChannel(seeds, g);
        drift.Evaluate(seeds[0], seeds[1], id, g, Width, out double qg, gQg, out double qd, gQd);
        return (qg, qd);
    }

    /// <summary>
    /// Both charges' Hessians over <c>(vgs, vds)</c>, <c>[h00, h01, h11]</c> each, the other lanes held: what the branch
    /// linearisation (brief-modelcomposer-22 R-mc22-2) reads. False where a payload forms none exactly — a drift charge, or a
    /// table or ANN outside its training domain — and the caller differences the gradients instead.
    /// </summary>
    internal bool ChargeHessians(ReadOnlySpan<double> seeds, Span<double> hQg, Span<double> hQd)
        => Drift is null && Qg.Hessian(seeds, hQg) && Qd.Hessian(seeds, hQd);

    /// <summary>The current a drift charge reads: <see cref="Channel"/> without the shift, which no charge takes (R-mc19-1).</summary>
    internal double DriftChannel(ReadOnlySpan<double> seeds, Span<double> grad)
        => IdRF is { } rf ? Eval(rf, "IdRF", seeds, grad) : Eval(Id, "Id", seeds, grad);

    /// <summary>The <c>Extrapolation.Gx</c> key of a current payload: <c>Id</c>, <c>IgGs</c>, <c>IgGd</c>.</summary>
    internal static string GxKey(string constituent, string key) => constituent == "Ig" ? key : constituent;

    /// <summary>A branch voltage <c>a·vgs + b·vds</c> as a vector over <paramref name="inputs"/>.</summary>
    private static int IndexOf(IReadOnlyList<string> inputs, string name)
    {
        for (int k = 0; k < inputs.Count; k++) if (inputs[k] == name) return k;
        return -1;
    }

    private static double[] Branch(IReadOnlyList<string> inputs, double vgs, double vds)
    {
        var own = new double[inputs.Count];
        for (int k = 0; k < own.Length; k++)
            own[k] = inputs[k] == Vgs ? vgs : inputs[k] == Vds ? vds : 0.0;
        return own;
    }

    /// <summary>
    /// One constituent at one operating point: its value, and its gradient written into
    /// <paramref name="grad"/>. A NaN or infinite value or derivative is a named failure — never a
    /// silent zero, which would be a device that conducts nothing exactly where its equation broke.
    /// </summary>
    internal double Eval(ComposedFunction f, string name, ReadOnlySpan<double> seeds, Span<double> grad)
    {
        double v = f.Evaluate(seeds, grad);
        bool finite = double.IsFinite(v);
        for (int i = 0; i < Width && finite; i++) finite = double.IsFinite(grad[i]);
        if (!finite) throw new ComposedEvaluationException(Describe(name, v, seeds));
        return v;
    }

    private string Describe(string name, double v, ReadOnlySpan<double> seeds)
    {
        var at = new List<string>(Width);
        for (int i = 0; i < Width; i++)
            at.Add($"{Seeds[i]}={seeds[i].ToString("G6", CultureInfo.InvariantCulture)}");
        string what = double.IsFinite(v) ? "a derivative that is not finite" : v.ToString(CultureInfo.InvariantCulture);
        return $"'{_label}': constituent {name} evaluated to {what} at {string.Join(", ", at)}.";
    }
}

/// <summary>One compiled constituent payload: value and gradient over the core's seed lanes.</summary>
internal abstract class ComposedFunction
{
    public abstract double Evaluate(ReadOnlySpan<double> seeds, Span<double> grad);

    /// <summary>The value alone at <paramref name="count"/> samples, seed lane <c>i</c> at <paramref name="seeds"/><c>[i·count + t]</c>.</summary>
    public virtual void Values(ReadOnlySpan<double> seeds, int count, Span<double> value, GridScratch scratch)
    {
        int width = seeds.Length / count;
        Span<double> at = stackalloc double[RuntimeEvaluator.MaxInputs], grad = stackalloc double[RuntimeEvaluator.MaxInputs];
        for (int t = 0; t < count; t++)
        {
            for (int i = 0; i < width; i++) at[i] = seeds[i * count + t];
            value[t] = Evaluate(at[..width], grad);
        }
    }

    /// <summary>The Hessian over lanes 0 and 1 (<c>vgs</c>, <c>vds</c>) as <c>[h00, h01, h11]</c>, or false when this
    /// function forms none exactly at <paramref name="seeds"/>.</summary>
    public virtual bool Hessian(ReadOnlySpan<double> seeds, Span<double> h) => false;
}

/// <summary>A charge the drift decomposition supplies instead.</summary>
internal sealed class ZeroFunction : ComposedFunction
{
    public static readonly ZeroFunction Instance = new();

    public override double Evaluate(ReadOnlySpan<double> seeds, Span<double> grad)
    {
        grad.Clear();
        return 0.0;
    }

    public override void Values(ReadOnlySpan<double> seeds, int count, Span<double> value, GridScratch scratch) => value[..count].Clear();

    public override bool Hessian(ReadOnlySpan<double> seeds, Span<double> h)
    {
        h[..3].Clear();
        return true;
    }
}

/// <summary>An equation: <see cref="CompiledSddExpr"/>'s register program for the value and gradient, and the same AST's
/// node tree in <see cref="SecondOrderDual"/> arithmetic for the Hessian, built on first use.</summary>
internal sealed class EquationFunction(CompiledSddExpr expr, Expr ast, IReadOnlyList<string> seeds,
                                       IReadOnlyDictionary<string, double> parameters, string label) : ComposedFunction
{
    private (CNode Root, double[] Constants)? _second;

    public override double Evaluate(ReadOnlySpan<double> seeds, Span<double> grad)
        => expr.EvalDualInto(seeds, grad, label);

    public override void Values(ReadOnlySpan<double> seeds, int count, Span<double> value, GridScratch scratch)
    {
        if (!expr.EvalValues(seeds, count, value, scratch, label)) base.Values(seeds, count, value, scratch);
    }

    public override bool Hessian(ReadOnlySpan<double> at, Span<double> h)
    {
        var (root, constants) = _second ??= Compile();
        int n = seeds.Count;
        int total = n + constants.Length;
        Span<SecondOrderDual> slots = total <= 64 ? stackalloc SecondOrderDual[total] : new SecondOrderDual[total];
        for (int i = 0; i < n; i++) slots[i] = i < 2 ? SecondOrderDual.Seed(at[i], i) : SecondOrderDual.Constant(at[i]);
        for (int i = 0; i < constants.Length; i++) slots[n + i] = SecondOrderDual.Constant(constants[i]);
        var r = SddCompiler.Eval<SecondOrderDual>(root, slots);
        h[0] = r.H00; h[1] = r.H01; h[2] = r.H11;
        return double.IsFinite(r.H00) && double.IsFinite(r.H01) && double.IsFinite(r.H11);
    }

    private (CNode, double[]) Compile()
    {
        // CompileNamed's slot order: the seeds, then each parameter not shadowed by one.
        var slotOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < seeds.Count; i++) slotOf[seeds[i]] = i;
        var constants = new double[parameters.Count];
        int k = 0;
        foreach (var kv in parameters)
        {
            if (!slotOf.ContainsKey(kv.Key)) slotOf[kv.Key] = seeds.Count + k;
            constants[k++] = kv.Value;
        }
        return (SddCompiler.CompileNode(ast, slotOf, label), constants);
    }
}

/// <summary>A table or ANN: its inputs gathered from the seeds, its gradient scattered back.</summary>
internal sealed class RuntimeFunction : ComposedFunction
{
    private readonly GuidedExtrapolation _f;
    private readonly int[] _lane;      // input k reads seed lane _lane[k]
    private readonly int _width;
    private readonly int _zeroLane = -1;   // ZeroAt: the seed lane held, and its value
    private readonly double _zeroAt;

    /// <param name="zero">ZeroAt: the function is the continued payload less itself with that input held — after the
    /// continuation, so it is zero along the line outside the training domain as well as inside it.</param>
    public RuntimeFunction(GuidedExtrapolation f, IReadOnlyList<string> inputs, IReadOnlyList<string> seeds,
                           ConstituentZero? zero = null)
    {
        _f = f;
        _width = seeds.Count;
        if (zero is not null)
        {
            for (int s = 0; s < seeds.Count; s++) if (seeds[s] == zero.Input) _zeroLane = s;
            if (_zeroLane < 0) throw new InvalidOperationException($"ZeroAt input '{zero.Input}' has no seed in this model.");
            _zeroAt = zero.Value;
        }
        _lane = new int[inputs.Count];
        for (int k = 0; k < inputs.Count; k++)
        {
            int lane = -1;
            for (int s = 0; s < seeds.Count; s++) if (seeds[s] == inputs[k]) lane = s;
            _lane[k] = lane >= 0 ? lane
                : throw new InvalidOperationException($"input '{inputs[k]}' has no seed in this model.");
        }
    }

    public override double Evaluate(ReadOnlySpan<double> seeds, Span<double> grad)
    {
        int d = _lane.Length;
        Span<double> x = stackalloc double[RuntimeEvaluator.MaxInputs];
        Span<double> g = stackalloc double[RuntimeEvaluator.MaxInputs];
        for (int k = 0; k < d; k++) x[k] = seeds[_lane[k]];
        double v = _f.Evaluate(x[..d], g);
        grad[.._width].Clear();
        for (int k = 0; k < d; k++) grad[_lane[k]] = g[k];
        if (_zeroLane < 0) return v;

        // ∇g = ∇f(x) − Pᵀ∇f(Px): the held point does not move along the held lane.
        for (int k = 0; k < d; k++) if (_lane[k] == _zeroLane) x[k] = _zeroAt;
        double v0 = _f.Evaluate(x[..d], g);
        for (int k = 0; k < d; k++) if (_lane[k] != _zeroLane) grad[_lane[k]] -= g[k];
        return v - v0;
    }

    /// <summary>Inside the training domain, the evaluator's own Hessian along <c>vgs</c> and then <c>vds</c>; outside it the
    /// continuation forms none.</summary>
    public override bool Hessian(ReadOnlySpan<double> seeds, Span<double> h)
    {
        if (!Hessian(seeds, h, held: false)) return false;
        if (_zeroLane < 0) return true;
        // H_g = H_f(x) − Pᵀ H_f(Px) P: the held point's entries off the held lane.
        Span<double> h0 = stackalloc double[3];
        if (!Hessian(seeds, h0, held: true)) return false;
        if (_zeroLane != 0) h[0] -= h0[0];
        if (_zeroLane > 1) h[1] -= h0[1];
        if (_zeroLane != 1) h[2] -= h0[2];
        return true;
    }

    private bool Hessian(ReadOnlySpan<double> seeds, Span<double> h, bool held)
    {
        int d = _lane.Length;
        Span<double> x = stackalloc double[RuntimeEvaluator.MaxInputs];
        Span<double> w = stackalloc double[RuntimeEvaluator.MaxInputs];
        Span<double> hw = stackalloc double[RuntimeEvaluator.MaxInputs];
        for (int k = 0; k < d; k++) x[k] = held && _lane[k] == _zeroLane ? _zeroAt : seeds[_lane[k]];
        h[..3].Clear();
        for (int lane = 0; lane < 2; lane++)
        {
            w[..d].Clear();
            bool reads = false;
            for (int k = 0; k < d; k++) if (_lane[k] == lane) { w[k] = 1; reads = true; }
            if (!reads) continue;
            if (!_f.HessianAlong(x[..d], w[..d], hw[..d])) return false;
            for (int k = 0; k < d; k++)
            {
                if (_lane[k] == 0 && lane == 0) h[0] = hw[k];
                if (_lane[k] == 1) h[lane == 0 ? 1 : 2] = hw[k];
            }
        }
        return true;
    }
}

/// <summary>A composed model's equation was not finite at an operating point. The message names the
/// model, the constituent and the point.</summary>
public sealed class ComposedEvaluationException(string message) : Exception(message);

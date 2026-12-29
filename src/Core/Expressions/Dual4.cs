using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace CircuitRF.Core.Expressions;

/// <summary>
/// <see cref="Dual"/> for an equation of at most four independent variables: the same arithmetic in the same order, in a third of the
/// space and two vector operations to a gradient. Every operation has <see cref="Dual"/>'s own domain guards, and the values and
/// gradients are the same to the bit. A lane past the equation's variables is never read.
/// </summary>
internal struct Dual4 : IAdScalar<Dual4>
{
    public const int MaxN = 4;
    private const double ExpCap = 700.0, LogFloor = 1e-300;

    public double Value;
    private Vector128<double> _a, _b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Dual4 Of(double value, Vector128<double> a, Vector128<double> b)
    {
        Unsafe.SkipInit(out Dual4 r);
        r.Value = value; r._a = a; r._b = b;
        return r;
    }

    public static Dual4 Seed(double value, int slot) => Of(value,
        Vector128.Create(slot == 0 ? 1.0 : 0.0, slot == 1 ? 1.0 : 0.0), Vector128.Create(slot == 2 ? 1.0 : 0.0, slot == 3 ? 1.0 : 0.0));

    public readonly double GetGrad(int i) => i < 2 ? _a.GetElement(i) : _b.GetElement(i - 2);

    /// <summary>The operand's gradient times <paramref name="k"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Dual4 Scaled(double value, double k, in Dual4 a) { var v = Vector128.Create(k); return Of(value, v * a._a, v * a._b); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Dual4 Constant(double d) => Of(d, Vector128<double>.Zero, Vector128<double>.Zero);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static double ValueOf(in Dual4 a) => a.Value;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Dual4 Add(in Dual4 a, in Dual4 b) => Of(a.Value + b.Value, a._a + b._a, a._b + b._b);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Dual4 Sub(in Dual4 a, in Dual4 b) => Of(a.Value - b.Value, a._a - b._a, a._b - b._b);
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static Dual4 Neg(in Dual4 a) => Of(-a.Value, -a._a, -a._b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Dual4 Mul(in Dual4 a, in Dual4 b)
    {
        Vector128<double> av = Vector128.Create(a.Value), bv = Vector128.Create(b.Value);
        return Of(a.Value * b.Value, a._a * bv + av * b._a, a._b * bv + av * b._b);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Dual4 Div(in Dual4 a, in Dual4 b)
    {
        Vector128<double> av = Vector128.Create(a.Value), bv = Vector128.Create(b.Value), bv2 = bv * bv;
        return Of(a.Value / b.Value, (a._a * bv - av * b._a) / bv2, (a._b * bv - av * b._b) / bv2);
    }

    public static Dual4 Pow(in Dual4 a, in Dual4 b)
    {
        double av = a.Value, bv = b.Value, pval = Math.Pow(av, bv);
        Vector128<double> p = Vector128.Create(pval), over = Vector128.Create(av != 0.0 ? bv / av : 0.0), ln = Vector128.Create(av > 0.0 ? Math.Log(av) : 0.0);
        return Of(pval, p * (over * a._a + ln * b._a), p * (over * a._b + ln * b._b));
    }

    public static Dual4 Exp(in Dual4 a) { double e = Math.Exp(a.Value > ExpCap ? ExpCap : a.Value); return Scaled(e, e, a); }

    public static Dual4 Log(in Dual4 a)
    {
        double av = a.Value;
        if (av <= 0.0) { AdWarnings.WarnDomain("log", av); av = LogFloor; }
        var d = Vector128.Create(av);
        return Of(Math.Log(av), a._a / d, a._b / d);
    }

    public static Dual4 Sqrt(in Dual4 a)
    {
        double av = a.Value;
        if (av < 0.0) { AdWarnings.WarnDomain("sqrt", av); av = 0.0; }
        double sv = Math.Sqrt(av);
        var d = Vector128.Create(sv > 0.0 ? 2.0 * sv : 1e-150);
        return Of(sv, a._a / d, a._b / d);
    }

    public static Dual4 Tanh(in Dual4 a) { double tv = Math.Tanh(a.Value); return Scaled(tv, 1.0 - tv * tv, a); }
    public static Dual4 Sin(in Dual4 a) => Scaled(Math.Sin(a.Value), Math.Cos(a.Value), a);
    public static Dual4 Cos(in Dual4 a) => Scaled(Math.Cos(a.Value), -Math.Sin(a.Value), a);
    public static Dual4 Abs(in Dual4 a) => Scaled(Math.Abs(a.Value), a.Value >= 0.0 ? 1.0 : -1.0, a);
}

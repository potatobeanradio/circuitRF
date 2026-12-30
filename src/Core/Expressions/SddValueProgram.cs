using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CircuitRF.Core.Expressions;

/// <summary>
/// The register program of an equation with its gradient left out, walked once for a whole time grid: what a Newton iteration that keeps
/// its Jacobian needs of a device, and most iterations of an envelope run are that. The constants are folded when it is built and an
/// operand that is one takes no register, so a transistor equation written out in full comes to a few dozen vector operations.
///
/// <para>The domain guards are <see cref="Dual"/>'s. The values agree with the dual path's to a few units in the last place, not to the
/// bit: a power with a constant exponent is formed from products, roots or a logarithm, and the exponentials are the vector ones.</para>
/// </summary>
internal sealed class SddValueProgram
{
    private const double ExpCap = 700.0, LogFloor = 1e-300;

    private enum VOp : byte
    {
        Neg, AddR, AddC, SubR, SubC, RsubC, MulR, MulC, DivR, DivC, RdivC,
        Square, Cube, Root, InvRoot, PowC, PowR, Exp, Log, Sqrt, Tanh, Sin, Cos, Abs, Fn, Sign, Atan2,
        MinR, MinC, MaxR, MaxC, Fill, Throw,
    }

    private readonly record struct VInstr(VOp Op, int O, int A, int B, double C, int Extra);

    private readonly VInstr[] _code;
    private readonly Func<double, double>[] _fns;
    private readonly Func<Exception>[] _throws;
    private readonly int[] _inputs;       // the input slots read, held in registers 0..
    private readonly int _registers, _root;
    private readonly double _constant;    // the whole equation, when _root < 0

    private SddValueProgram(VInstr[] code, Func<double, double>[] fns, Func<Exception>[] throws, int[] inputs, int registers, int root, double constant)
    {
        _code = code; _fns = fns; _throws = throws; _inputs = inputs; _registers = registers; _root = root; _constant = constant;
    }

    /// <param name="constants">The parameters' values, in slot order after the <paramref name="inputs"/> seeded slots.</param>
    public static SddValueProgram Build(RInstr[] code, Func<double, double>[] fns, Func<Exception>[] throws, int inputs, ReadOnlySpan<double> constants, int rootReg)
    {
        int slots = inputs + constants.Length, total = slots + code.Length;
        var known = new double?[total];
        for (int i = 0; i < constants.Length; i++) known[inputs + i] = constants[i];

        // forward: fold, and choose each operation's form
        var form = new VInstr[code.Length];
        for (int pc = 0; pc < code.Length; pc++)
        {
            var ins = code[pc];
            int o = slots + pc;
            double? a = ins.Op is ROp.Const or ROp.Throw ? null : known[ins.A];
            bool two = ins.Op is ROp.Add or ROp.Sub or ROp.Mul or ROp.Div or ROp.Pow or ROp.Atan2 or ROp.SelectMin or ROp.SelectMax;
            double? b = two ? known[ins.B] : null;
            if (ins.Op == ROp.Const) { known[o] = ins.Lit; continue; }
            // a guarded operation is left to the run, which reports what it clamps
            if (a is { } x && (!two || b is not null) && !(ins.Op == ROp.Log && x <= 0) && !(ins.Op == ROp.Sqrt && x < 0) && ins.Op != ROp.Throw)
            {
                known[o] = Fold(ins, x, b ?? 0, fns);
                continue;
            }
            VInstr R(VOp op, int ra, int rb = -1, double c = 0) => new(op, o, ra, rb, c, ins.Extra);
            form[pc] = ins.Op switch
            {
                ROp.Neg => R(VOp.Neg, ins.A),
                ROp.Add => b is { } c ? R(VOp.AddC, ins.A, -1, c) : a is { } d ? R(VOp.AddC, ins.B, -1, d) : R(VOp.AddR, ins.A, ins.B),
                ROp.Sub => b is { } c ? R(VOp.SubC, ins.A, -1, c) : a is { } d ? R(VOp.RsubC, ins.B, -1, d) : R(VOp.SubR, ins.A, ins.B),
                ROp.Mul => b is { } c ? R(VOp.MulC, ins.A, -1, c) : a is { } d ? R(VOp.MulC, ins.B, -1, d) : R(VOp.MulR, ins.A, ins.B),
                ROp.Div => b is { } c ? R(VOp.DivC, ins.A, -1, c) : a is { } d ? R(VOp.RdivC, ins.B, -1, d) : R(VOp.DivR, ins.A, ins.B),
                ROp.Pow => b switch
                {
                    2.0 => R(VOp.Square, ins.A), 3.0 => R(VOp.Cube, ins.A), 0.5 => R(VOp.Root, ins.A), -0.5 => R(VOp.InvRoot, ins.A),
                    { } c => R(VOp.PowC, ins.A, -1, c),
                    null => R(VOp.PowR, a is null ? ins.A : -1, ins.B, a ?? 0),
                },
                ROp.Atan2 => R(VOp.Atan2, a is null ? ins.A : -1, b is null ? ins.B : -1, a ?? b ?? 0),
                ROp.SelectMin => b is { } c ? R(VOp.MinC, ins.A, -1, c) : a is { } d ? R(VOp.MinC, ins.B, -1, d) : R(VOp.MinR, ins.A, ins.B),
                ROp.SelectMax => b is { } c ? R(VOp.MaxC, ins.A, -1, c) : a is { } d ? R(VOp.MaxC, ins.B, -1, d) : R(VOp.MaxR, ins.A, ins.B),
                ROp.Exp => R(VOp.Exp, ins.A), ROp.Tanh => R(VOp.Tanh, ins.A), ROp.Sin => R(VOp.Sin, ins.A), ROp.Cos => R(VOp.Cos, ins.A),
                ROp.Abs => R(VOp.Abs, ins.A), ROp.Sign => R(VOp.Sign, ins.A), ROp.ConstOfValue => R(VOp.Fn, ins.A),
                ROp.Log => a is { } c ? R(VOp.Log, -1, -1, c) : R(VOp.Log, ins.A),
                ROp.Sqrt => a is { } c ? R(VOp.Sqrt, -1, -1, c) : R(VOp.Sqrt, ins.A),
                ROp.Throw => R(VOp.Throw, -1),
                _ => throw new ExpressionException($"Unknown register op: {ins.Op}"),
            };
        }
        if (known[rootReg] is { } all && !code.Any(i => i.Op == ROp.Throw)) return new SddValueProgram([], fns, throws, [], 0, -1, all);

        // backward: what is read, and by which operation last
        var last = new int[total];
        Array.Fill(last, -1);
        last[rootReg] = int.MaxValue;
        var live = new bool[code.Length];
        for (int pc = code.Length - 1; pc >= 0; pc--)
        {
            bool stops = code[pc].Op == ROp.Throw || form[pc].Op is VOp.Log or VOp.Sqrt && form[pc].O != 0;
            if (known[slots + pc] is not null || (last[slots + pc] < 0 && !stops)) continue;
            live[pc] = true;
            foreach (int r in (ReadOnlySpan<int>)[form[pc].A, form[pc].B]) if (r >= 0) last[r] = Math.Max(last[r], pc);
        }

        // registers, each free again after its last reader
        var at = new int[total];
        var free = new Stack<int>();
        int regs = 0;
        var used = new List<int>();
        for (int i = 0; i < inputs; i++) if (last[i] >= 0) { at[i] = regs++; used.Add(i); }
        var final = new List<VInstr>();
        for (int pc = 0; pc < code.Length; pc++)
        {
            if (!live[pc]) continue;
            var f = form[pc];
            int A = f.A >= 0 ? at[f.A] : -1, B = f.B >= 0 ? at[f.B] : -1;
            int O = at[slots + pc] = free.Count > 0 ? free.Pop() : regs++;
            final.Add(f with { O = O, A = A, B = B });
            if (f.A >= 0 && last[f.A] == pc) free.Push(A);
            if (f.B >= 0 && f.B != f.A && last[f.B] == pc) free.Push(B);
            if (last[slots + pc] < 0) free.Push(O);
        }
        if (known[rootReg] is { } c0)
        {
            at[rootReg] = regs++;
            final.Add(new VInstr(VOp.Fill, at[rootReg], -1, -1, c0, 0));
        }
        return new SddValueProgram([.. final], fns, throws, [.. used], regs, at[rootReg], 0);
    }

    private static double Fold(in RInstr ins, double a, double b, Func<double, double>[] fns) => ins.Op switch
    {
        ROp.Neg => -a, ROp.Add => a + b, ROp.Sub => a - b, ROp.Mul => a * b, ROp.Div => a / b, ROp.Pow => Math.Pow(a, b),
        ROp.Exp => Math.Exp(Math.Min(a, ExpCap)), ROp.Log => Math.Log(a), ROp.Sqrt => Math.Sqrt(a), ROp.Tanh => Math.Tanh(a),
        ROp.Sin => Math.Sin(a), ROp.Cos => Math.Cos(a), ROp.Abs => Math.Abs(a), ROp.ConstOfValue => fns[ins.Extra](a),
        ROp.Sign => Math.Sign(a), ROp.Atan2 => Math.Atan2(a, b), ROp.SelectMin => a <= b ? a : b, ROp.SelectMax => a >= b ? a : b,
        _ => throw new ExpressionException($"Unknown register op: {ins.Op}"),
    };

    /// <summary>The equation at <paramref name="count"/> samples; input slot <c>i</c> is <paramref name="seeds"/><c>[i·count + t]</c>.</summary>
    public void Run(ReadOnlySpan<double> seeds, int count, Span<double> value, GridScratch scratch, ref GridDomainWarnings warn)
    {
        if (_root < 0) { value[..count].Fill(_constant); return; }
        int w = Vector<double>.Count, n = (count + w - 1) / w * w;             // whole vectors: the last sample repeated fills the end
        scratch.Ensure(_registers, 1, n);
        ref double b = ref MemoryMarshal.GetArrayDataReference(scratch.Buf);
        for (int i = 0; i < _inputs.Length; i++)
        {
            var reg = scratch.Buf.AsSpan(i * n, n);
            seeds.Slice(_inputs[i] * count, count).CopyTo(reg);
            for (int t = count; t < n; t++) reg[t] = reg[count - 1];
        }
        foreach (ref readonly var ins in _code.AsSpan())
        {
            ref double o = ref Unsafe.Add(ref b, ins.O * n);
            ref double a = ref Unsafe.Add(ref b, Math.Max(ins.A, 0) * n);
            ref double r = ref Unsafe.Add(ref b, Math.Max(ins.B, 0) * n);
            double c = ins.C;
            switch (ins.Op)
            {
                case VOp.Neg:     Each<NegOp>(ref o, ref a, n); break;
                case VOp.AddR:    Pair<AddOp>(ref o, ref a, ref r, n); break;
                case VOp.AddC:    With<AddOp>(ref o, ref a, c, n); break;
                case VOp.SubR:    Pair<SubOp>(ref o, ref a, ref r, n); break;
                case VOp.SubC:    With<SubOp>(ref o, ref a, c, n); break;
                case VOp.RsubC:   With<RsubOp>(ref o, ref a, c, n); break;
                case VOp.MulR:    Pair<MulOp>(ref o, ref a, ref r, n); break;
                case VOp.MulC:    With<MulOp>(ref o, ref a, c, n); break;
                case VOp.DivR:    Pair<DivOp>(ref o, ref a, ref r, n); break;
                case VOp.DivC:    With<DivOp>(ref o, ref a, c, n); break;
                case VOp.RdivC:   With<RdivOp>(ref o, ref a, c, n); break;
                case VOp.MinR:    Pair<MinOp>(ref o, ref a, ref r, n); break;
                case VOp.MinC:    With<MinOp>(ref o, ref a, c, n); break;
                case VOp.MaxR:    Pair<MaxOp>(ref o, ref a, ref r, n); break;
                case VOp.MaxC:    With<MaxOp>(ref o, ref a, c, n); break;
                case VOp.Square:  Each<SquareOp>(ref o, ref a, n); break;
                case VOp.Cube:    Each<CubeOp>(ref o, ref a, n); break;
                case VOp.Root:    Each<RootOp>(ref o, ref a, n); break;
                case VOp.InvRoot: Each<InvRootOp>(ref o, ref a, n); break;
                case VOp.Abs:     Each<AbsOp>(ref o, ref a, n); break;
                case VOp.Exp:     Each<ExpOp>(ref o, ref a, n); break;
                case VOp.Tanh:    Each<TanhOp>(ref o, ref a, n); break;
                case VOp.Log:
                    if (ins.A < 0) { warn.NoteLog(c); Fill(ref o, Math.Log(LogFloor), n); break; }
                    if (AllAbove(ref a, n)) { Each<LogOp>(ref o, ref a, n); break; }
                    for (int t = 0; t < n; t++)
                    {
                        double x = Unsafe.Add(ref a, t);
                        if (x <= 0) { warn.NoteLog(x); x = LogFloor; }
                        Unsafe.Add(ref o, t) = Math.Log(x);
                    }
                    break;
                case VOp.Sqrt:
                    if (ins.A < 0) { warn.NoteSqrt(c); Fill(ref o, 0, n); break; }
                    for (int t = 0; t < n; t++)
                    {
                        double x = Unsafe.Add(ref a, t);
                        if (x < 0) { warn.NoteSqrt(x); x = 0; }
                        Unsafe.Add(ref o, t) = Math.Sqrt(x);
                    }
                    break;
                case VOp.PowC:
                    if (AllAbove(ref a, n)) With<PowOp>(ref o, ref a, c, n);
                    else for (int t = 0; t < n; t++) Unsafe.Add(ref o, t) = Math.Pow(Unsafe.Add(ref a, t), c);
                    break;
                case VOp.PowR:
                    if (ins.A < 0 && c > 0) With<BaseOp>(ref o, ref r, Math.Log(c), n);
                    else if (ins.A >= 0 && AllAbove(ref a, n)) Pair<PowOp>(ref o, ref a, ref r, n);
                    else for (int t = 0; t < n; t++) Unsafe.Add(ref o, t) = Math.Pow(ins.A < 0 ? c : Unsafe.Add(ref a, t), Unsafe.Add(ref r, t));
                    break;
                case VOp.Atan2: for (int t = 0; t < n; t++) Unsafe.Add(ref o, t) = Math.Atan2(ins.A < 0 ? ins.C : Unsafe.Add(ref a, t), ins.B < 0 ? ins.C : Unsafe.Add(ref r, t)); break;
                case VOp.Sin:   for (int t = 0; t < n; t++) Unsafe.Add(ref o, t) = Math.Sin(Unsafe.Add(ref a, t)); break;
                case VOp.Cos:   for (int t = 0; t < n; t++) Unsafe.Add(ref o, t) = Math.Cos(Unsafe.Add(ref a, t)); break;
                case VOp.Sign:  for (int t = 0; t < n; t++) Unsafe.Add(ref o, t) = Math.Sign(Unsafe.Add(ref a, t)); break;
                case VOp.Fn:    for (int t = 0; t < n; t++) Unsafe.Add(ref o, t) = _fns[ins.Extra](Unsafe.Add(ref a, t)); break;
                case VOp.Fill:  Fill(ref o, c, n); break;
                case VOp.Throw: throw _throws[ins.Extra]();
            }
        }
        scratch.Buf.AsSpan(_root * n, count).CopyTo(value);
    }

    // One small loop per operation: a single method holding them all is past what the compiler inlines into.
    private interface IOne { static abstract Vector<double> Of(Vector<double> x); }
    private interface ITwo { static abstract Vector<double> Of(Vector<double> x, Vector<double> y); }

    private static Vector<double> Pick(Vector<long> which, Vector<double> yes, Vector<double> no) => Vector.ConditionalSelect(which, yes, no);

    private readonly struct NegOp : IOne { public static Vector<double> Of(Vector<double> x) => -x; }
    private readonly struct SquareOp : IOne { public static Vector<double> Of(Vector<double> x) => x * x; }
    private readonly struct CubeOp : IOne { public static Vector<double> Of(Vector<double> x) => x * x * x; }
    private readonly struct RootOp : IOne { public static Vector<double> Of(Vector<double> x) => Vector.SquareRoot(x); }
    private readonly struct InvRootOp : IOne { public static Vector<double> Of(Vector<double> x) => Vector<double>.One / Vector.SquareRoot(x); }
    private readonly struct AbsOp : IOne { public static Vector<double> Of(Vector<double> x) => Vector.Abs(x); }
    private readonly struct LogOp : IOne { public static Vector<double> Of(Vector<double> x) => Vector.Log(x); }
    private readonly struct ExpOp : IOne
    {
        public static Vector<double> Of(Vector<double> x) { var cap = new Vector<double>(ExpCap); return Vector.Exp(Pick(Vector.GreaterThan(x, cap), cap, x)); }
    }
    private readonly struct TanhOp : IOne
    {
        // 1 - 2/(e^2x + 1) by the magnitude: right to the last place of 1, which is what a current or charge reads of it
        public static Vector<double> Of(Vector<double> x)
        {
            var limit = new Vector<double>(20.0); var two = new Vector<double>(2.0); var m = Vector.Abs(x);
            var y = Vector<double>.One - two / (Vector.Exp(two * Pick(Vector.GreaterThan(m, limit), limit, m)) + Vector<double>.One);
            return Pick(Vector.LessThan(x, Vector<double>.Zero), -y, y);
        }
    }
    private readonly struct AddOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => x + y; }
    private readonly struct SubOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => x - y; }
    private readonly struct RsubOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => y - x; }
    private readonly struct MulOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => x * y; }
    private readonly struct DivOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => x / y; }
    private readonly struct RdivOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => y / x; }
    private readonly struct MinOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => Pick(Vector.LessThanOrEqual(x, y), x, y); }
    private readonly struct MaxOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => Pick(Vector.GreaterThanOrEqual(x, y), x, y); }
    private readonly struct PowOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => Vector.Exp(y * Vector.Log(x)); }
    private readonly struct BaseOp : ITwo { public static Vector<double> Of(Vector<double> x, Vector<double> y) => Vector.Exp(x * y); }

    private static void Each<T>(ref double o, ref double a, int n) where T : struct, IOne
    {
        for (int t = 0; t < n; t += Vector<double>.Count) T.Of(Vector.LoadUnsafe(ref a, (nuint)t)).StoreUnsafe(ref o, (nuint)t);
    }

    private static void Pair<T>(ref double o, ref double a, ref double b, int n) where T : struct, ITwo
    {
        for (int t = 0; t < n; t += Vector<double>.Count) T.Of(Vector.LoadUnsafe(ref a, (nuint)t), Vector.LoadUnsafe(ref b, (nuint)t)).StoreUnsafe(ref o, (nuint)t);
    }

    private static void With<T>(ref double o, ref double a, double c, int n) where T : struct, ITwo
    {
        var y = new Vector<double>(c);
        for (int t = 0; t < n; t += Vector<double>.Count) T.Of(Vector.LoadUnsafe(ref a, (nuint)t), y).StoreUnsafe(ref o, (nuint)t);
    }

    private static void Fill(ref double o, double c, int n) => MemoryMarshal.CreateSpan(ref o, n).Fill(c);

    private static bool AllAbove(ref double a, int n)
    {
        for (int t = 0; t < n; t += Vector<double>.Count)
            if (!Vector.GreaterThanAll(Vector.LoadUnsafe(ref a, (nuint)t), Vector<double>.Zero)) return false;
        return true;
    }
}

using System.Numerics;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// A via, a grounded via or a bump with its barrel's current as an unknown: <c>V = (R + jωL)·I</c>, as an inductor is stamped, in place of
/// the admittance <c>1/(R + jωL)</c>. The two are the same network at every frequency. The circuit envelope steps an element by its value
/// and slope in ω, and the slope of that admittance at DC is <c>−L/R²</c>: a large negative capacitance, on which the baseband grows until
/// the run fails. The impedance is a straight line in ω, so its value and slope are all of it.
/// </summary>
public sealed class ImpedanceFormModel : ComponentModel
{
    private readonly Func<double, Complex> _half;
    private readonly double _mid, _atA, _m;
    private readonly Func<double, (Complex A, Complex B)> _stubs;
    private readonly bool _grounded;

    private ImpedanceFormModel(Func<double, Complex> half, double mid, double atA, Func<double, (Complex, Complex)> stubs, bool grounded, double m)
        => (_half, _mid, _atA, _stubs, _grounded, _m) = (half, mid, atA, stubs, grounded, m);

    public override int PortCount => _grounded ? 1 : 2;
    public override ModelKind Kind => ModelKind.Linear;

    /// <summary>The form of <paramref name="ec"/> that is a straight line in ω; null for an element that is one already or has none.</summary>
    public static ComponentModel? Of(ElaboratedComponent ec) => ec.Model switch
    {
        // a part with a branch refuses a multiplier, and is left to say so
        SeriesRlcBranchModel or InductorModel or BeadModel or MatchModel when ec.Multiplicity != 1.0 => null,
        SeriesRlcBranchModel { HasCapacitor: true } s => new SeriesCapacitorFormModel(b => s.Branch = b),
        InductorModel l when ec.Parameters.ContainsKey("C") => new SeriesCapacitorFormModel(b => l.LastBranchIndex = b),
        BeadModel when BeadModel.Read(ec, "L") > 0 => new BeadFormModel(),
        MatchModel { HasSeriesCapacitor: true } m => m.WithCapacitorVoltages(),
        _ => Barrel(ec.Model, ec.Multiplicity),
    };

    private static ImpedanceFormModel? Barrel(ComponentModel model, double multiplicity) => model switch
    {
        ViaModel v => new(w => Barrel(v.Geometry, w), v.Geometry.PlaneCapacitance, 0,
            w => (ViaModel.StubAdmittance(v.Geometry, v.Geometry.StubALength, v.Geometry.StubAPlanes, w / (2 * Math.PI), w),
                  ViaModel.StubAdmittance(v.Geometry, v.Geometry.StubLength, v.Geometry.StubPlanes, w / (2 * Math.PI), w)), false, multiplicity),
        ViaGroundModel g => new(w => Barrel(g.Geometry, w), g.Geometry.CapacitanceOverride is null ? g.Geometry.PlaneCapacitance : 0,
            g.Geometry.CapacitanceOverride is null ? g.PadCapacitance : g.TotalCapacitance, _ => default, true, multiplicity),
        BumpModel b => new(w => ViaModel.SeriesFloor(new Complex(b.Geometry.Resistance(w / (2 * Math.PI)), w * b.Geometry.Inductance)) / 2, 0, 0, _ => default, false, multiplicity),
        _ => null,
    };

    private static Complex Barrel(ViaGeometry g, double w) => ViaModel.SeriesFloor(new Complex(g.Resistance(w / (2 * Math.PI)), w * g.Inductance) / 2);

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        int a = c.Nodes[0], b = c.Nodes.Length > 1 ? c.Nodes[1] : 0;
        Complex half = _half(omega) / _m;
        void Shunt(Complex y, int node, int to)
        {
            if (y == Complex.Zero) return;
            mna.AddBlockAdmittance(node, node, y * _m);
            if (to == 0) return;
            mna.AddBlockAdmittance(to, to, y * _m);
            mna.AddBlockAdmittance(node, to, -y * _m);
            mna.AddBlockAdmittance(to, node, -y * _m);
        }
        var (stubA, stubB) = _stubs(omega);
        Shunt(stubA, a, 0);
        Shunt(stubB, b, 0);
        Shunt(new Complex(0, omega * _atA), a, b);

        int first = mna.AddBranch();
        mna.AddBranchCurrent(first, a, _mid > 0 ? 0 : b);
        mna.AddConstraint(first, a, Complex.One);
        if (_mid <= 0)
        {
            mna.AddConstraint(first, b, -Complex.One);
            mna.AddBranchConstraint(first, first, -2 * half);
            return;
        }
        // the planes' capacitance at the barrel's middle, whose voltage is an unknown of its own: to ground, or a grounded via's own reference
        int second = mna.AddBranch(), middle = mna.AddBranch();
        mna.AddBranchCurrent(second, 0, b);
        mna.AddBranchConstraint(first, middle, -Complex.One);
        mna.AddBranchConstraint(first, first, -half);
        mna.AddBranchConstraint(second, middle, Complex.One);
        mna.AddConstraint(second, b, -Complex.One);
        mna.AddBranchConstraint(second, second, -half);
        Complex y = new(0, omega * _mid * _m);
        mna.AddBranchConstraint(middle, first, Complex.One);
        mna.AddBranchConstraint(middle, second, -Complex.One);
        mna.AddBranchConstraint(middle, middle, -y);
        if (_grounded && b != 0) { mna.AddConstraint(middle, b, y); mna.AddNodeBranchCoupling(b, middle, -y); mna.AddBlockAdmittance(b, b, y); }
    }
}

/// <summary>
/// An R, L and C in series with the capacitor's voltage as an unknown beside the branch's current: <c>V = (R + jωL)·I + Vc</c> and
/// <c>I = jωC·Vc</c>, in place of the one row with <c>1/(jωC)</c> in it. The envelope steps an element by its value and slope in ω, and
/// that term has neither at DC: a decoupling capacitor was an open across the whole baseband.
/// </summary>
public sealed class SeriesCapacitorFormModel : ComponentModel, IInductiveBranch
{
    private readonly Action<int> _stamped;
    /// <param name="stamped">Told the current's branch at every stamp: a Mutual couples to the branch of the part this stands in for.</param>
    internal SeriesCapacitorFormModel(Action<int> stamped) => _stamped = stamped;

    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;
    public int LastBranchIndex { get; private set; } = -1;

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        double Of(string name) => c.Parameters.TryGetValue(name, out var v) ? v.AsReal() : 0;
        _stamped(LastBranchIndex = StampBranch(mna, c.Nodes[0], c.Nodes[1], Of("R"), Of("L"), Of("C"), omega));
    }

    /// <summary>The branch from <paramref name="a"/> to <paramref name="b"/>; returns its current's index.</summary>
    internal static int StampBranch(IMnaContext mna, int a, int b, double r, double l, double cap, double omega)
    {
        int current = mna.AddBranch(), voltage = mna.AddBranch();
        mna.AddBranchCurrent(current, a, b);
        mna.AddConstraint(current, a, Complex.One);
        mna.AddConstraint(current, b, -Complex.One);
        var z = new Complex(-r, -omega * l);
        if (z != Complex.Zero) mna.AddBranchConstraint(current, current, z);
        mna.AddBranchConstraint(current, voltage, -Complex.One);
        mna.AddBranchConstraint(voltage, current, -Complex.One);
        if (omega != 0 && cap != 0) mna.AddBranchConstraint(voltage, voltage, new Complex(0, omega * cap));
        return current;
    }
}

/// <summary>
/// A ferrite bead with its tank's voltage and its inductor's current as unknowns: <c>V = Rdc·I + Vt</c>, <c>Vt = jωL·IL</c> and
/// <c>I = IL + (1/Rp + jωCp)·Vt</c>. As one impedance it bends with ω, so the envelope held it at its DC resistance and a supply line's
/// bead had no inductance across the baseband.
/// </summary>
public sealed class BeadFormModel : ComponentModel
{
    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        double rdc = BeadModel.Read(c, "Rdc"), rp = BeadModel.Read(c, "Rp"), cp = BeadModel.Read(c, "Cp");
        int current = mna.AddBranch(), tank = mna.AddBranch(), coil = mna.AddBranch();
        mna.AddBranchCurrent(current, c.Nodes[0], c.Nodes[1]);
        mna.AddConstraint(current, c.Nodes[0], Complex.One);
        mna.AddConstraint(current, c.Nodes[1], -Complex.One);
        if (rdc != 0) mna.AddBranchConstraint(current, current, -rdc);
        mna.AddBranchConstraint(current, tank, -Complex.One);
        mna.AddBranchConstraint(tank, current, Complex.One);
        mna.AddBranchConstraint(tank, coil, -Complex.One);
        var y = new Complex(rp > 0 ? 1 / rp : 0, omega * Math.Max(cp, 0));
        if (y != Complex.Zero) mna.AddBranchConstraint(tank, tank, -y);
        mna.AddBranchConstraint(coil, tank, Complex.One);
        if (omega != 0) mna.AddBranchConstraint(coil, coil, new Complex(0, -omega * BeadModel.Read(c, "L")));
    }
}

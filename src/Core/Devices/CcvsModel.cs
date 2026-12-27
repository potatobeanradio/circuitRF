using System.Numerics;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// Ideal current-controlled voltage source (the SPICE <c>H</c> element), linear and noiseless:
/// <c>V(out+) − V(out−) = H · I(probe)</c>, <c>H</c> in ohms (brief S2L-3 R-s2l3-1).
///
/// <para>The control is the named <c>IProbe</c>'s branch current (<c>Probe="IP1"</c>), flowing from its first net to its second, as for the
/// <see cref="CccsModel"/>. <b>Group 2, like the VCVS:</b> a controlled voltage source states a relation between node voltages and a current, so it takes a
/// branch unknown of its own, <c>V(out+) − V(out−) − H·I(probe) = 0</c>: the two node constraints, and <c>−H</c> in the off-diagonal block at the probe's
/// branch column. Its own branch current is the current the source delivers.</para>
/// </summary>
public sealed class CcvsModel : ComponentModel
{
    public const string TypeName = "CCVS";

    public override int       PortCount => 1;
    public override ModelKind Kind      => ModelKind.Linear;

    public override string[] TerminalNames => ["out+", "out-"];

    public int LastBranchIndex { get; private set; } = -1;

    public override Activity Activity => Activity.ActiveExact;

    public override string? PassivationNote => "H → 0; the branch stays, as a short";

    public IProbeModel? Probe { get; private set; }
    public string? ProbePath { get; private set; }

    /// <summary>The control's branch, looked up at each stamp, when it is no probe's (<see cref="HeldVoltages.ControlsAsVoltages"/>).</summary>
    private Func<int>? _control;

    /// <summary>One for a deck, which names its control and is never stamped.</summary>
    internal static CcvsModel Of(string controlPath) => new() { ProbePath = controlPath };

    /// <summary>One that reads the branch <paramref name="control"/> gives, whatever component it belongs to.</summary>
    internal static CcvsModel Reading(Func<int> control) => new() { _control = control };

    public void Resolve(ElaboratedNetlist netlist, ElaboratedComponent self)
        => (Probe, ProbePath) = ProbeLookup.Find(netlist, self, "CCVS");

    /// <summary><c>H → 0</c>: the branch and its row stay, as a short, so the passive assembly's numbering is the one the active one has.</summary>
    public override void StampPassive(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (c.Nodes.Length < 2)
            throw new InvalidOperationException($"CCVS '{c.InstancePath}': expected 2 nets (out+, out−); got {c.Nodes.Length}.");
        int op = c.Nodes[0], om = c.Nodes[1];
        int br = mna.AddBranch();
        LastBranchIndex = br;
        mna.AddBranchCurrent(br, op, om);
        mna.AddConstraint(br, op, new Complex(+1, 0));
        mna.AddConstraint(br, om, new Complex(-1, 0));
        mna.AddSourceValue(br, Complex.Zero);
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (c.Nodes.Length < 2)
            throw new InvalidOperationException($"CCVS '{c.InstancePath}': expected 2 nets (out+, out−); got {c.Nodes.Length}.");
        if (Probe is null && _control is null)
            throw new InvalidOperationException($"CCVS '{c.InstancePath}': Resolve() was not called");

        double h = ControlledSourceTransfer.Gain(c, 1.0, "H");
        int op = c.Nodes[0], om = c.Nodes[1];

        int br = mna.AddBranch();
        LastBranchIndex = br;
        mna.AddBranchCurrent(br, op, om);
        mna.AddConstraint(br, op, new Complex(+1, 0));
        mna.AddConstraint(br, om, new Complex(-1, 0));
        int control = _control?.Invoke() ?? Probe!.LastBranchIndex;
        if (control >= 0 && h != 0.0) mna.AddBranchConstraint(br, control, new Complex(-h, 0));
        mna.AddSourceValue(br, Complex.Zero);
    }
}

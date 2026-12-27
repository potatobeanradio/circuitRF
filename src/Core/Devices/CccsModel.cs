using System.Numerics;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// Ideal current-controlled current source (the SPICE <c>F</c> element), linear and noiseless: <c>I = F · I(probe)</c> (brief S2L-3 R-s2l3-1).
///
/// <para><b>The control is a named <c>IProbe</c>, not a pair of nodes</b> — <c>Probe="IP1"</c> — and the probe's branch current, flowing from its first
/// net to its second (the engine's branch convention), is what <c>F</c> multiplies. The control draws nothing of its own: it is the probe's.</para>
///
/// <para><b>Direction is the VCCS's:</b> a positive <c>F</c> and a positive probe current make current flow DOWN through the source, in at
/// <c>out+</c> and out at <c>out−</c>, which is the SPICE <c>F</c> element's own direction. A <c>CCCS</c> across a grounded load is therefore inverting,
/// as a <c>VCCS</c> is.</para>
///
/// <para><b>Group 1 with one coupling into the probe's branch column:</b> moving the controlled current to the left of the two output KCL rows gives
/// <c>A[out+, b] += F</c> and <c>A[out−, b] −= F</c>, where <c>b</c> is the probe's branch unknown. No new unknown, no entry in a control row.</para>
///
/// <para><b>It reads the probe's branch the way <see cref="MutualInductanceModel"/> reads an inductor's:</b> resolved once after the circuit is flattened
/// (<see cref="Resolve"/>, which refuses a missing control, or one that is not an <c>IProbe</c>, by name), and read at stamp time as
/// <see cref="SeriesProbeModelBase.LastBranchIndex"/>. The elaborator stamps a current-controlled source after every probe so the index is the run's own.</para>
/// </summary>
public sealed class CccsModel : ComponentModel
{
    public const string TypeName = "CCCS";

    public override int       PortCount => 1;   // the output pair; the control is the probe
    public override ModelKind Kind      => ModelKind.Linear;

    public override string[] TerminalNames => ["out+", "out-"];

    /// <summary>The whole element is a dependent source, so <c>Δ0</c> holds none of it.</summary>
    public override Activity Activity => Activity.ActiveExact;

    public override string? PassivationNote => "F → 0";

    /// <summary>The probe this source senses, once <see cref="Resolve"/> has found it; null before.</summary>
    public IProbeModel? Probe { get; private set; }

    /// <summary>The probe's instance path, as <see cref="Resolve"/> found it, for the writers and for messages.</summary>
    public string? ProbePath { get; private set; }

    /// <summary>One for a deck, which names its control and is never stamped.</summary>
    internal static CccsModel Of(string controlPath) => new() { ProbePath = controlPath };

    public void Resolve(ElaboratedNetlist netlist, ElaboratedComponent self)
        => (Probe, ProbePath) = ProbeLookup.Find(netlist, self, "CCCS");

    /// <summary><c>F → 0</c>: an ideal current source with no gain is an open circuit, and no stamp at all.</summary>
    public override void StampPassive(IMnaContext mna, ElaboratedComponent c, double omega) { }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        if (c.Nodes.Length < 2)
            throw new InvalidOperationException($"CCCS '{c.InstancePath}': expected 2 nets (out+, out−); got {c.Nodes.Length}.");
        if (Probe is null)
            throw new InvalidOperationException($"CCCS '{c.InstancePath}': Resolve() was not called");

        double f = ControlledSourceTransfer.Gain(c, 1.0, "F");
        int b = Probe.LastBranchIndex;
        if (f == 0.0 || b < 0) return;   // no gain is an open circuit; a probe not yet stamped is stamped on its own only by a check

        int op = c.Nodes[0], om = c.Nodes[1];
        mna.AddNodeBranchCoupling(op, b, +f);   // current flows IN at out+ …
        mna.AddNodeBranchCoupling(om, b, -f);   // … and OUT at out−: down through the source
    }
}

/// <summary>
/// Finds the <c>IProbe</c> a current-controlled source names (brief S2L-3 R-s2l3-1), among the components beside it: the same level of the hierarchy, as a
/// <see cref="MutualInductanceModel"/> finds its inductors. A missing control and one that is not an <c>IProbe</c> are refused by name, at elaboration.
/// </summary>
internal static class ProbeLookup
{
    public static (IProbeModel Probe, string Path) Find(ElaboratedNetlist netlist, ElaboratedComponent self, string type)
    {
        if (!self.Parameters.TryGetValue("Probe", out var value) || value.Kind != Expressions.ValueKind.String || value.AsString().Trim().Trim('"').Length == 0)
            throw new InvalidOperationException($"{type} '{self.InstancePath}': Probe names the IProbe whose current controls it, as Probe=\"IP1\".");
        string name = value.AsString().Trim().Trim('"');
        int lastDot = self.InstancePath.LastIndexOf('.');
        string path = lastDot >= 0 ? $"{self.InstancePath[..lastDot]}.{name}" : name;
        var target = netlist.Components.FirstOrDefault(c => c.InstancePath == path)
                     ?? throw new InvalidOperationException($"{type} '{self.InstancePath}': its control '{path}' is not in the circuit. Probe names an IProbe beside it.");
        return target.Model as IProbeModel is { } probe
            ? (probe, path)
            : throw new InvalidOperationException(
                $"{type} '{self.InstancePath}': its control '{path}' is a {target.ComponentType}, not an IProbe. " +
                "A current-controlled source senses the current through an IProbe placed in the branch.");
    }
}

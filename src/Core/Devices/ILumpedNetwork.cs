using System.Numerics;
using CircuitRF.Core.Elaboration;

namespace CircuitRF.Core.Devices;

/// <summary>
/// One element of a fixed lumped network: a resistor, inductor or capacitor between two of the network's nodes. A node is a
/// port index (0 to ports − 1, in the element's own net order), an internal node (ports and up), or
/// <see cref="LumpedNetwork.Ground"/>. A <c>K</c> element couples two inductors: <see cref="A"/> and <see cref="B"/> are then
/// their indices in <see cref="LumpedNetwork.Elements"/>, and <see cref="Value"/> the coupling coefficient M/√(L₁L₂).
/// </summary>
public readonly record struct LumpedElement(char Kind, int A, int B, double Value);

/// <summary>A network of fixed R, L and C whose values depend on nothing but the element's own parameters.</summary>
/// <param name="Ports">How many of the element's nets the network attaches to.</param>
/// <param name="Internal">How many internal nodes it adds, numbered from <paramref name="Ports"/>.</param>
public sealed record LumpedNetwork(int Ports, int Internal, IReadOnlyList<LumpedElement> Elements)
{
    /// <summary>The node index that stands for ground.</summary>
    public const int Ground = -1;

    /// <summary>
    /// Stamps the network's R, L and C at <paramref name="omega"/> between <paramref name="ports"/> (circuit nodes, 0 = ground).
    /// Each inductor's current and each internal node's voltage is an unknown of its own, at every ω, DC included: every entry
    /// is then constant or proportional to ω. An inductor folded into the nodes as 1/(jωL) grows without limit toward DC, and
    /// the envelope, which steps a stamp by its value and slope there, reads a picohenry as a capacitor of 10^8 F.
    /// Returns the unknown holding the first inductor's current, from its node A to its node B; −1 with no inductor.
    /// </summary>
    internal int Stamp(IMnaContext mna, ReadOnlySpan<int> ports, double omega)
    {
        double w = Math.Max(0.0, omega);
        int first = -1;
        Span<int> inside = stackalloc int[Internal];
        for (int i = 0; i < Internal; i++) inside[i] = mna.AddBranch();
        foreach (var e in Elements)
        {
            if (e.Kind == 'K') throw new NotSupportedException("a coupled inductor is stamped by its own model");
            if (e.Kind == 'L')
            {
                int br = mna.AddBranch();
                if (first < 0) first = br;
                Current(mna, ports, inside, e.A, br, 1.0);
                Current(mna, ports, inside, e.B, br, -1.0);
                Voltage(mna, ports, inside, br, e.A, 1.0);
                Voltage(mna, ports, inside, br, e.B, -1.0);
                mna.AddBranchConstraint(br, br, new Complex(-ShortOhms, -w * e.Value));
                continue;
            }
            var y = e.Kind == 'C' ? new Complex(0.0, w * e.Value) : new Complex(1.0 / e.Value, 0.0);
            Admittance(mna, ports, inside, e.A, e.A, y);
            Admittance(mna, ports, inside, e.B, e.B, y);
            Admittance(mna, ports, inside, e.A, e.B, -y);
            Admittance(mna, ports, inside, e.B, e.A, -y);
        }
        return first;
    }

    /// <summary>An inductor's resistance at DC: what two pins tied together have always been given.</summary>
    internal const double ShortOhms = 1.0e-9;

    // A node is a port (a circuit node), an internal node (an unknown whose own row is its current balance) or ground.
    private bool IsInside(int node) => node >= Ports;

    private void Current(IMnaContext mna, ReadOnlySpan<int> ports, ReadOnlySpan<int> inside, int node, int branch, double sign)
    {
        if (node == Ground) return;
        if (IsInside(node)) mna.AddBranchConstraint(inside[node - Ports], branch, sign);
        else if (ports[node] > 0) mna.AddNodeBranchCoupling(ports[node], branch, sign);
    }

    private void Voltage(IMnaContext mna, ReadOnlySpan<int> ports, ReadOnlySpan<int> inside, int row, int node, Complex sign)
    {
        if (node == Ground) return;
        if (IsInside(node)) mna.AddBranchConstraint(row, inside[node - Ports], sign);
        else if (ports[node] > 0) mna.AddConstraint(row, ports[node], sign);
    }

    private void Admittance(IMnaContext mna, ReadOnlySpan<int> ports, ReadOnlySpan<int> inside, int row, int col, Complex y)
    {
        if (row == Ground || col == Ground) return;
        if (IsInside(row)) Voltage(mna, ports, inside, inside[row - Ports], col, y);
        else if (ports[row] == 0) return;
        else if (IsInside(col)) mna.AddNodeBranchCoupling(ports[row], inside[col - Ports], y);
        else if (ports[col] > 0) mna.AddBlockAdmittance(ports[row], ports[col], y);
    }
}

/// <summary>
/// A component that can say whether it IS a fixed lumped network — values fixed by its geometry, not by frequency — and which
/// one (brief TRN-6 R-trn6-10). The SPICE deck writer writes such a component exactly as its L, C and R; a component that
/// returns null (an arm line, a dispersive section) varies with frequency and is not one. The network returned is the one the
/// component's own stamp stamps, built from the same arithmetic, never a second derivation of it.
/// </summary>
public interface ILumpedNetwork
{
    /// <summary>The network, or null when the component is not a fixed lumped network.</summary>
    LumpedNetwork? Lumped { get; }
}

/// <summary>A fixed lumped network stamped as a component: what an engine steps in the place of a part it has reduced to one.</summary>
public sealed class LumpedNetworkModel(LumpedNetwork network) : ComponentModel, ILumpedNetwork
{
    public LumpedNetwork Lumped { get; } = network;
    LumpedNetwork? ILumpedNetwork.Lumped => Lumped;
    public override int PortCount => Lumped.Ports;
    public override ModelKind Kind => ModelKind.Linear;
    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega) => Lumped.Stamp(mna, c.Nodes, omega);
}

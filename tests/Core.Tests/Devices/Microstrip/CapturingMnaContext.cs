using System.Numerics;
using CircuitRF.Core;

namespace CircuitRF.Core.Tests.Devices.Microstrip;

/// <summary>Lightweight IMnaContext test double that records every AddBlockAdmittance/AddAdmittance
/// call into a dense dictionary, keyed by (row,col) — enough to directly compare two stamps'
/// resulting admittance entries without a full MnaSystem/solve. Mirrors the shape of
/// Engine.Tests.HarmonicBalance.P1ToneTests's own CaptureMnaContext. Also records branch-current
/// Z-parameter stamps (AddBranchCurrent/AddConstraint/AddBranchConstraint — the pattern
/// <c>ZPortModel</c>/<c>MicrostripBendModel</c> use for a direct Z-matrix) into their own
/// dictionaries, so a model using EITHER stamping style can be exercised without a full
/// MnaSystem/solve.</summary>
public sealed class CapturingMnaContext : IMnaContext
{
    public Dictionary<(int Row, int Col), Complex> Entries { get; } = new();
    public Dictionary<(int Branch, int Node), Complex> NodeConstraints { get; } = new();
    public Dictionary<(int Branch, int OtherBranch), Complex> BranchConstraints { get; } = new();
    public Dictionary<(int Node, int Branch), Complex> NodeCouplings { get; } = new();
    public List<(int Branch, int NodeFrom, int NodeTo)> BranchCurrents { get; } = new();

    /// <summary>RHS entries, so a SOURCE model can be gated without a solve: the branch value a
    /// voltage source pins, and the node current an ideal current source injects.</summary>
    public Dictionary<int, Complex> SourceValues      { get; } = new();
    public Dictionary<int, Complex> CurrentInjections { get; } = new();
    private int _branchCount;

    /// <summary>
    /// How many branch-current unknowns have been allocated. Exposed because a component that
    /// stamps SEVERAL matrices — the duplexer is the only one — is gated on the count as much as on
    /// the entries: an accidental internal node shows up here and nowhere else.
    /// </summary>
    public int BranchCount => _branchCount;

    public int AddBranch() => _branchCount++;

    public void AddAdmittance(int nodeA, int nodeB, Complex y)
    {
        Add(nodeA, nodeA, y);
        Add(nodeA, nodeB, -y);
        Add(nodeB, nodeA, -y);
        Add(nodeB, nodeB, y);
    }

    public void AddBlockAdmittance(int rowNode, int colNode, Complex y) => Add(rowNode, colNode, y);

    public void AddBranchCurrent(int branch, int nodeFrom, int nodeTo)
        => BranchCurrents.Add((branch, nodeFrom, nodeTo));

    public void AddConstraint(int branch, int node, Complex coeff)
    {
        var key = (branch, node);
        NodeConstraints[key] = NodeConstraints.TryGetValue(key, out var existing) ? existing + coeff : coeff;
    }

    public void AddNodeBranchCoupling(int node, int branch, Complex coeff) => NodeCouplings[(node, branch)] = NodeCouplings.GetValueOrDefault((node, branch)) + coeff;

    public void AddBranchConstraint(int branch1, int branch2, Complex coeff)
    {
        var key = (branch1, branch2);
        BranchConstraints[key] = BranchConstraints.TryGetValue(key, out var existing) ? existing + coeff : coeff;
    }

    public void AddCurrentInjection(int node, Complex i)
        => CurrentInjections[node] =
               CurrentInjections.TryGetValue(node, out var existing) ? existing + i : i;

    public void AddSourceValue(int branch, Complex v)
        => SourceValues[branch] = SourceValues.TryGetValue(branch, out var existing) ? existing + v : v;

    /// <summary>The Y-matrix seen at <paramref name="ports"/> (0-based), every other node and every branch unknown eliminated: what a
    /// stamp IS, whichever unknowns it is written in.</summary>
    public Complex[,] Reduce(IReadOnlyList<int> ports, Func<int, int>? nodeOf = null)
    {
        int Of(int node) => nodeOf?.Invoke(node) ?? node;
        var at = new Dictionary<int, int>();                  // node -> index; branch b -> index of key -1-b
        foreach (int n in ports) at[n] = at.Count;
        int p = at.Count;
        int At(int key) => at.TryGetValue(key, out int i) ? i : at[key] = at.Count;
        var e = new List<(int R, int C, Complex V)>();
        void Put(int r, int c, Complex v) { if (r != 0 && c != 0) e.Add((At(r), At(c), v)); }
        foreach (var ((r, c), v) in Entries) Put(Of(r), Of(c), v);
        foreach (var (b, from, to) in BranchCurrents) { Put(Of(from), -1 - b, 1); Put(Of(to), -1 - b, -1); }
        foreach (var ((n, b), v) in NodeCouplings) Put(Of(n), -1 - b, v);
        foreach (var ((b, n), v) in NodeConstraints) Put(-1 - b, Of(n), v);
        foreach (var ((b, o), v) in BranchConstraints) Put(-1 - b, -1 - o, v);
        int size = at.Count;
        var m = new Complex[size, size];
        foreach (var (r, c, v) in e) m[r, c] += v;
        for (int k = size - 1; k >= p; k--)
        {
            // full pivoting over what is still to be eliminated
            int pr = k, pc = k;
            for (int r = p; r <= k; r++)
                for (int c = p; c <= k; c++)
                    if (m[r, c].Magnitude > m[pr, pc].Magnitude) (pr, pc) = (r, c);
            for (int j = 0; j < size; j++) (m[k, j], m[pr, j]) = (m[pr, j], m[k, j]);
            for (int j = 0; j < size; j++) (m[j, k], m[j, pc]) = (m[j, pc], m[j, k]);
            for (int r = 0; r < k; r++)
            {
                var f = m[r, k] / m[k, k];
                for (int c = 0; c < k; c++) m[r, c] -= f * m[k, c];
            }
        }
        var y = new Complex[p, p];
        for (int r = 0; r < p; r++) for (int c = 0; c < p; c++) y[r, c] = m[r, c];
        return y;
    }

    private void Add(int row, int col, Complex y)
    {
        if (row == 0 || col == 0) return; // ground rows/cols are dropped, matching the real engine
        var key = (row, col);
        Entries[key] = Entries.TryGetValue(key, out var existing) ? existing + y : y;
    }
}

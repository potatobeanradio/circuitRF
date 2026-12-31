// A 0 Hz mesh too large to factorise. CG needs thousands of steps a contact at the tolerance a DC row has, so a board under a shield
// cover (464,000 unknowns, 60 % of them the cover's) did not end; its factors pass 5 GB.
//
// THE ANSWER IS BOUNDED, NOT GUESSED. A body that no contact stands on, and without which every contact is joined to the same others as
// before, only lies beside other metal: ground copper beside ground copper, a lid on its walls. Taking it away raises every resistance
// between the contacts or leaves it; making it one potential lowers it or leaves it (Rayleigh's monotonicity). The truth lies between the
// two, and both are small problems. Where the two agree, their mean is the answer; where they do not, the whole is solved as before.

using System.Globalization;

namespace CircuitRF.Thermal.Conduction;

public static partial class DcConduction
{
    /// <summary>Up to this many unknowns the matrix is factorised.</summary>
    public const int FactorisedBelow = 400_000;

    /// <summary>What a larger problem is brought down to, when enough of it lies idle: the further down, the likelier that metal goes which does carry current (one
    /// of two wires to a pad), so the second is tried where the first one's bounds are apart.</summary>
    private static readonly int[] BroughtTo = [300_000, 390_000];

    /// <summary>How long the whole of a problem too large to factorise may take. It is thousands of steps a contact: minutes for a few contacts, hours for many.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    /// <summary>How far apart the two bounds may be in S for their mean to be written: 1 mΩ in series at 50 Ω.</summary>
    public const double BoundsAgree = 1e-5;

    /// <summary><see cref="Solve"/>, with the bodies that hardly carry current bounded instead of solved where the problem is too large to
    /// factorise. <paramref name="name"/> names a region in the notes.</summary>
    public static DcConductionResult SolveLarge(DcConductionProblem p, Func<int, string> name, CancellationToken ct = default, int above = FactorisedBelow, int? to = null)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(name);
        int before = -1, stay = 0;
        foreach (int down in to is { } one ? [one] : BroughtTo)
        {
            (var left, var nodes, stay) = Idle(p, above, down, ct);
            if (stay <= above && left.Count == 0) return Solve(p, ct);      // small enough as it is
            if (left.Count == 0 || left.Count == before) continue;
            before = left.Count;
            if (Bounded(p, name, left, nodes, ct) is { } r) return r;
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Longest);
        try { return Solve(p, limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(null, $"The conductors' mesh is too large for a 0 Hz solve ({p.Mesh.NodeCount.ToString("N0", CultureInfo.InvariantCulture)} nodes): it was not done after {Longest.TotalMinutes:0} minutes.", [], 0, 0, Longest.TotalMilliseconds);
        }
    }

    /// <summary>The mean of the solve without <paramref name="left"/> and of the one with each as a perfect conductor; null where they are apart.</summary>
    private static DcConductionResult? Bounded(DcConductionProblem p, Func<int, string> name, List<int> left, HashSet<int>[] nodes, CancellationToken ct)
    {
        var without = p with { RegionSigma = [.. p.RegionSigma.Select((s, r) => left.Contains(r) ? null : s)] };
        var open = Solve(without, ct);
        var ideal = Solve(without with { Ties = [.. p.Ties, .. left.Select(r => (IReadOnlyList<int>)[.. nodes[r]])] }, ct);
        if (open.S is not { } a || ideal.S is not { } b) return null;
        int n = a.GetLength(0);
        double apart = 0;
        var s = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++) { apart = Math.Max(apart, Math.Abs(a[i, j] - b[i, j])); s[i, j] = (a[i, j] + b[i, j]) / 2; }
        if (!(apart <= BoundsAgree)) return null;
        string some = string.Join(", ", left.Take(4).Select(r => $"'{name(r)}'")) + (left.Count > 4 ? $" and {left.Count - 4} more" : "");
        return new(s, null, [.. open.Notes, $"{left.Count} conductor(s) that lie beside other metal and hold no contact are not solved ({some}): once left out and once as perfect conductors, " +
            $"S differs by {apart.ToString("G2", CultureInfo.InvariantCulture)} at most, and the mean is written."], open.Unknowns, open.Elements, open.ElapsedMs + ideal.ElapsedMs);
    }

    /// <summary>The regions to leave out, largest first until <paramref name="to"/> nodes stay, every region's nodes, and how many nodes stay; none is left out at or below <paramref name="above"/>.</summary>
    private static (List<int> Left, HashSet<int>[] Nodes, int Stay) Idle(DcConductionProblem p, int above, int to, CancellationToken ct)
    {
        var m = p.Mesh;
        int nn = m.NodesPerTet, nf = m.NodesPerTriangle, n = m.NodeCount + p.VirtualNodes;
        var nodes = new HashSet<int>[p.RegionSigma.Count];
        for (int r = 0; r < nodes.Length; r++) nodes[r] = [];
        bool Conducts(int r) => r < nodes.Length && p.RegionSigma[r] is { } s && s > 0 && double.IsFinite(s);
        for (int e = 0; e < m.TetCount; e++)
            if (Conducts(m.TetRegion[e])) for (int k = 0; k < nn; k++) nodes[m.TetRegion[e]].Add(m.Tets[nn * e + k]);
        var times = new int[n];
        foreach (var set in nodes) foreach (int v in set) times[v]++;
        int stay = times.Count(t => t > 0);
        var left = new List<int>();
        if (stay <= above) return (left, nodes, stay);

        var contacts = p.Ports.SelectMany(q => new[] { q.Positive, q.Negative }).Concat(p.Resistors.SelectMany(r => new[] { r.A, r.B })).Where(c => c.Count > 0).ToList();
        var held = contacts.SelectMany(c => c).ToHashSet();
        // which contacts are joined, without some regions
        int[] Joined(HashSet<int> gone)
        {
            ct.ThrowIfCancellationRequested();
            var u = new UnionFind(n);
            for (int e = 0; e < m.TetCount; e++)
                if (Conducts(m.TetRegion[e]) && !gone.Contains(m.TetRegion[e])) for (int k = 1; k < nn; k++) u.Union(m.Tets[nn * e], m.Tets[nn * e + k]);
            for (int t = 0; t < m.TriangleCount; t++)
                if (p.SheetConductance.ContainsKey(m.TriangleTag[t])) for (int k = 1; k < nf; k++) u.Union(m.Triangles[nf * t], m.Triangles[nf * t + k]);
            foreach (var set in p.Ties.Concat(contacts)) foreach (int v in set) u.Union(set[0], v);
            foreach (var r in p.Resistors) if (r.A.Count > 0 && r.B.Count > 0) u.Union(r.A[0], r.B[0]);
            var first = new Dictionary<int, int>();
            return [.. contacts.Select((c, i) => first.TryGetValue(u.Find(c[0]), out int f) ? f : first[u.Find(c[0])] = i)];
        }
        var whole = Joined([]);
        var gone = new HashSet<int>();
        foreach (int r in Enumerable.Range(0, nodes.Length).Where(r => nodes[r].Count > 0 && !nodes[r].Overlaps(held)).OrderByDescending(r => nodes[r].Count))
        {
            if (stay <= to) break;
            gone.Add(r);
            if (!Joined(gone).SequenceEqual(whole)) { gone.Remove(r); continue; }
            left.Add(r);
            foreach (int v in nodes[r]) if (--times[v] == 0) stay--;
        }
        return stay <= above ? (left, nodes, stay) : ([], nodes, stay);
    }
}

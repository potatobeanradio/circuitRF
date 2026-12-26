// Differential pairs in the impedance review: which traces run as one, and where a trace's partner is at each cut. Found from the
// centre lines, before any scope drops a trace, so a pair with one strip in scope is still a pair.

using System.Text.RegularExpressions;

namespace CircuitRF.Design.Layout.Em;

public static partial class TraceImpedanceAnalysis
{
    /// <summary>A pair's widths agree to within this.</summary>
    private const double PairWidthTolerance = 0.05;

    /// <summary>Two traces further apart than this many widths are not taken for a pair.</summary>
    private const double PairGapWidths = 3;

    /// <summary>A third trace of the same width within this many of the pair's gaps makes it a bus.</summary>
    private const double BusGaps = 1.5;

    /// <summary>The trace that runs beside another as its pair, and the gap between them, DBU.</summary>
    private sealed record PairLink(ChainWork Partner, double Gap);

    [GeneratedRegex(@"^(?<stem>.+?)(?<sep>[_\-.]?)(?<end>P|N|\+|-|POS|NEG)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PairNet();

    /// <summary>The two names are one signal's two halves: D_P and D_N, CLK+ and CLK-.</summary>
    internal static bool ArePairNets(string? a, string? b)
    {
        if (a is null || b is null || PairNet().Match(a) is not { Success: true } ma || PairNet().Match(b) is not { Success: true } mb) return false;
        string Stem(Match m) => m.Groups["stem"].Value + m.Groups["sep"].Value;
        string ea = ma.Groups["end"].Value.ToUpperInvariant(), eb = mb.Groups["end"].Value.ToUpperInvariant();
        return string.Equals(Stem(ma), Stem(mb), StringComparison.OrdinalIgnoreCase)
            && (ea, eb) is ("P", "N") or ("N", "P") or ("+", "-") or ("-", "+") or ("POS", "NEG") or ("NEG", "POS");
    }

    /// <summary>Marks the chains of <paramref name="lw"/> that run in pairs: equal widths, side by side at a steady gap for most of the
    /// shorter one, each the other's nearest, with no third like them as near. Net names that say so stand in for the last two.</summary>
    private static void FindPairs(LayerWork lw, int dbuPerMicron, Func<ChainWork, string?> netOf)
    {
        var chains = lw.Chains;
        if (chains.Count < 2) return;
        var widths = chains.Select(c => DominantWidth(c, dbuPerMicron)).ToArray();
        var lengths = chains.Select(ChainLength).ToArray();
        var boxes = chains.Select(c => (X0: c.Pieces.Min(p => Math.Min(p.Piece.Ax, p.Piece.Bx)), Y0: c.Pieces.Min(p => Math.Min(p.Piece.Ay, p.Piece.By)),
                                        X1: c.Pieces.Max(p => Math.Max(p.Piece.Ax, p.Piece.Bx)), Y1: c.Pieces.Max(p => Math.Max(p.Piece.Ay, p.Piece.By)))).ToArray();

        var beside = new Dictionary<(int, int), double>();   // the gap, for each two that run side by side
        var order = Enumerable.Range(0, chains.Count).OrderBy(i => boxes[i].X0).ToArray();
        for (int m = 0; m < order.Length; m++)
            for (int n = m + 1; n < order.Length; n++)
            {
                int i = order[m], j = order[n];
                double w = Math.Max(widths[i], widths[j]), near = (PairGapWidths + 1) * w;
                // Sorted by their left edges; a wider one further on may still be near, so only its own width decides
                if (boxes[j].X0 > boxes[i].X1 + (PairGapWidths + 1) * Math.Max(widths[i], lw.MaxWidth)) break;
                if (Math.Abs(widths[i] - widths[j]) > PairWidthTolerance * w) continue;
                if (boxes[j].X0 > boxes[i].X1 + near || boxes[j].Y0 > boxes[i].Y1 + near || boxes[i].Y0 > boxes[j].Y1 + near) continue;
                if (GapBetween(chains[i], chains[j], Math.Min(lengths[i], lengths[j]), w) is { } gap) beside[(Math.Min(i, j), Math.Max(i, j))] = gap;
            }
        if (beside.Count == 0) return;

        var next = Enumerable.Range(0, chains.Count).Select(_ => new List<(int Other, double Gap)>()).ToArray();
        foreach (var ((i, j), gap) in beside) { next[i].Add((j, gap)); next[j].Add((i, gap)); }
        foreach (var list in next) list.Sort((p, q) => p.Gap.CompareTo(q.Gap));

        var nets = new Dictionary<int, string?>();
        string? Net(int i) => nets.TryGetValue(i, out var name) ? name : nets[i] = netOf(chains[i]);
        void Link(int i, int j, double gap) { chains[i].Pair = new(chains[j], gap); chains[j].Pair = new(chains[i], gap); }

        foreach (var ((i, j), gap) in beside.OrderBy(b => b.Value))
            if (chains[i].Pair is null && chains[j].Pair is null && ArePairNets(Net(i), Net(j))) Link(i, j, gap);
        foreach (var ((i, j), gap) in beside)
        {
            if (chains[i].Pair is not null || chains[j].Pair is not null || next[i][0].Other != j || next[j][0].Other != i) continue;
            bool Crowded(int k, int other) => next[k].Any(q => q.Other != other && q.Gap < BusGaps * gap);
            if (!Crowded(i, j) && !Crowded(j, i)) Link(i, j, gap);
        }
    }

    /// <summary>The gap between two chains that run side by side, DBU: null unless they do for half of <paramref name="shorter"/>, at a gap
    /// that holds.</summary>
    private static double? GapBetween(ChainWork a, ChainWork b, double shorter, double width)
    {
        var runs = new List<(double Length, double Gap)>();
        foreach (var (p, _) in a.Pieces)
            foreach (var (q, _) in b.Pieces)
                if (Alongside(p, q) is { } side && side.Gap > 0 && side.Gap <= PairGapWidths * width) runs.Add(side);
        double total = runs.Sum(r => r.Length);
        if (total < 0.5 * shorter || total < 5 * width) return null;
        runs.Sort((r, s) => r.Gap.CompareTo(s.Gap));
        double half = 0, gap = runs[^1].Gap;
        foreach (var r in runs) if ((half += r.Length) >= total / 2) { gap = r.Gap; break; }
        return runs.Where(r => Math.Abs(r.Gap - gap) <= 0.15 * gap).Sum(r => r.Length) >= 0.8 * total ? gap : null;
    }

    /// <summary>How much of two parallel pieces is side by side, and the gap there.</summary>
    private static (double Length, double Gap)? Alongside(Piece p, Piece q)
    {
        double lp = p.Length, lq = q.Length, dx = (p.Bx - p.Ax) / lp, dy = (p.By - p.Ay) / lp;
        if (Math.Abs(dx * (q.By - q.Ay) - dy * (q.Bx - q.Ax)) > 0.05 * lq) return null;   // 3°
        double s0 = (q.Ax - p.Ax) * dx + (q.Ay - p.Ay) * dy, s1 = (q.Bx - p.Ax) * dx + (q.By - p.Ay) * dy;
        double over = Math.Min(lp, Math.Max(s0, s1)) - Math.Max(0, Math.Min(s0, s1));
        if (over <= 0) return null;
        double d = Math.Abs((0.5 * (q.Ax + q.Bx) - p.Ax) * -dy + (0.5 * (q.Ay + q.By) - p.Ay) * dx);
        return (over, d - 0.5 * (p.Width + q.Width));
    }

    /// <summary>The partner's copper on the cut through (<paramref name="x"/>, <paramref name="y"/>), or null where it has turned away.</summary>
    private static (double A, double B)? PartnerAt(PairLink pair, TraceCopper copper, double x, double y, double ux, double uy, double width)
    {
        (double T, double W)? at = null;
        foreach (var (q, _) in pair.Partner.Pieces)
        {
            double l = q.Length, dx = (q.Bx - q.Ax) / l, dy = (q.By - q.Ay) / l;
            if (Math.Abs(dx * ux + dy * uy) > 0.05) continue;   // not parallel to this trace
            double t = (q.Ax - x) * ux + (q.Ay - y) * uy, s = (x - q.Ax) * dx + (y - q.Ay) * dy;
            if (s < -0.5 * width || s > l + 0.5 * width || Math.Abs(t) > width + 3 * pair.Gap) continue;
            if (at is null || Math.Abs(t) < Math.Abs(at.Value.T)) at = (t, q.Width);
        }
        if (at is not { } p) return null;
        foreach (var (a, b) in copper.Intervals(x, y, ux, uy, Math.Abs(p.T) + 2 * width))
            if (a <= p.T && b >= p.T && b - a <= 1.5 * p.W && (a >= 0.5 * width || b <= -0.5 * width)) return (a, b);
        return null;
    }
}

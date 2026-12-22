using System.Globalization;
using CircuitRF.Core.Design;
using CircuitRF.Engine;
using CircuitRF.Engine.HarmonicBalance;

namespace CircuitRF.Design.Circuit;

/// <summary>One analysis of a run, sized before it runs.</summary>
/// <param name="Points">Sweep points, frequencies or loads, as its own line counts them.</param>
/// <param name="MemoryBytes">Its matrices and the results kept; null: it cannot be known before solving.</param>
public sealed record AnalysisEstimate(string Name, string Line, long Points, long? MemoryBytes);

/// <summary>
/// brief-em3d-146 R-em3d146-6 — what a circuit run would need, from its plan, with nothing solved: the size of what it elaborates to, the
/// points it has, and from them the memory of the matrices and of the results it keeps. A figure that only the solve can give is said
/// to be unknown, never guessed.
/// </summary>
public sealed record CircuitRunEstimate(int Nodes, int Components, int NonlinearNodes, IReadOnlyList<AnalysisEstimate> Analyses, long Points)
{
    /// <summary>What circuitRF itself has in use before it solves anything.</summary>
    public const long Program = 400_000_000;

    /// <summary>The most a bounded harmonic-balance matrix may be and still be counted as known: above it the bound says too little.</summary>
    private const long Bounded = 2_000_000_000;

    /// <summary>The whole run's memory, or null when an analysis of it cannot be known.</summary>
    public long? MemoryBytes => Analyses.Any(a => a.MemoryBytes is null) ? null : Program + Analyses.Sum(a => a.MemoryBytes!.Value);

    public static CircuitRunEstimate? Of(RunPlan plan)
    {
        if (plan.Nl is not { } nl || plan.Tb is not { } tb) return null;
        // Every node and every branch current: a component has at most one branch a port.
        long n = nl.Nodes.Count + nl.Components.Count;
        int workers = Environment.ProcessorCount, ports = nl.Components.Count(c => c.Model is CircuitRF.Core.Devices.PortModel or CircuitRF.Core.Devices.TermModel);
        var list = new List<AnalysisEstimate>();
        for (int i = 0; i < plan.Analyses.Count; i++)
        {
            var pa = plan.Analyses[i];
            long points = Math.Max(1, pa.WorkUnits);
            list.Add(new(pa.ResultName, i < plan.Lines.Count ? plan.Lines[i] : pa.ResultName, points,
                         pa.Em is not null || pa.EmRefusal is not null ? null : Memory(pa.Typed, points)));
        }
        return new(nl.Nodes.Count, nl.Components.Count, nl.NonlinearNodes.Count, list, plan.TotalWorkUnits);

        long? Memory(Analysis? analysis, long points)
        {
            if (analysis is ParametricSweepAnalysis sweep)
                return ChainSelector.BaseOfChain(sweep, tb) is { } b && b is not ParametricSweepAnalysis && Memory(b, 1) is { } each ? each + Kept(b) * points : null;
            return analysis switch
            {
                DcAnalysis => n * n * 16 + Kept(analysis),
                SParameterAnalysis { } => n * n * 32 * Math.Min(workers, points) + Kept(analysis) * points,
                HarmonicBalanceAnalysis hb => Harmonics(hb) is { } k && Square(Math.Max(1, nl.NonlinearNodes.Count) * 2 * k) is var m && m <= Bounded
                    ? m + n * n * 32 + Kept(analysis) : null,
                null => n * n * 32 * Math.Min(workers, points) + (long)ports * ports * 16 * points,
                _ => null,
            };
        }

        long Square(long u) => u * u * 16;

        // What one point of it keeps: each node and branch at each frequency, or the network parameters.
        long Kept(Analysis a) => a switch
        {
            HarmonicBalanceAnalysis hb => n * 16 * (Harmonics(hb) ?? 1) * 4,
            SParameterAnalysis => (long)Math.Max(1, ports) * Math.Max(1, ports) * 16 * 4,
            _ => n * 16 * 4,
        };

        long? Harmonics(HarmonicBalanceAnalysis hb)
        {
            var p = HbEngine.Resolve(hb, nl.ResolvedGlobals, nl.GlobalsWithExplicitUnit);
            int tones = p.ToneFreqsHz.Length;
            if (tones <= 1) return p.MaxHarmonic + 1;
            long products = 1;
            for (int t = 0; t < tones; t++) { products *= 2 * p.MaxMixOrder + 1; if (products > 100_000) return null; }
            return products / 2 + 1;
        }
    }

    public string Sentence => string.Create(CultureInfo.InvariantCulture,
        $"{Nodes} nodes, {Components} components, {Points:N0} points; memory {(MemoryBytes is { } b ? "about " + Em3d.MachineMemory.Format(b) : "unknown before solving")}.");
}

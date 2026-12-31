// Where a report's numbers come from, so that a reader gets them again: the placed bench each was run on, what was asked of it, and what a result holds
// beyond the components of the placed schematic. A number the Designer works out itself, from such a run, is listed as that.

namespace CircuitRF.PaDesign.Plugin;

internal static class ReportAgain
{
    /// <summary>A placed bench the report ran.</summary>
    /// <param name="What">The numbers, in a few words.</param>
    /// <param name="Set">What was asked of it that it does not hold as placed; empty for nothing.</param>
    /// <param name="Else">What the numbers were run on where that is not the solves the report stands on.</param>
    /// <param name="Edited">What was changed in it by hand; null for nothing.</param>
    internal sealed record Bench(string What, string Cell, string Analysis, string Set = "", string? Else = null, string? Edited = null);

    internal static readonly string[] Columns = ["Numbers", "Bench", "Analysis", "Set for this report", "As placed"];

    internal static string[] Row(Bench b) => [b.What, b.Cell, b.Analysis, b.Set, string.Join("; ", new[] { b.Else, b.Edited }.OfType<string>()) is { Length: > 0 } s ? s : "yes"];

    /// <summary>What a result holds beyond the components of the placed schematic.</summary>
    internal static List<string[]> Beyond(bool any3d, IReadOnlyList<EmSolves> solves, bool held)
    {
        var rows = new List<string[]> { new[] { EmStep.EqModel, "Nothing. Bond wires are the wBond component, lines and vias the microstrip components, all in the placed schematic." } };
        if (!any3d) return rows;
        foreach (var s in solves) rows.Add([$"{EmStep.EmModel}: {s.Title}", $"An S-parameter block (SnP) solved by {s.Solver}{(s.Wires.Length > 0 ? $", wires {s.Wires}" : "")}, in place of its lines{(s.Wires.Length > 0 ? " and wBonds" : "")}."]);
        rows.Add(["Held difference, final less quick", held ? "Not in any number here. Rematch adds it to a quick solve while it searches." : "None."]);
        return rows;
    }

    /// <summary>What the Designer works out itself from the runs above, which no bench gives.</summary>
    internal static string Own(double paprDb, double averageDbm, bool heat) =>
        $"Worked out by the Designer, not by a bench: efficiency with the signal (the one-tone sweep weighted over a signal {F(paprDb, "0.0")} dB peak to average at {F(averageDbm, "0.0")} dBm), values between two drives of a sweep, μ"
        + (heat ? ", and the temperatures (from each wire's and line's current)" : "") + ".";

    private static string F(double v, string fmt) => v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);
}

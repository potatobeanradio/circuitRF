using System.Collections.Generic;
using CircuitRF.Core.Matching;

namespace CircuitRF.Design.Smith;

/// <summary>
/// A Match Designer solution as a Smith Chart cascade — the one translation both the Designer's Smith
/// panel and its "Open in Smith Chart" button use, so the path the panel draws is the path the Smith
/// tool opens on.
/// </summary>
/// <remarks>
/// <para><b>The walk runs from Term 1 to Term 2</b>, the orientation the schematic copy-and-paste route
/// already takes (the paste's generator is the lowest-numbered termination): Term 1's resistance is
/// the generator, Term 2's is the chart's Z₀, and the elements follow in the order the Designer draws
/// them. The last node is then the impedance Term 2 looks into, whose Γ against Z₀ is the Designer's
/// S22 — of equal magnitude to its S11 for the lossless ladder it designs.</para>
///
/// <para>The values are the network's own, unrounded. A shunt inductor carrying a DC block (match.md
/// §22) is the series L–C branch to ground it is, the Smith tool's shunt <c>Slc</c>.</para>
///
/// <para>Throws no message of its own: every input is a solved network, and an empty one is an empty
/// cascade.</para>
/// </remarks>
public static class SmithMatchCascade
{
    /// <param name="ordered">The elements in drawing order, Term 1 first (the Designer's
    /// <c>MatchLadderLayout.DisplayOrder</c>).</param>
    /// <param name="r1Ohm">Term 1's resistance — the generator.</param>
    /// <param name="r2Ohm">Term 2's resistance — the chart's reference impedance.</param>
    /// <param name="rowFrequenciesHz">The generator rows, ascending. The design frequency is the
    /// middle row, so a band-centre frequency belongs in the middle.</param>
    public static SmithDesign FromMatch(IReadOnlyList<MatchElement> ordered, double r1Ohm, double r2Ohm,
                                        IReadOnlyList<double> rowFrequenciesHz, string name = "")
    {
        var d = new SmithDesign { Name = name };
        d.Chart.Z0Ohm = r2Ohm;
        foreach (double f in rowFrequenciesHz)
            d.Generator.Rows.Add(new SmithGeneratorRow { FrequencyHz = f, ResistanceOhm = r1Ohm });

        foreach (var e in ordered)
        {
            bool isL = e.Type == ElementType.L;
            var kind = isL && e.IsShunt && e.DcBlock > 0.0 ? SmithElementKind.Slc
                     : isL ? SmithElementKind.L : SmithElementKind.C;
            var el = new SmithElement
            {
                Kind = kind,
                Placement = e.IsShunt ? SmithPlacement.Shunt : SmithPlacement.Series,
                Name = e.Name,
                ActiveParameter = SmithComponentMap.DefaultParameter(kind),
            };
            if (isL) el.Values.LHenry = e.Value; else el.Values.CFarad = e.Value;
            if (kind == SmithElementKind.Slc) el.Values.CFarad = e.DcBlock;
            d.Elements.Add(el);
        }
        return d;
    }
}

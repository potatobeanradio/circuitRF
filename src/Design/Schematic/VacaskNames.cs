using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CircuitRF.Core.Netlist.Vacask;

namespace CircuitRF.Design.Schematic;

/// <summary>
/// A translated VACASK deck under the deck's own instance names (<see cref="VacaskDeckReader"/> made up the ones it was read
/// under), with the two things its text could not say in SPICE: a port that also drives a tone, and one device holding a
/// current and a charge.
/// </summary>
internal static class VacaskNames
{
    public static SubcircuitTranslation Restore(SubcircuitTranslation t, VacaskDeckText deck)
    {
        var elements = new List<SubcircuitElement>(t.Elements.Count);
        foreach (var e in t.Elements)
        {
            var named = Named(e, deck);
            if (elements.Count > 0 && Joined(elements[^1], named) is { } one) elements[^1] = one;
            else elements.Add(named);
        }
        return t with { Elements = elements };
    }

    private static SubcircuitElement Named(SubcircuitElement e, VacaskDeckText deck)
    {
        string? unknown = e.NotRecognised is null ? null : deck.Unknown.GetValueOrDefault(e.InstanceName) ?? deck.RestoreNames(e.NotRecognised);
        foreach (var p in e.Parameters) p.Expression = deck.RestoreNames(p.Expression);
        var named = e with { InstanceName = deck.RestoreNames(e.InstanceName), NotRecognised = unknown, Notes = [.. e.Notes.Select(deck.RestoreNames)] };
        if (e.Symbol != SymbolKind.Term || !deck.TonePorts.TryGetValue(e.InstanceName, out var tone)) return named;

        // V = √(8·Pavl·Z) at the port's own source, so the power it has available is V²/(8·Z)
        string watts = $"({tone.Amplitude})^2/(8*({tone.Impedance}))", dbm = $"10*log10(1000*{watts})";
        if (double.TryParse(tone.Amplitude, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            && double.TryParse(tone.Impedance, NumberStyles.Float, CultureInfo.InvariantCulture, out double z) && v != 0 && z > 0)
            dbm = Math.Round(10 * Math.Log10(1000 * v * v / (8 * z)), 9).ToString("R", CultureInfo.InvariantCulture);
        string degrees = tone.PhaseDegrees;
        if (degrees.EndsWith("-90", StringComparison.Ordinal) && double.TryParse(degrees[..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out double sine))
            degrees = (sine - 90).ToString("R", CultureInfo.InvariantCulture);
        return named with
        {
            Symbol = SymbolKind.P1Tone,
            Parameters =
            [
                .. named.Parameters.Where(p => p.Name is "Num" or "Z"),
                Row("Pavl", dbm, "dBm"),
                ModelCardCellBuilder.ImportedParameter(SymbolKind.P1Tone, "Freq", tone.Frequency),
                Row("Phase", degrees, "deg"),
            ],
        };
    }

    private static EditableParameter Row(string name, string expression, string unit)
    {
        var row = ModelCardCellBuilder.ImportedParameter(SymbolKind.P1Tone, name, expression);
        row.Unit = unit;
        return row;
    }

    /// <summary>The two halves <see cref="VacaskDeckReader"/> writes <c>i=I+ddt(Q)</c> as, back in one device when both sense the same pairs.</summary>
    private static SubcircuitElement? Joined(SubcircuitElement still, SubcircuitElement charge)
    {
        if (still.Symbol != SymbolKind.Sdd || charge.Symbol != SymbolKind.Sdd || charge.InstanceName != still.InstanceName + "_q") return null;
        if (!still.Nets.SequenceEqual(charge.Nets)) return null;
        static IEnumerable<string> Controls(SubcircuitElement e) => e.Parameters.Where(p => p.Name.StartsWith("C[", StringComparison.Ordinal)).Select(p => p.Expression);
        if (!Controls(still).SequenceEqual(Controls(charge))) return null;
        return charge.Parameters.FirstOrDefault(p => p.Name == "I[1,1]") is { } q ? still with { Parameters = [.. still.Parameters, q] } : null;
    }
}

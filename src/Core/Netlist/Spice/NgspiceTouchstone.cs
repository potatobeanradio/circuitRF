using RfCore;

namespace CircuitRF.Core.Netlist.Spice;

/// <summary>
/// What ngspice's own Touchstone reader (its <c>xfer</c> code model) is known to get wrong without saying so. circuitRF hands it the file as it is
/// and never repairs one, so a run on such a file goes ahead with this as its warning. Measured on ngspice 47; the reader is the same in 41.
/// </summary>
public static class NgspiceTouchstone
{
    /// <summary>The sentence for <paramref name="path"/>, or null when ngspice reads it right.</summary>
    /// <param name="frequencies">False for an operating point, which takes the first row whatever the unit.</param>
    public static string? Bug(string path, SNP data, bool frequencies)
    {
        string file = Path.GetFileName(path);
        if (data.Type != MatrixType.S) return $"ngspice reads {file}'s {data.Type}-parameters as S-parameters.";
        if (OrderOrTriangle(path) is { } v2) return $"ngspice ignores {v2} in {file}, a Touchstone 2 file, and reads its entries in the wrong order.";
        // the reader works out the unit's multiplier and never uses it
        if (frequencies && data.FreqUnit != FrequencyUnit.Hz)
            return $"ngspice ignores the {data.FreqUnit} in {file} and reads its frequencies as Hz, so it uses the last row at every frequency. "
                 + "Save the file in Hz, or set Touchstone to snp2le or fit.";
        return null;
    }

    /// <summary>A Touchstone 2 keyword that changes the order of the entries, as the file writes it. ngspice skips every keyword line.</summary>
    private static string? OrderOrTriangle(string path)
    {
        foreach (string raw in File.ReadLines(path))
        {
            string l = raw.Trim();
            if (l.Length == 0 || l[0] is '!' or '#') continue;
            if (l[0] != '[') return null;      // the data has begun: a version 1 file, or nothing found
            if (l.StartsWith("[Two-Port", StringComparison.OrdinalIgnoreCase) && l.EndsWith("12_21", StringComparison.Ordinal)) return l;
            if (l.StartsWith("[Matrix Format]", StringComparison.OrdinalIgnoreCase) && !l.EndsWith("Full", StringComparison.OrdinalIgnoreCase)) return l;
        }
        return null;
    }
}

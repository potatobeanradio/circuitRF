// Which pads of a package belong to which port of the part: the last segment of a built-in footprint reference.
//
//     smt:DFN-6x5-8@N:4/5-9/1-3      port 1 is pad 4, port 2 is pads 5 to 9, port 3 is pads 1 to 3
//
// Ports in order, separated by '/'; a port's pads are numbers and ranges separated by ','. A pad no port names is soldered
// down and connected to nothing. With no assignment, pad k is port k.

using System.Globalization;

namespace CircuitRF.Design.Layout.Footprints;

public static class PadAssignment
{
    /// <summary>
    /// Reads <paramref name="text"/> against a package of <paramref name="padCount"/> pads. Total: the pads of each port in port
    /// order, each ascending, or a sentence saying what is wrong.
    /// </summary>
    public static bool TryParse(string? text, int padCount, out IReadOnlyList<IReadOnlyList<int>> ports, out string? refusal)
    {
        ports = [];
        var result = new List<IReadOnlyList<int>>();
        var owner = new Dictionary<int, int>();
        foreach (string group in (text ?? "").Split('/'))
        {
            int port = result.Count + 1;
            var pads = new SortedSet<int>();
            foreach (string item in group.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                string[] ends = item.Split('-', StringSplitOptions.TrimEntries);
                if (ends.Length > 2 || !Number(ends[0], out int from) || !Number(ends[^1], out int to))
                { refusal = $"'{item}' is not a pad number or range."; return false; }
                if (from > to) (from, to) = (to, from);
                if (from < 1 || to > padCount)
                { refusal = $"'{item}': the pads are 1 to {padCount}."; return false; }
                for (int pad = from; pad <= to; pad++)
                {
                    if (owner.TryGetValue(pad, out int other) && other != port)
                    { refusal = $"pad {pad} is in port {other} and port {port}."; return false; }
                    owner[pad] = port;
                    pads.Add(pad);
                }
            }
            if (pads.Count == 0) { refusal = $"port {port} has no pad."; return false; }
            result.Add([.. pads]);
        }
        ports = result;
        refusal = null;
        return true;

        static bool Number(string s, out int n) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }

    /// <summary>The one spelling of an assignment, so two references that mean the same thing are the same text: pads
    /// ascending, runs of them as ranges. Null for pad k being port k throughout, which needs no assignment.</summary>
    public static string? Canonical(IReadOnlyList<IReadOnlyList<int>> ports, int padCount)
        => ports.Count == padCount && ports.Select((p, i) => p.Count == 1 && p[0] == i + 1).All(same => same)
            ? null : string.Join('/', ports.Select(Pads));

    /// <summary><c>1-3,9</c> for pads 1, 2, 3 and 9.</summary>
    public static string Pads(IReadOnlyList<int> pads)
    {
        var runs = new List<string>();
        for (int i = 0; i < pads.Count;)
        {
            int j = i;
            while (j + 1 < pads.Count && pads[j + 1] == pads[j] + 1) j++;
            runs.Add(i == j ? Text(pads[i]) : Text(pads[i]) + "-" + Text(pads[j]));
            i = j + 1;
        }
        return string.Join(',', runs);

        static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);
    }
}

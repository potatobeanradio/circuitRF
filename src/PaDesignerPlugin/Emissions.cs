// What a spectrum puts into a stated bandwidth, and a base station's emission limit outside its channel: dBm/MHz, not a ratio to the carrier.
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign.Plugin;

internal static class Emissions
{
    /// <summary>The carrier a DPD run was made with: its channel, and what its adjacent-channel ratio is measured over. Runs saved before it was a setting had 20 MHz.</summary>
    internal static NrCarrier Carrier(JsonObject run) => new((double?)run["channel"] ?? 20);

    /// <summary>The power in <paramref name="width"/> MHz round <paramref name="centre"/>, dBm, of a spectrum whose whole is <paramref name="pout"/> dBm.</summary>
    internal static double Dbm(double[] offset, double[] db, double pout, double centre, double width)
    {
        double all = 0, band = 0;
        int bins = 0;
        for (int i = 0; i < offset.Length; i++)
        {
            double p = Math.Pow(10, db[i] / 10);
            all += p;
            if (offset[i] >= centre - width / 2 && offset[i] < centre + width / 2) { band += p; bins++; }
        }
        return bins == 0 ? double.NaN : pout + 10 * Math.Log10(band / all);
    }

    /// <summary>One DPD run's state in 1 MHz, dBm, the worse side: <paramref name="from"/> MHz from the channel's edge, and the most anywhere past the first
    /// 1 MHz outside it, where a narrower bandwidth is allowed.</summary>
    internal static (double At, double Worst) Of(JsonObject run, int state, double from)
    {
        double[] D(string key) => [.. ((JsonArray)run[key]!).Select(v => (double)v!)];
        double[] offset = D("offset"), db = D(state == 0 ? "before" : "after");
        double pout = (double?)run["states"]?[state]?["poutDbm"] ?? double.NaN, edge = Carrier(run).ChannelMHz / 2;
        double Both(double at) => Math.Max(Dbm(offset, db, pout, -at, 1), Dbm(offset, db, pout, at, 1));
        double most = double.NegativeInfinity;
        for (double at = edge + 1.5; at + 0.5 <= offset[^1]; at += 0.5) most = Math.Max(most, Both(at));
        return (Both(edge + from), most);
    }
}

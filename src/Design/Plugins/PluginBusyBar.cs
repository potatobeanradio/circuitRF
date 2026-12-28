using System.Text.Json.Nodes;

namespace CircuitRF.Design.Plugins;

// A long host call's own part of the busy bar.
public sealed partial class PluginHostServices
{
    /// <summary>A call's <c>progress</c>, <c>[from, to]</c>: the run moves the bar over that part of it. The text stays the plugin's own
    /// (<c>progressText</c>), with the count after it. Null when the call gave no part, or not one between 0 and 1.</summary>
    private static Action<long, long>? Part(JsonObject call, Action<double, string?>? bar)
    {
        if (bar is null || call["progress"] is not JsonArray { Count: 2 } a || a[0] is not JsonValue v0 || a[1] is not JsonValue v1
            || !v0.TryGetValue(out double from) || !v1.TryGetValue(out double to) || !(from >= 0) || !(to >= from) || !(to <= 1)) return null;
        string? text = Text(call, "progressText");
        object gate = new();
        double most = 0;
        return (done, total) =>
        {
            if (total <= 0) return;
            // points finish out of order, and the bar only goes forward
            lock (gate)
            {
                most = Math.Max(most, Math.Clamp((double)done / total, 0, 1));
                bar(from + (to - from) * most, text is null || total == 1 ? text : $"{text}, {done} of {total}");
            }
        };
    }
}

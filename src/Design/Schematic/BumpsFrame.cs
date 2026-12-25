using System.Collections.Concurrent;
using CircuitRF.Core.Devices;

namespace CircuitRF.Design.Schematic;

/// <summary>Where a <c>BUMPS</c> draws its nets: a column for each, in the map's order, the part's pin above and the board's below.</summary>
/// <param name="Key">The same nets and counts give the same text.</param>
public sealed record BumpsFrame(string Key, IReadOnlyList<(string Net, int Count, float X)> Nets, float HalfWidth, (string Name, float LocalX, float LocalY)[] Pins)
{
    public const float PinY = 200;

    private static readonly ConcurrentDictionary<string, BumpsFrame> Made = new(StringComparer.Ordinal);

    public static BumpsFrame Default => Of(BumpMap.Default);

    /// <summary>The frame of a map; of one that does not read, the default's: the run refuses such a map by name.</summary>
    public static BumpsFrame Of(string map)
    {
        if (BumpMap.Parse(map.Length == 0 ? BumpMap.Default : map, out _) is not { } read) return map == BumpMap.Default ? throw new InvalidOperationException() : Default;
        var nets = read.Nets.Select(n => (Net: n, Count: read.Bumps.Count(b => b.Net == n))).ToList();
        return Made.GetOrAdd(string.Join('|', nets.Select(n => $"{n.Net}\u00d7{n.Count}")), key =>
        {
            // Columns on the grid, wide enough for the longest name at its size.
            float pitch = Math.Max(200, 100 * MathF.Ceiling((nets.Max(n => n.Net.Length) * 16 + 24) / 100f)), first = -MathF.Floor((nets.Count - 1) / 2f) * pitch;
            var at = nets.Select((n, k) => (n.Net, n.Count, X: first + k * pitch)).ToList();
            if (nets.Count % 2 == 0) at = [.. at.Select(n => (n.Net, n.Count, n.X - (pitch % 200 == 0 ? pitch / 2 : 0)))];
            float half = Math.Max(Math.Abs(at[0].X), Math.Abs(at[^1].X)) + 110;
            return new BumpsFrame(key, at, half, [.. at.SelectMany(n => new[] { (n.Net, n.X, -PinY), (n.Net + ".board", n.X, PinY) })]);
        });
    }
}

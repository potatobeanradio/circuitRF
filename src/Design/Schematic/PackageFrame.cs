// How a Package part is drawn and where its pins are: the body seen from above with its leads round it, each lead's outside pin
// beyond the body for the board and its inside pin within it for the bond wires. The middle is left open for the die and its
// wires. SymbolPortDefs takes the pins from here, BuiltInSymbols the drawing and the hit test the opening.

using System.Collections.Concurrent;

namespace CircuitRF.Design.Schematic;

/// <summary>One package type's frame. Schematic units, the body's centre at the origin.</summary>
/// <param name="HalfX">Half the opening along x: the inside pins of the left and right leads are on its edge.</param>
/// <param name="HalfY">Half the opening along y.</param>
/// <param name="Slots">Where each outside pin's lead is, in pin order.</param>
public sealed record PackageFrame(PackageType Package, float HalfX, float HalfY, IReadOnlyList<PackageFrame.Slot> Slots)
{
    /// <summary>One lead or the pad: the side it is drawn on and its position along that side.</summary>
    public readonly record struct Slot(string Name, SmtSide Side, float At)
    {
        /// <summary>The point <paramref name="d"/> units out from the opening's edge, on this lead's line.</summary>
        public (float X, float Y) Point(PackageFrame f, float d) => Side switch
        {
            SmtSide.Left  => (-f.HalfX - d, At),
            SmtSide.Right => (f.HalfX + d, At),
            SmtSide.Top   => (At, -f.HalfY - d),
            _             => (At, f.HalfY + d),
        };
    }

    /// <summary>From an inside pin to its outside pin.</summary>
    public const float LeadLength = 300f;
    private const float Pitch = 200f, SmallestHalf = 400f;

    private static readonly ConcurrentDictionary<string, PackageFrame> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static PackageFrame Of(PackageType package) => _cache.GetOrAdd(package.Name, _ => Build(package));

    private static PackageFrame Build(PackageType p)
    {
        // A package with leads on two sides only is drawn with pin 1 at the top left and its leads left and right, as a
        // schematic reads, whichever way its outline drawing lies.
        bool turned = p.Leads.Any(l => l.Side is SmtSide.Top or SmtSide.Bottom)
                      && !p.Leads.GroupBy(l => l.Side).Any(g => g.Key is SmtSide.Left or SmtSide.Right && g.Count() > 1);
        SmtSide Drawn(SmtSide s) => !turned ? s : s switch
        {
            SmtSide.Bottom => SmtSide.Left,
            SmtSide.Top    => SmtSide.Right,
            SmtSide.Left   => SmtSide.Top,
            _              => SmtSide.Bottom,
        };

        // Pin order runs counter-clockwise: down the left, along the bottom, up the right, back along the top. The pad is the
        // last one along the bottom, where a ground symbol hangs.
        var order = p.Leads.Select((l, i) => (Name: l.Name, Side: Drawn(l.Side), Index: i)).ToList();
        if (p.PadName is { } pad) order.Add((pad, SmtSide.Bottom, order.Count));
        var at = new float[order.Count];
        foreach (var side in order.GroupBy(o => o.Side))
        {
            var row = side.ToList();
            for (int k = 0; k < row.Count; k++)
            {
                float along = (k - (row.Count - 1) / 2f) * Pitch;
                at[row[k].Index] = side.Key is SmtSide.Left or SmtSide.Bottom ? along : -along;
            }
        }
        float Half(SmtSide a, SmtSide b)
        {
            int n = Math.Max(order.Count(o => o.Side == a), order.Count(o => o.Side == b));
            float reach = (n - 1) * Pitch / 2 + Pitch;
            return Math.Max(SmallestHalf, reach);
        }
        return new PackageFrame(p, Half(SmtSide.Top, SmtSide.Bottom), Half(SmtSide.Left, SmtSide.Right),
                                [.. order.Select(o => new Slot(o.Name, o.Side, at[o.Index]))]);
    }

    /// <summary>The pins, in the model's own order: every outside pin, then every inside one.</summary>
    public (string Name, float LocalX, float LocalY)[] Pins()
    {
        var names = Package.PinNames;
        var pins = new (string, float, float)[names.Count];
        for (int k = 0; k < Slots.Count; k++)
        {
            var (ox, oy) = Slots[k].Point(this, LeadLength);
            var (ix, iy) = Slots[k].Point(this, 0);
            pins[k] = (names[k], ox, oy);
            pins[Slots.Count + k] = (names[Slots.Count + k], ix, iy);
        }
        return pins;
    }
}

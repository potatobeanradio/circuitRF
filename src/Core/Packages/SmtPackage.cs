// The multi-pin surface-mount packages circuitRF generates a land pattern for, beside SmtCaseTable's
// two-terminal parts. One row is one package TYPE: the lead count is part of what the type is.
//
// TOP VIEW, PIN 1 FIRST, COUNTER-CLOCKWISE: the left side from its top, the bottom from its left, the right side
// from its bottom, the top from its right. An exposed pad is the last pin.
//
// Geometry only. The land pattern drawn from a row is CircuitRF.Design's (PackageLandPattern); the Package component's pins and
// its circuit model come from the same rows (PackageTypes).

namespace CircuitRF.Core.Packages;

/// <summary>How a package's leads meet the board, which decides the fillets its lands are sized for.</summary>
public enum SmtLeadStyle
{
    /// <summary>A formed lead with a foot: solder climbs the toe, the heel and both sides.</summary>
    GullWing,

    /// <summary>A flat contact under the body's edge (QFN, DFN): only the toe forms a fillet.</summary>
    NoLead,
}

/// <summary>Which side of the body a row of leads is on, seen from above.</summary>
public enum SmtSide { Left, Bottom, Right, Top }

/// <summary>One lead of a side: where its centre is along the side (mm from the body's centre, +x or +y) and how wide it is.</summary>
public readonly record struct SmtLead(decimal CentreMm, decimal WidthMm);

/// <summary>One package type. Millimetres throughout; the body's centre is the origin.</summary>
/// <param name="BodyXMm">The body along x.</param>
/// <param name="BodyYMm">The body along y.</param>
/// <param name="SpanMm">A gull-wing package's overall size over its leads, toe to toe. A no-lead package's contacts end at
/// the body's edge, or <see cref="InsetMm"/> short of it, so its span is the body's on either axis and this is 0.</param>
/// <param name="ContactMm">The length of a lead's contact with the board, along the lead.</param>
/// <param name="SpanToleranceMm">Plus or minus, on the span (the body, for a no-lead package).</param>
/// <param name="WidthToleranceMm">Plus or minus, on a lead's width.</param>
/// <param name="ExposedPad">The exposed pad's outline as x, y pairs, or null. A polygon because some have tabs to the body's edges.</param>
public sealed record SmtPackage(
    string Code, SmtLeadStyle Style,
    decimal BodyXMm, decimal BodyYMm, decimal HeightMm,
    decimal SpanMm, decimal ContactMm,
    decimal SpanToleranceMm, decimal WidthToleranceMm,
    IReadOnlyDictionary<SmtSide, IReadOnlyList<SmtLead>> Leads,
    IReadOnlyList<(decimal X, decimal Y)>? ExposedPad)
{
    /// <summary>How far a no-lead package's contacts stop short of the body's edge, mm.</summary>
    public decimal InsetMm { get; init; }

    public int LeadCount => Leads.Values.Sum(l => l.Count);

    /// <summary>The pins a land pattern of it has: the leads, and the exposed pad where there is one.</summary>
    public int PadCount => LeadCount + (ExposedPad is null ? 0 : 1);

    /// <summary>The picker row: the code, the body, and the pads, which is how many ports a schematic part needs to use it.</summary>
    public string Display
        => $"{Code}   {Mm(BodyXMm)} x {Mm(BodyYMm)} mm, {PadCount} pads";

    /// <summary>The sides in pin order.</summary>
    public static IReadOnlyList<SmtSide> PinOrder { get; } = [SmtSide.Left, SmtSide.Bottom, SmtSide.Right, SmtSide.Top];

    /// <summary>One side's leads in pin order. The rows are stated along +x / +y; the left side runs down from its top and the
    /// top side from its right.</summary>
    public IEnumerable<SmtLead> LeadsOn(SmtSide side)
        => !Leads.TryGetValue(side, out var row) ? [] : side is SmtSide.Left or SmtSide.Top ? row.Reverse() : row;

    /// <summary>The distance between the outer ends of two opposite rows.</summary>
    public decimal SpanOn(SmtSide side)
        => Style == SmtLeadStyle.GullWing ? SpanMm : side is SmtSide.Left or SmtSide.Right ? BodyXMm - 2 * InsetMm : BodyYMm - 2 * InsetMm;

    private static string Mm(decimal v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Every package circuitRF generates a land pattern for. Typical outline dimensions: a particular part's own drawing
/// is the authority on it.</summary>
public static class SmtPackageTable
{
    private static readonly SmtPackage[] _all =
    [
        // ── two rows, no leads ──────────────────────────────────────────────────────────────────
        NoLead("DFN-2x2-8",    2m,   2m,   1.00m, 0.35m, Pad(0.6m, 1.2m),   Sides(Row(4, 0.5m, 0.25m))),
        NoLead("DFN-3x4-12",   3m,   4m,   0.85m, 0.40m, Pad(1.7m, 3.3m),   Sides(Row(6, 0.5m, 0.25m))),
        NoLead("DFN-4x4-8",    4m,   4m,   0.90m, 0.45m, Pad(2.7m, 3.5m),   Sides(Row(4, 0.8m, 0.35m))),
        NoLead("DFN-4.5x4-6",  4.5m, 4m,   0.90m, 0.55m, Pad(2.4m, 2.8m),   Sides(Row(3, 1.3m, 0.6m))),
        NoLead("DFN-6x3-14",   6m,   3m,   0.90m, 0.37m, Pad(5.25m, 1.55m), TopAndBottom(Row(7, 0.65m, 0.3m))),
        NoLead("DFN-6x5-8",    6m,   5m,   0.85m, 0.75m, Pad(3.8m, 4.4m),   Sides(Row(4, 1.27m, 0.4m))),
        NoLead("DFN-7x6.5-6",  7m,   6.5m, 1.10m, 1.00m, Pad(3.6m, 5.3m),   Sides(Row(3, 1.6m, 0.8m))),
        // The exposed pad reaches both sides through a shoulder and a narrower tab.
        NoLead("DFN-7x10-10",  7m,   10m,  1.25m, 1.00m,
               Cross(halfX: 1.9m, halfY: 4.5m, shoulderX: 3m, shoulderY: 1.1m, tabX: 3.5m, tabY: 0.5m),
               Sides([new(-4m, 1m), new(-2.3m, 1m), new(2.3m, 1m), new(4m, 1m)])),

        // ── four rows, no leads ─────────────────────────────────────────────────────────────────
        NoLead("QFN-3x3-12",   3m,   3m,   1.00m, 0.55m, Pad(1.15m, 1.15m), AllSides(Row(3, 0.5m, 0.25m))),
        NoLead("QFN-3x3-16",   3m,   3m,   1.00m, 0.40m, Pad(1.7m, 1.7m),   AllSides(Row(4, 0.5m, 0.25m))),
        NoLead("QFN-4x4-20",   4m,   4m,   0.90m, 0.40m, Pad(2.6m, 2.6m),   AllSides(Row(5, 0.5m, 0.25m))),
        NoLead("QFN-4x4-24",   4m,   4m,   0.90m, 0.40m, Pad(2.7m, 2.7m),   AllSides(Row(6, 0.5m, 0.25m))),
        NoLead("QFN-5x5-20",   5m,   5m,   0.90m, 0.60m, Pad(3.2m, 3.2m),   AllSides(Row(5, 0.65m, 0.35m))),
        NoLead("QFN-6x6-20",   6m,   6m,   1.10m, 0.50m, Pad(4m, 4m),       AllSides(Row(5, 0.8m, 0.3m))),
        NoLead("QFN-8x8-20",   8m,   8m,   2.20m, 0.70m, Pad(4.6m, 4.6m),   AllSides(Row(5, 1.15m, 0.5m))),

        // ── a laminate module: pads under a laminate, short of its edges ────────────────────────
        NoLead("LGA-10x6-26",  10m,  6m,   1.35m, 0.40m, Pad(8m, 4m),
               new() { [SmtSide.Left] = Row(5, 1m, 0.4m), [SmtSide.Bottom] = Row(8, 1m, 0.4m), [SmtSide.Right] = Row(5, 1m, 0.4m), [SmtSide.Top] = Row(8, 1m, 0.4m) }) with { InsetMm = 0.15m },

        // ── formed leads ────────────────────────────────────────────────────────────────────────
        Gull("SOIC-8",    4.9m, 3.9m, 1.75m, 6m,    0.60m, 0.20m, 0.08m, null,          TopAndBottom(Row(4, 1.27m, 0.42m))),
        Gull("SOIC-8-EP", 4.9m, 3.9m, 1.50m, 6m,    0.60m, 0.20m, 0.08m, Pad(2.9m, 2m), TopAndBottom(Row(4, 1.27m, 0.42m))),
        Gull("SOT-23-6",  2.9m, 1.5m, 1.10m, 2.75m, 0.35m, 0.15m, 0.08m, null,          TopAndBottom(Row(3, 0.95m, 0.35m))),
        Gull("TO-270WB-14-gull", 17.5m, 9m, 2.60m, 11m, 0.55m, 0.10m, 0.05m, Pad(15.3m, 6.9m),
             Rows(bottom: Row(12, 1.02m, 0.4m), top: [new(-2.805m, 4.55m), new(2.805m, 4.55m)])),
        Gull("TO-270WB-16-gull", 17.5m, 9m, 2.60m, 11m, 0.55m, 0.10m, 0.05m, Pad(15.3m, 6.9m),
             Rows(bottom: [new(-5.69m, 1m), new(-4.43m, 0.35m), new(-3.41m, 0.35m), new(-2.39m, 0.35m), new(-1.37m, 0.35m), new(0m, 1m),
                           new(1.37m, 0.35m), new(2.39m, 0.35m), new(3.41m, 0.35m), new(4.43m, 0.35m), new(5.69m, 1m)],
                  top: [new(-5.69m, 1m), new(-3.81m, 0.35m), new(0m, 5.8m), new(3.81m, 0.35m), new(5.69m, 1m)])),
    ];

    public static IReadOnlyList<SmtPackage> All => _all;

    public static IReadOnlyList<string> Codes { get; } = _all.Select(p => p.Code).ToArray();

    public static SmtPackage? Find(string? code)
        => code is null ? null : _all.FirstOrDefault(p => string.Equals(p.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    private static SmtPackage NoLead(string code, decimal x, decimal y, decimal h, decimal contact,
                                     (decimal, decimal)[] pad, Dictionary<SmtSide, IReadOnlyList<SmtLead>> leads)
        => new(code, SmtLeadStyle.NoLead, x, y, h, 0m, contact, 0.1m, 0.05m, leads, pad);

    private static SmtPackage Gull(string code, decimal x, decimal y, decimal h, decimal span, decimal contact, decimal spanTol,
                                   decimal widthTol, (decimal, decimal)[]? pad, Dictionary<SmtSide, IReadOnlyList<SmtLead>> leads)
        => new(code, SmtLeadStyle.GullWing, x, y, h, span, contact, spanTol, widthTol, leads, pad);

    private static SmtLead[] Row(int count, decimal pitch, decimal width)
        => Enumerable.Range(0, count).Select(i => new SmtLead((i - (count - 1) / 2m) * pitch, width)).ToArray();

    private static Dictionary<SmtSide, IReadOnlyList<SmtLead>> Sides(SmtLead[] row) => new() { [SmtSide.Left] = row, [SmtSide.Right] = row };
    private static Dictionary<SmtSide, IReadOnlyList<SmtLead>> TopAndBottom(SmtLead[] row) => Rows(row, row);
    private static Dictionary<SmtSide, IReadOnlyList<SmtLead>> Rows(SmtLead[] bottom, SmtLead[] top)
        => new() { [SmtSide.Bottom] = bottom, [SmtSide.Top] = top };
    private static Dictionary<SmtSide, IReadOnlyList<SmtLead>> AllSides(SmtLead[] row)
        => new() { [SmtSide.Left] = row, [SmtSide.Bottom] = row, [SmtSide.Right] = row, [SmtSide.Top] = row };

    private static (decimal, decimal)[] Pad(decimal x, decimal y) => [(-x / 2, -y / 2), (x / 2, -y / 2), (x / 2, y / 2), (-x / 2, y / 2)];

    private static (decimal, decimal)[] Cross(decimal halfX, decimal halfY, decimal shoulderX, decimal shoulderY, decimal tabX, decimal tabY)
    {
        // The right half from the bottom up, then its mirror image from the top down.
        (decimal X, decimal Y)[] right = [(halfX, -halfY), (halfX, -shoulderY), (shoulderX, -shoulderY), (shoulderX, -tabY), (tabX, -tabY),
                                          (tabX, tabY), (shoulderX, tabY), (shoulderX, shoulderY), (halfX, shoulderY), (halfX, halfY)];
        return [.. right, .. right.Reverse().Select(p => (-p.X, p.Y))];
    }
}

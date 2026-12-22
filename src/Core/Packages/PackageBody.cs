// The outline dimensions of every package type: one row per type, read by the 3D body, the cutout land patterns, the bond
// spots and the estimates of a lead's inductance and capacitance (PackageTypes), so none of them can disagree.
//
// FRAME: the land pattern's. The body's centre is the origin seen from above, x along the package's length, and z = 0 is the
// package's underside: the seating plane of a surface package, the flange's underside of one that sits in a cutout.
//
// Typical values. A surface type's plan dimensions are SmtPackage's own and are not repeated here; its row adds what a land
// pattern does not need. A DFN's or QFN's frame thickness is dimension A3 of its drawing, 0.20 mm in the JEDEC outlines (MO-220, MO-229);
// it can be changed (PackageFlange), and a few rows here default to another. Not stated by any outline drawing, and so assumed: a molded package's slug thickness, the length of
// its leads inside the mold (LeadIn, VideoIn), the wide inner end of a power lead (InnerWidth, ShelfMm), a ceramic
// package's wall and lid, OM-1230-4-2's video lead position, SOIC's and SOT's lead height, and the 0.4 mm input leads of
// TO-270WB-14-gull.

namespace CircuitRF.Core.Packages;

/// <summary>How a package is built, which decides what solids it is made of.</summary>
public enum PackageFamily
{
    /// <summary>Flat contacts and a pad in the underside of a molded block (DFN, QFN).</summary>
    Leadless,
    /// <summary>A small molded body on formed leads (SOIC, SOT).</summary>
    Leaded,
    /// <summary>A power package molded round a copper slug.</summary>
    Overmold,
    /// <summary>A metal flange, a ceramic frame with the leads on it, and a lid over an air cavity.</summary>
    Ceramic,
}

/// <summary>A bolt slot at each end of a package: a round hole centred at ±<paramref name="XMm"/> that opens to the end through a
/// channel <paramref name="OpenMm"/> wide.</summary>
public readonly record struct PackageSlot(decimal XMm, decimal RadiusMm, decimal OpenMm);

/// <summary>One lead seen from above, in the package's frame, millimetres.</summary>
/// <param name="Name">Its pin name.</param>
/// <param name="Side">The side it leaves on.</param>
/// <param name="CentreMm">Its centre along that side, at its outer end.</param>
/// <param name="WidthMm">Its width outside the body.</param>
/// <param name="InnerWidthMm">Its width at its inner end, where the wires land.</param>
/// <param name="Plan">Its outline from above.</param>
/// <param name="Bond">The part of its top a bond wire can land on: inside the body, on the shelf where a ceramic package has one.</param>
public sealed record PackageLeadBody(string Name, SmtSide Side, decimal CentreMm, decimal WidthMm, decimal InnerWidthMm,
                                     IReadOnlyList<(decimal X, decimal Y)> Plan, IReadOnlyList<(decimal X, decimal Y)> Bond)
{
    /// <summary>The way its outer end points, where its board line leaves: <see cref="Side"/>, except for a bent bias lead.</summary>
    public SmtSide End { get; init; } = Side;
}

/// <summary>How the bias (video) leads of a <c>-2</c> package are formed: bent round to run out beside the drain leads, or left straight,
/// out of the package's two ends. The land pattern and the 3D body follow; a lead's L and C are of its part inside the body and do not.</summary>
public static class PackageBiasLeads
{
    public const string Bent = "Bent", Straight = "Straight";

    public static IReadOnlyList<string> Names { get; } = [Bent, Straight];

    /// <summary>Whether <paramref name="text"/>, quoted or not, is <see cref="Straight"/>.</summary>
    public static bool IsStraight(string? text) => string.Equals((text ?? "").Trim().Trim('"'), Straight, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The frame thicknesses a leadless package can be given: the pad and the contacts are one sheet. 8 mil is the JEDEC outlines'
/// 0.20 mm.</summary>
public static class PackageFlange
{
    /// <summary>The choice that follows the package type.</summary>
    public const string Typical = "Typical";

    public static IReadOnlyList<int> Mils { get; } = [8, 10, 20];

    /// <summary>What a picker lists: <see cref="Typical"/>, then each thickness.</summary>
    public static IReadOnlyList<string> Names { get; } = [Typical, .. Mils.Select(Name)];

    public static string Name(int mil) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{mil} mil");

    public static decimal Mm(int mil) => mil == 8 ? 0.2m : mil * 0.0254m;

    /// <summary>Reads <c>20 mil</c> or <c>20mil</c>, quoted or not. Blank and <see cref="Typical"/> are null; false for anything else.</summary>
    public static bool TryParse(string? text, out int? mil)
    {
        mil = null;
        string s = (text ?? "").Trim().Trim('"').Replace(" ", "");
        if (s.Length == 0 || s.Equals(Typical, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (int m in Mils)
            if (s.Equals(Name(m).Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) { mil = m; return true; }
        return false;
    }
}

/// <summary>One package type's outline dimensions, millimetres.</summary>
/// <param name="BodyXMm">The mold, or the ceramic frame, along x.</param>
/// <param name="StandoffMm">The underside of the mold above the package's own.</param>
/// <param name="SlugXMm">The slug or flange along x; 0 where the package has none (a surface type's pad is <see cref="SmtPackage.ExposedPad"/>).</param>
/// <param name="LeadTMm">Lead thickness; a leadless package's contacts' and pad's.</param>
/// <param name="LeadZMm">The underside of a lead, where it leaves the body, above the package's underside.</param>
/// <param name="LeadInMm">How far a lead runs inside a molded body. A ceramic package's runs through the wall and on over the shelf.</param>
/// <param name="ShelfMm">The length of a lead's wide inner end, where the bond wires land.</param>
/// <param name="FootMm">The length of a formed lead's foot; 0 for a straight lead.</param>
public sealed record PackageBody(string Name, PackageFamily Family,
                                 decimal BodyXMm, decimal BodyYMm, decimal HeightMm, decimal StandoffMm,
                                 decimal SlugXMm, decimal SlugYMm, decimal SlugTMm,
                                 decimal LeadTMm, decimal LeadZMm, decimal LeadInMm, decimal ShelfMm,
                                 decimal SpanMm, decimal FootMm)
{
    /// <summary>A ceramic frame's height, from the flange to the leads.</summary>
    public const decimal FrameHeightMm = 0.55m;

    public decimal WallMm { get; init; }

    /// <summary>How far past the body a formed lead runs before it turns down.</summary>
    public decimal BendMm { get; init; }

    public decimal LidTMm { get; init; }

    /// <summary>A ceramic package's opening through the frame, where the dies are, x by y.</summary>
    public (decimal X, decimal Y) WindowMm { get; init; }

    /// <summary>The air under a ceramic package's lid, x by y: larger than the window, so the leads' inner ends are bare.</summary>
    public (decimal X, decimal Y) CavityMm { get; init; }

    public PackageSlot? Slot { get; init; }

    /// <summary>The frame thickness in mils of a package where it can be changed (<see cref="PackageFlange"/>); null for any other.</summary>
    public int? FlangeMil { get; init; }

    /// <summary>This package with a frame <paramref name="mil"/> thick; itself where that is null or its thickness is not a choice.</summary>
    public PackageBody WithFlange(int? mil)
        => mil is not { } m || FlangeMil is null || m == FlangeMil ? this : this with { FlangeMil = m, LeadTMm = PackageFlange.Mm(m) };

    /// <summary>The leads with the bias leads straight; null where the package has none.</summary>
    internal IReadOnlyList<PackageLeadBody>? StraightBias { get; init; }

    /// <summary>Whether the package has bias leads that can be bent or straight (<see cref="PackageBiasLeads"/>).</summary>
    public bool HasBiasLeads => StraightBias is not null;

    /// <summary>This package with its bias leads <paramref name="straight"/>; itself where it has none.</summary>
    public PackageBody WithBiasLeads(bool straight) => straight && StraightBias is { } leads ? this with { Leads = leads } : this;

    /// <summary>In pin order, the pad or flange not among them.</summary>
    public IReadOnlyList<PackageLeadBody> Leads { get; init; } = [];

    /// <summary>The exposed pad, slug or flange seen from above; null where the package has none.</summary>
    public IReadOnlyList<(decimal X, decimal Y)>? Pad { get; init; }

    /// <summary>The pad's pin: numbered after the leads, or S on a power package.</summary>
    public string? PadName => Pad is null ? null : Cutout ? "S" : (Leads.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The top of the pad above the package's underside.</summary>
    public decimal PadTopMm => SlugTMm > 0 ? SlugTMm : LeadTMm;

    /// <summary>Where on the pad a wire or a die can land: all of it, or a ceramic package's window.</summary>
    public IReadOnlyList<(decimal X, decimal Y)>? PadBond => Family == PackageFamily.Ceramic ? PackageBodies.Rect(WindowMm.X, WindowMm.Y) : Pad;

    /// <summary>The footprint picker's row.</summary>
    public string Display => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"{Name}   {BodyXMm:0.00} x {BodyYMm:0.00} mm, {Leads.Count} pads{(Cutout ? ", board cutout" : "")}");

    /// <summary>Whether the body sits in an opening through the board: its leads are straight, and level with the board's copper.</summary>
    public bool Cutout => Family is PackageFamily.Overmold or PackageFamily.Ceramic && FootMm == 0;

    /// <summary>The package's underside above the top of the copper its leads stand on.</summary>
    public decimal SeatMm => Cutout ? -LeadZMm : 0m;

    /// <summary>The larger of body and slug in each direction: what a board opening has to clear.</summary>
    public (decimal X, decimal Y) Largest => (Math.Max(BodyXMm, SlugXMm), Math.Max(BodyYMm, SlugYMm));
}

/// <summary>The outline dimensions, one row per type.</summary>
public static class PackageBodies
{
    private const decimal Shelf = 0.6m, CeramicShelf = 1.1m, VideoIn = 0.7m, Bare = 0.5m;

    private static readonly PackageBody[] _all =
    [
        // ── leadless: contacts and pad are SmtPackage's ─────────────────────────────────────────
        .. SmtPackageTable.All.Where(p => p.Style == SmtLeadStyle.NoLead)
                              .Select(p => Leadless(p, p.Code switch
                              {
                                  "DFN-7x6.5-6" or "DFN-7x10-10" or "QFN-6x6-20" => 20,
                                  "DFN-4.5x4-6" => 10,
                                  _ => 8,
                              })),

        // ── formed leads:     standoff  lead_t  lead_z  lead_in  bend
        Formed("SOIC-8",         0.15m,   0.20m,  0.80m,  0.5m,    0.10m),
        Formed("SOIC-8-EP",      0.05m,   0.20m,  0.70m,  0.5m,    0.10m),
        Formed("SOT-23-6",       0.06m,   0.15m,  0.45m,  0.4m,    0.10m),
        Formed("TO-270WB-14-gull", 0m,    0.23m,  1.05m,  0.7m,    0.15m, slugT: 0.5m),
        Formed("TO-270WB-16-gull", 0m,    0.23m,  1.05m,  0.7m,    0.15m, slugT: 0.5m),

        // ── overmolded, straight leads ──────────────────────────────────────────────────────────
        Overmold("TO-248-4",     (20.6m, 9.9m, 3.8m), (19.4m, 8.3m, 1m), 16m,   Power(2, 3.8m,  6.35m, 8.89m)),
        Overmold("TO-248-4-2",   (20.6m, 9.9m, 3.8m), (19.4m, 8.3m, 1m), 16m,   Power(2, 3.8m,  6.35m, 8.89m), 12.13m),
        Overmold("TO-248-6-2",   (20.6m, 9.9m, 3.8m), (19.4m, 8.3m, 1m), 16m,   Power(3, 2.5m,  4.2m,  5.85m), 12.13m),
        Overmold("TO-288-6-2",   (25.4m, 9.8m, 3m),   (24.4m, 8.3m, 1m), 15.8m,
                 [.. Row("G", SmtSide.Bottom, 3, 2m, 3.35m, 6.7m), new("V2", SmtSide.Top, 10.75m, 1.5m, 1.5m),
                  .. Row("D", SmtSide.Top, 3, 2m, 3.35m, 6.7m).Reverse(), new("V1", SmtSide.Top, -10.75m, 1.5m, 1.5m)]),
        Overmold("OM-1230-4",    (32.3m, 10m, 3.8m),  (31.3m, 8.5m, 1m), 19.5m, Power(2, 11.3m, 12.7m, 14.12m)),
        Overmold("OM-1230-4-2",  (32.3m, 10m, 3.8m),  (31.3m, 8.5m, 1m), 19.5m, Power(2, 11.3m, 12.7m, 14.12m), 17.98m),
        WideBody("TO-270WB-16",  17.5m),
        WideBody("TO-272WB-16",  23.6m) with { Slot = new(10.29m, 1.65m, 3.3m) },

        // ── air-cavity ceramic:   flange                  frame          height  wall  lid    lead_t span
        Ceramic("CER-360S-2",   (9.65m, 5.85m, 1m),    (9.15m, 5.85m), 3.35m, 1m,   0.5m, 0.13m, 10.9m, Power(1, 5.45m, 5.45m, 0m)),
        Ceramic("CER-360B-2",   (20.3m, 5.85m, 1.5m),  (9.15m, 5.85m), 3.95m, 1m,   0.5m, 0.13m, 10.9m, Power(1, 5.45m, 5.45m, 0m))
            with { Slot = new(7.13m, 1.75m, 1.5m) },
        Ceramic("CER-780S-2",   (20.7m, 9.9m, 1.15m),  (20m, 9.5m),    4.7m,  1.5m, 0.6m, 0.15m, 19.9m, Power(1, 12.8m, 14.9m, 0m)),
        Ceramic("CER-780S-4",   (20.6m, 9.8m, 1m),     (19.8m, 9.4m),  3.8m,  1.5m, 0.6m, 0.13m, 19.4m, Power(2, 3.8m, 6.35m, 8.89m)),
        Ceramic("CER-780S-4-2", (20.6m, 9.8m, 1m),     (19.8m, 9.4m),  3.8m,  1.5m, 0.6m, 0.13m, 19.4m, Power(2, 3.8m, 6.35m, 8.89m), 12.1m),
        Ceramic("CER-1230S-4",  (32.3m, 10.2m, 1.65m), (31.2m, 9.4m),  4.5m,  1.5m, 0.6m, 0.13m, 16.6m, Power(2, 11.7m, 12.7m, 13.72m)),
        Ceramic("CER-1230B-4",  (41.2m, 10.2m, 1.65m), (31.2m, 9.4m),  4.5m,  1.5m, 0.6m, 0.13m, 16.6m, Power(2, 11.7m, 12.7m, 13.72m))
            with { Slot = new(17.78m, 1.75m, 3.5m) },
    ];

    public static IReadOnlyList<PackageBody> All => _all;

    public static PackageBody? Find(string? name)
        => name is null ? null : _all.FirstOrDefault(p => string.Equals(p.Name, name.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase));

    // ── the rows ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A straight lead as stated: its centre, its width, and its width at the inner end.</summary>
    internal readonly record struct Stated(string Name, SmtSide Side, decimal CentreMm, decimal WidthMm, decimal InnerMm);

    /// <summary>Numbered from the left, whichever side it is on.</summary>
    private static IEnumerable<Stated> Row(string prefix, SmtSide side, int n, decimal w, decimal wi, decimal pitch)
        => Enumerable.Range(1, n).Select(k => new Stated(n == 1 ? prefix : $"{prefix}{k}", side, (k - (n + 1) / 2m) * pitch, w, wi));

    /// <summary>Gates along the bottom from the left, then drains along the top from the right: counter-clockwise, and each drain
    /// carries its gate's number.</summary>
    private static Stated[] Power(int n, decimal w, decimal wi, decimal pitch)
        => [.. Row("G", SmtSide.Bottom, n, w, wi, pitch), .. Row("D", SmtSide.Top, n, w, wi, pitch).Reverse()];

    private static PackageBody Overmold(string name, (decimal X, decimal Y, decimal H) body, (decimal X, decimal Y, decimal T) slug,
                                        decimal span, IReadOnlyList<Stated> leads, decimal videoX = 0m, decimal leadT = 0.25m,
                                        decimal leadZ = 1.55m, decimal leadIn = 0.8m)
    {
        decimal inner = body.Y / 2 - leadIn;
        // A video lead leaves the package's end 2.75 mm wide and steps down to a 1 mm strip that bends to the output side.
        PackageLeadBody Video(string pin, int sign)
        {
            decimal edge = body.X / 2, xi = edge - VideoIn, xo = videoX + 0.5m, xl = videoX - 0.5m;
            return End(pin, sign, videoX, 1m,
                [(xi, 1.75m), (edge + 0.5m, 1.75m), (xo, 4.1m), (xo, span / 2), (xl, span / 2), (xl, 4.7m), (xl - 0.4m, 4.5m), (xi, 4.5m)],
                [(xi, 1.75m), (edge, 1.75m), (edge, 4.5m), (xi, 4.5m)]);
        }
        PackageLeadBody Ahead(string pin, int sign)
        {
            decimal edge = body.X / 2;
            return Straight(new(pin, sign > 0 ? SmtSide.Right : SmtSide.Left, 3.125m, 2.75m, 2.75m), Math.Max(edge, slug.X / 2) + (span - body.Y) / 2, edge - VideoIn, 0m, edge);
        }
        PackageLeadBody[] row = [.. leads.Select(l => Straight(l, span / 2, inner, l.InnerMm > l.WidthMm ? Shelf : 0m, body.Y / 2))];
        return new PackageBody(name, PackageFamily.Overmold, body.X, body.Y, body.H, 0m, slug.X, slug.Y, slug.T,
                               leadT, leadZ, leadIn, Shelf, span, 0m)
            { Pad = Rect(slug.X, slug.Y), Leads = WithVideo(row, videoX, Video), StraightBias = videoX == 0m ? null : WithVideo(row, videoX, Ahead) };
    }

    private static PackageBody WideBody(string name, decimal x)
    {
        var p = SmtPackageTable.Find("TO-270WB-16-gull")!;
        var leads = new List<Stated>();
        foreach (var side in SmtPackage.PinOrder)
            foreach (var l in p.LeadsOn(side)) leads.Add(new(Number(leads.Count + 1), side, l.CentreMm, l.WidthMm, l.WidthMm));
        return Overmold(name, (x, 9m, 2.6m), (15.3m, 6.9m, 0.5m), 14.1m, leads, leadT: 0.23m, leadZ: 1.05m, leadIn: 0.7m);
    }

    private static PackageBody Ceramic(string name, (decimal X, decimal Y, decimal T) flange, (decimal X, decimal Y) frame, decimal height,
                                       decimal wall, decimal lid, decimal leadT, decimal span, IReadOnlyList<Stated> leads, decimal videoX = 0m)
    {
        // A lead runs through the wall and on over a shelf, where the wires land. One with no shelf (a 360 package's, a video
        // lead) ends at the frame's inner face, and the lid's wall is taken thinner there so that its last 0.5 mm is bare.
        decimal shelf = leads.Any(l => l.InnerMm > l.WidthMm) ? CeramicShelf : 0m, bare = shelf > 0 ? shelf : Bare;
        decimal inner = frame.Y / 2 - wall - shelf;
        PackageLeadBody Video(string pin, int sign)
        {
            decimal edge = frame.X / 2, xi = edge - wall, xo = videoX + 0.5m, xl = videoX - 0.5m;
            return End(pin, sign, videoX, 1m,
                [(xi, 1.7m), (edge, 1.7m), (xo, 4.05m), (xo, span / 2), (xl, span / 2), (xl, 5.4m), (edge, 4m), (xi, 4m)],
                [(xi, 1.7m), (xi + Bare, 1.7m), (xi + Bare, 4m), (xi, 4m)]);
        }
        PackageLeadBody Ahead(string pin, int sign)
        {
            decimal edge = frame.X / 2, xi = edge - wall;
            return Straight(new(pin, sign > 0 ? SmtSide.Right : SmtSide.Left, 2.85m, 2.3m, 2.3m), Math.Max(edge, flange.X / 2) + (span - frame.Y) / 2, xi, 0m, xi + Bare);
        }
        PackageLeadBody[] row = [.. leads.Select(l => Straight(l, span / 2, inner, shelf, inner + bare))];
        return new PackageBody(name, PackageFamily.Ceramic, frame.X, frame.Y, height, 0m, flange.X, flange.Y, flange.T,
                               leadT, flange.T + PackageBody.FrameHeightMm, wall + shelf, shelf, span, 0m)
            { WallMm = wall, LidTMm = lid, Pad = Rect(flange.X, flange.Y),
              WindowMm = (frame.X - 2 * wall, 2 * inner), CavityMm = (frame.X - 2 * wall + (videoX > 0 ? 2 * Bare : 0m), 2 * (inner + bare)),
              Leads = WithVideo(row, videoX, Video), StraightBias = videoX == 0m ? null : WithVideo(row, videoX, Ahead) };
    }

    /// <summary>The video leads where they count: V2 on the right after the gates, V1 on the left after the drains.</summary>
    private static IReadOnlyList<PackageLeadBody> WithVideo(PackageLeadBody[] leads, decimal videoX, Func<string, int, PackageLeadBody> video)
        => videoX == 0m ? leads
         : [.. leads.Where(l => l.Side == SmtSide.Bottom), video("V2", 1), .. leads.Where(l => l.Side != SmtSide.Bottom), video("V1", -1)];

    private static PackageBody Leadless(SmtPackage p, int mil)
        => new(p.Code, PackageFamily.Leadless, p.BodyXMm, p.BodyYMm, p.HeightMm, 0m, 0m, 0m, 0m, PackageFlange.Mm(mil), 0m, p.ContactMm, 0m, 0m, 0m)
            { FlangeMil = mil, Pad = p.ExposedPad, Leads = Numbered(p, l => p.SpanOn(l.Side) / 2, side => p.SpanOn(side) / 2 - p.ContactMm, side => p.SpanOn(side) / 2) };

    private static PackageBody Formed(string code, decimal standoff, decimal leadT, decimal leadZ, decimal leadIn, decimal bend, decimal slugT = 0m)
    {
        var p = SmtPackageTable.Find(code)!;
        return new PackageBody(code, slugT > 0 ? PackageFamily.Overmold : PackageFamily.Leaded, p.BodyXMm, p.BodyYMm, p.HeightMm, standoff,
                               0m, 0m, slugT > 0 ? slugT : 0m,
                               leadT, leadZ, leadIn, 0m, p.SpanMm, p.ContactMm)
            { BendMm = bend, Pad = p.ExposedPad, Leads = Numbered(p, _ => p.SpanMm / 2, side => Half(side) - leadIn, Half) };

        decimal Half(SmtSide side) => (side is SmtSide.Left or SmtSide.Right ? p.BodyXMm : p.BodyYMm) / 2;
    }

    private static IReadOnlyList<PackageLeadBody> Numbered(SmtPackage p, Func<Stated, decimal> outer, Func<SmtSide, decimal> inner,
                                                           Func<SmtSide, decimal> bondTo)
    {
        var leads = new List<PackageLeadBody>();
        foreach (var side in SmtPackage.PinOrder)
            foreach (var l in p.LeadsOn(side))
            {
                var s = new Stated(Number(leads.Count + 1), side, l.CentreMm, l.WidthMm, l.WidthMm);
                leads.Add(Straight(s, outer(s), inner(side), 0m, bondTo(side)));
            }
        return leads;
    }

    public static (decimal X, decimal Y)[] Rect(decimal x, decimal y) => [(-x / 2, -y / 2), (x / 2, -y / 2), (x / 2, y / 2), (-x / 2, y / 2)];

    private static string Number(int k) => k.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A lead from <paramref name="inner"/> to <paramref name="outer"/> (distances from the package's centre line), wide over its
    /// innermost <paramref name="shelf"/>. Its bond spot is what lies inside <paramref name="bondTo"/>: the wide end alone where it has one.</summary>
    private static PackageLeadBody Straight(Stated l, decimal outer, decimal inner, decimal shelf, decimal bondTo)
    {
        decimal w = l.WidthMm / 2, wi = l.InnerMm / 2, jog = inner + shelf;
        // Drawn as if it left on the top side, then turned to its own.
        (decimal U, decimal V)[] plan = shelf == 0m
            ? [(-w, inner), (w, inner), (w, outer), (-w, outer)]
            : [(-wi, inner), (wi, inner), (wi, jog), (w, jog), (w, outer), (-w, outer), (-w, jog), (-wi, jog)];
        decimal bw = shelf == 0m ? w : wi, bt = shelf == 0m ? bondTo : jog;
        return new(l.Name, l.Side, l.CentreMm, l.WidthMm, l.InnerMm, Turn(plan), Turn([(-bw, inner), (bw, inner), (bw, bt), (-bw, bt)]));

        (decimal X, decimal Y)[] Turn((decimal U, decimal V)[] ring) => [.. ring.Select(q => l.Side switch
        {
            SmtSide.Top    => (l.CentreMm + q.U, q.V),
            SmtSide.Bottom => (l.CentreMm - q.U, -q.V),
            SmtSide.Right  => (q.V, l.CentreMm - q.U),
            _              => (-q.V, l.CentreMm + q.U),
        })];
    }

    /// <summary>A lead that leaves an end of the package, stated for the right-hand one.</summary>
    private static PackageLeadBody End(string name, int sign, decimal x, decimal w, (decimal X, decimal Y)[] plan, (decimal X, decimal Y)[] bond)
    {
        (decimal X, decimal Y)[] Turn((decimal X, decimal Y)[] ring)
            => sign > 0 ? ring : [.. ring.Reverse().Select(q => (-q.X, q.Y))];
        return new(name, sign > 0 ? SmtSide.Right : SmtSide.Left, sign * x, w, w, Turn(plan), Turn(bond)) { End = SmtSide.Top };
    }
}

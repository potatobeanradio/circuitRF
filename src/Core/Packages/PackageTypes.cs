// Every package type the Package component offers: the surface-mount ones (SmtPackageTable) and the ones that sit in a board
// cutout. For each, its leads in pin order, the side each leaves on, and an ESTIMATE of each lead's inductance and capacitance
// from its typical dimensions. Adding a package is adding a row.

using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Devices.Planar;

namespace CircuitRF.Core.Packages;

/// <summary>One lead of a package type.</summary>
/// <param name="Name">Its pin name: the number on a numbered package, G1, D1, V1 on a power package.</param>
/// <param name="Side">The side of the body it leaves on, seen from above.</param>
/// <param name="Inductance">Estimated series inductance from the board to the bond spot, in henries.</param>
/// <param name="Capacitance">Estimated capacitance to the pad or flange, in farads. 0 where the package has neither: the
/// ground is then the board's, which no package table knows.</param>
public sealed record PackageLead(string Name, SmtSide Side, double Inductance, double Capacitance);

/// <summary>One package type.</summary>
/// <param name="Name">The generic package name.</param>
/// <param name="Leads">In pin order.</param>
/// <param name="PadName">The exposed pad's or flange's pin name, or null when the package has none. It is the last pin.</param>
/// <param name="BodyXMm">The body along x.</param>
/// <param name="BodyYMm">The body along y.</param>
/// <param name="HeightMm">Overall height.</param>
/// <param name="Surface">The surface-mount row it is drawn on a board from, or null for a package that sits in a cutout.</param>
public sealed record PackageType(string Name, IReadOnlyList<PackageLead> Leads, string? PadName,
                                 double BodyXMm, double BodyYMm, double HeightMm, SmtPackage? Surface)
{
    /// <summary>What an inside pin's name adds to its lead's.</summary>
    public const string InsideSuffix = "i";

    /// <summary>The leads, and the exposed pad or flange where there is one: the pins a board sees.</summary>
    public int OuterPinCount => Leads.Count + (PadName is null ? 0 : 1);

    /// <summary>Every lead and the pad, outside and inside.</summary>
    public int PinCount => 2 * OuterPinCount;

    /// <summary>The outside pins in order, then the inside pin of each in the same order.</summary>
    public IReadOnlyList<string> PinNames { get; } = Names(Leads, PadName);

    private static string[] Names(IReadOnlyList<PackageLead> leads, string? pad)
    {
        string[] outer = [.. leads.Select(l => l.Name), .. pad is null ? Array.Empty<string>() : [pad]];
        return [.. outer, .. outer.Select(n => n + InsideSuffix)];
    }
}

/// <summary>The package types, surface-mount first.</summary>
public static class PackageTypes
{
    public const string DefaultName = "QFN-4x4-20";

    private const double Mu0 = 4e-7 * Math.PI, Eps0 = 8.8541878128e-12, C0 = 299_792_458.0;
    private const double MoldEr = 3.8, CeramicEr = 9.8, SurfaceLeadMm = 0.2;

    private static readonly PackageType[] _all =
    [
        .. SmtPackageTable.All.Select(Surface),

        // ── overmolded power packages, in a board cutout ────────────────────────────────────────
        Overmold("TO-248-4",    20.6, 9.9,  3.8, Power(2, 2, 3.8, 6.35, 0)),
        Overmold("TO-248-4-2",  20.6, 9.9,  3.8, Power(2, 2, 3.8, 6.35, 2)),
        Overmold("TO-248-6-2",  20.6, 9.9,  3.8, Power(3, 3, 2.5, 4.2, 2)),
        Overmold("TO-288-6-2",  25.4, 9.8,  3.0, [.. Row("G", SmtSide.Bottom, 3, 2.0, 3.35),
                                                  new("V2", SmtSide.Top, 1.5, 1.5), new("D3", SmtSide.Top, 2.0, 3.35),
                                                  new("D2", SmtSide.Top, 2.0, 3.35), new("D1", SmtSide.Top, 2.0, 3.35),
                                                  new("V1", SmtSide.Top, 1.5, 1.5)]),
        Overmold("OM-1230-4",   32.3, 10.0, 3.8, Power(2, 2, 11.3, 12.7, 0)),
        Overmold("OM-1230-4-2", 32.3, 10.0, 3.8, Power(2, 2, 11.3, 12.7, 2)),
        WideBody("TO-270WB-16", 17.5),
        WideBody("TO-272WB-16", 23.6),

        // ── air-cavity ceramic packages: S earless, B with bolt slots ───────────────────────────
        Ceramic("CER-360S-2",   9.15, 5.85, 3.35, 0.0, Power(1, 1, 5.45, 5.45, 0)),
        Ceramic("CER-360B-2",   9.15, 5.85, 3.95, 0.0, Power(1, 1, 5.45, 5.45, 0)),
        Ceramic("CER-780S-2",   20.0, 9.5,  4.7,  1.1, Power(1, 1, 12.8, 14.9, 0)),
        Ceramic("CER-780S-4",   19.8, 9.4,  3.8,  1.1, Power(2, 2, 3.8, 6.35, 0)),
        Ceramic("CER-780S-4-2", 19.8, 9.4,  3.8,  1.1, Power(2, 2, 3.8, 6.35, 2)),
        Ceramic("CER-1230S-4",  31.2, 9.4,  4.5,  1.1, Power(2, 2, 11.7, 12.7, 0)),
        Ceramic("CER-1230B-4",  31.2, 9.4,  4.5,  1.1, Power(2, 2, 11.7, 12.7, 0)),
    ];

    public static IReadOnlyList<PackageType> All => _all;

    public static IReadOnlyList<string> Names { get; } = _all.Select(p => p.Name).ToArray();

    public static PackageType Default { get; } = Find(DefaultName)!;

    public static PackageType? Find(string? name)
        => name is null ? null : _all.FirstOrDefault(p => string.Equals(p.Name, name.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase));

    // ── the rows ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A lead as stated: its width at the body's edge and inside, where the wires land. Millimetres.</summary>
    private readonly record struct Stated(string Name, SmtSide Side, double WidthMm, double InnerMm);

    private static IEnumerable<Stated> Row(string prefix, SmtSide side, int n, double w, double wi)
        => Enumerable.Range(1, n).Select(k => new Stated(n == 1 ? prefix : $"{prefix}{k}", side, w, wi));

    /// <summary>Gates along the bottom from the left, then drains along the top, then the video leads: V2 on the right, V1 on the
    /// left. Counter-clockwise, so the drains run from the right; they are NUMBERED from the left, opposite their gates.</summary>
    private static Stated[] Power(int gates, int drains, double w, double wi, int video)
        => [.. Row("G", SmtSide.Bottom, gates, w, wi),
            .. video == 0 ? Array.Empty<Stated>() : [new("V2", SmtSide.Right, 1.0, 1.0)],
            .. Row("D", SmtSide.Top, drains, w, wi).Reverse(),
            .. video == 0 ? Array.Empty<Stated>() : [new("V1", SmtSide.Left, 1.0, 1.0)]];

    private static PackageType Overmold(string name, double x, double y, double h, IReadOnlyList<Stated> leads)
        => Molded(name, x, y, h, leads, insideMm: 0.8, shelfMm: 0.6, leadZMm: 1.55, slugMm: 1.0, toSlugMm: 0.0);

    private static PackageType WideBody(string name, double x)
    {
        string N(int k) => k.ToString(System.Globalization.CultureInfo.InvariantCulture);
        double[] input = [1, .35, .35, .35, .35, 1, .35, .35, .35, .35, 1], output = [1, .35, 5.8, .35, 1];
        return Molded(name, x, 9.0, 2.6,
            [.. input.Select((w, i) => new Stated(N(i + 1), SmtSide.Bottom, w, w)),
             .. output.Select((w, i) => new Stated(N(input.Length + i + 1), SmtSide.Top, w, w))],
            insideMm: 0.7, shelfMm: 0.0, leadZMm: 1.05, slugMm: 0.5, toSlugMm: 0.35);
    }

    /// <summary>A lead held in mold compound: over the ground level with the flange's underside, and its inner edge facing the
    /// flange's.</summary>
    private static PackageType Molded(string name, double x, double y, double h, IReadOnlyList<Stated> leads,
                                      double insideMm, double shelfMm, double leadZMm, double slugMm, double toSlugMm)
        => new(name, [.. leads.Select(l =>
            {
                double shelf = l.InnerMm > l.WidthMm ? shelfMm : 0.0;
                var (l1, c1) = OverPlane(l.WidthMm, insideMm - shelf, leadZMm, MoldEr);
                var (l2, c2) = OverPlane(l.InnerMm, shelf, leadZMm, MoldEr);
                double gap = Math.Sqrt(toSlugMm * toSlugMm + (leadZMm - slugMm) * (leadZMm - slugMm));
                return new PackageLead(l.Name, l.Side, l1 + l2, c1 + c2 + EdgeToEdge(gap, insideMm, l.InnerMm, MoldEr));
            })], "S", x, y, h, null);

    /// <summary>A lead on a ceramic frame 0.55 mm above the flange: through a 1.5 mm wall (1.0 mm with no shelf), then on a
    /// shelf inside it where the wires land.</summary>
    private static PackageType Ceramic(string name, double x, double y, double h, double shelfMm, IReadOnlyList<Stated> leads)
        => new(name, [.. leads.Select(l =>
            {
                var (l1, c1) = OverPlane(l.WidthMm, shelfMm > 0 ? 1.5 : 1.0, 0.55, CeramicEr);
                var (l2, c2) = OverPlane(l.InnerMm, shelfMm, 0.55, CeramicEr);
                return new PackageLead(l.Name, l.Side, l1 + l2, c1 + c2);
            })], "S", x, y, h, null);

    private static PackageType Surface(SmtPackage p)
    {
        var leads = new List<PackageLead>(p.LeadCount);
        var pad = p.ExposedPad;
        foreach (var side in SmtPackage.PinOrder)
        {
            bool alongX = side is SmtSide.Left or SmtSide.Right;
            double body = (double)(alongX ? p.BodyXMm : p.BodyYMm), span = (double)p.SpanOn(side), contact = (double)p.ContactMm;
            bool gull = p.Style == SmtLeadStyle.GullWing;
            // A formed lead runs its foot, its rise and 0.5 mm inside the body; a no-lead contact is its own length.
            const double inside = 0.5;
            double rise = 0.45 * (double)p.HeightMm;
            double length = gull ? (span - body) / 2 + rise + inside : contact;
            foreach (var lead in p.LeadsOn(side))
            {
                double w = (double)lead.WidthMm, c = 0.0;
                if (pad is not null)
                {
                    double padHalf = (double)pad.Max(q => alongX ? q.X : q.Y);
                    double across = body / 2 - (gull ? inside : contact) - padHalf;
                    double gap = gull ? Math.Sqrt(across * across + rise * rise) : Math.Max(across, 0.1);
                    c = EdgeToEdge(gap, gull ? inside : contact, w, MoldEr);
                }
                leads.Add(new PackageLead((leads.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), side,
                                          Bar(length, w, SurfaceLeadMm), c));
            }
        }
        // The exposed pad is numbered after the leads, as a land pattern's pins are.
        return new PackageType(p.Code, leads,
            pad is null ? null : (leads.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            (double)p.BodyXMm, (double)p.BodyYMm, (double)p.HeightMm, p);
    }

    // ── the estimates (millimetres in, henries and farads out) ──────────────────────────────────

    /// <summary>Partial self inductance of a straight flat bar.</summary>
    internal static double Bar(double lengthMm, double widthMm, double thicknessMm)
    {
        double wt = widthMm + thicknessMm;
        return Mu0 / (2 * Math.PI) * lengthMm * 1e-3 * (Math.Log(2 * lengthMm / wt) + 0.5 + 0.2235 * wt / lengthMm);
    }

    /// <summary>A lead over a plane, as a short microstrip: its inductance and its capacitance.</summary>
    internal static (double L, double C) OverPlane(double widthMm, double lengthMm, double heightMm, double er)
    {
        if (lengthMm <= 0) return (0.0, 0.0);
        double u = widthMm / heightMm, z = HammerstadJensen.StaticZ0Air(u), len = lengthMm * 1e-3;
        return (z / C0 * len, HammerstadJensen.StaticEeff(u, er) / (C0 * z) * len);
    }

    /// <summary>Two coplanar edges facing each other across <paramref name="gapMm"/>, each strip <paramref name="depthMm"/> deep.</summary>
    internal static double EdgeToEdge(double gapMm, double depthMm, double widthMm, double er)
    {
        double k = gapMm / (gapMm + 2 * depthMm);
        return Eps0 * er * EllipticRatio.Of(Math.Sqrt(1 - k * k), k) * widthMm * 1e-3;
    }
}

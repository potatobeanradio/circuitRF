// Every package type the Package component offers: the surface-mount ones (SmtPackageTable) and the ones that sit in a board
// cutout (PackageBodies). For each, its leads in pin order, the side each leaves on, and an ESTIMATE of each lead's inductance
// and capacitance from its typical dimensions. Adding a package is adding a row to one of those tables.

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
/// <param name="FlangeMm">The exposed pad's or flange's thickness; 0 where the package has none.</param>
/// <param name="Surface">The surface-mount row it is drawn on a board from, or null for a package that sits in a cutout.</param>
public sealed record PackageType(string Name, IReadOnlyList<PackageLead> Leads, string? PadName,
                                 double BodyXMm, double BodyYMm, double HeightMm, double FlangeMm, SmtPackage? Surface)
{
    /// <summary>What an inside pin's name adds to its lead's.</summary>
    public const string InsideSuffix = "i";

    /// <summary>The leads, and the exposed pad or flange where there is one: the pins a board sees.</summary>
    public int OuterPinCount => Leads.Count + (PadName is null ? 0 : 1);

    /// <summary>The outside pins the board itself joins: all of them, less a cutout package's flange, which the carrier beneath the
    /// board grounds.</summary>
    public int BoardPinCount => Surface is null ? Leads.Count : OuterPinCount;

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
    private const double MoldEr = 3.8, CeramicEr = 9.8;

    private static readonly PackageType[] _all =
    [
        .. SmtPackageTable.All.Select(p => Surface(PackageBodies.Find(p.Code)!, p)),
        .. PackageBodies.All.Where(b => b.Cutout).Select(b => b.Family == PackageFamily.Ceramic ? Ceramic(b) : Molded(b)),
    ];

    private static readonly Dictionary<(string Name, int Mil), PackageType> _byFlange =
        (from b in PackageBodies.All where b.FlangeMil is not null
         from mil in PackageFlange.Mils where mil != b.FlangeMil
         select (b.Name, mil, Type: Surface(b.WithFlange(mil), SmtPackageTable.Find(b.Name)!))).ToDictionary(t => (t.Name, t.mil), t => t.Type);

    public static IReadOnlyList<PackageType> All => _all;

    /// <summary>The type with a frame <paramref name="mil"/> thick: the type itself where that is null, or no choice it has.</summary>
    public static PackageType WithFlange(PackageType type, int? mil)
        => mil is { } m && _byFlange.TryGetValue((type.Name, m), out var other) ? other : type;

    public static IReadOnlyList<string> Names { get; } = _all.Select(p => p.Name).ToArray();

    public static PackageType Default { get; } = Find(DefaultName)!;

    public static PackageType? Find(string? name)
        => name is null ? null : _all.FirstOrDefault(p => string.Equals(p.Name, name.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase));

    // ── the rows ────────────────────────────────────────────────────────────────────────────────

    /// <summary>A lead held in mold compound: over the ground level with the flange's underside, and its inner edge facing the
    /// flange's.</summary>
    private static PackageType Molded(PackageBody b)
    {
        double inside = (double)b.LeadInMm, z = (double)b.LeadZMm, down = z - (double)b.SlugTMm;
        double across = Math.Max(0.0, (double)(b.BodyYMm / 2 - b.LeadInMm - b.SlugYMm / 2));
        double gap = Math.Sqrt(across * across + down * down);
        return Type(b, l =>
        {
            double w = (double)l.WidthMm, wi = (double)l.InnerWidthMm, shelf = wi > w ? (double)b.ShelfMm : 0.0;
            var (l1, c1) = OverPlane(w, inside - shelf, z, MoldEr);
            var (l2, c2) = OverPlane(wi, shelf, z, MoldEr);
            return (l1 + l2, c1 + c2 + EdgeToEdge(gap, inside, wi, MoldEr));
        });
    }

    /// <summary>A lead on a ceramic frame above the flange: through the wall, then over a shelf inside it where the wires land.</summary>
    private static PackageType Ceramic(PackageBody b)
        => Type(b, l =>
        {
            const double frame = (double)PackageBody.FrameHeightMm;
            var (l1, c1) = OverPlane((double)l.WidthMm, (double)b.WallMm, frame, CeramicEr);
            var (l2, c2) = OverPlane((double)l.InnerWidthMm, (double)b.ShelfMm, frame, CeramicEr);
            return (l1 + l2, c1 + c2);
        });

    private static PackageType Type(PackageBody b, Func<PackageLeadBody, (double L, double C)> estimate)
        => new(b.Name, [.. b.Leads.Select(l => { var (h, c) = estimate(l); return new PackageLead(l.Name, l.Side, h, c); })],
               b.PadName, (double)b.BodyXMm, (double)b.BodyYMm, (double)b.HeightMm, (double)b.PadTopMm, null);

    private static PackageType Surface(PackageBody b, SmtPackage p)
    {
        double leadT = (double)b.LeadTMm;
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
                                          Bar(length, w, leadT), c));
            }
        }
        // The exposed pad is numbered after the leads, as a land pattern's pins are.
        return new PackageType(p.Code, leads,
            pad is null ? null : (leads.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            (double)p.BodyXMm, (double)p.BodyYMm, (double)p.HeightMm, pad is null ? 0.0 : (double)b.PadTopMm, p);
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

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

/// <summary>The coupling between two leads that run side by side (DOH-8 R-doh8-1).</summary>
/// <param name="A">The first lead's index in pin order (0-based).</param>
/// <param name="B">The second's, greater than <paramref name="A"/>.</param>
/// <param name="Mutual">Estimated mutual inductance, henries: positive with both leads' currents flowing inward.</param>
/// <param name="Capacitance">Estimated capacitance between the two, in farads: the capacitor drawn between them, not a Maxwell
/// matrix entry.</param>
public sealed record PackageCoupling(int A, int B, double Mutual, double Capacitance);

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

    /// <summary>Each pair of neighbouring leads on one side, with its estimated coupling. Leads on different sides, and leads
    /// further apart than the next one, are not coupled.</summary>
    public IReadOnlyList<PackageCoupling> Couplings { get; init; } = [];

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
    private static PackageType Molded(PackageBody b, bool raw = false)
    {
        double inside = (double)b.LeadInMm, z = (double)b.LeadZMm, down = z - (double)b.SlugTMm;
        double across = Math.Max(0.0, (double)(b.BodyYMm / 2 - b.LeadInMm - b.SlugYMm / 2));
        double gap = Math.Sqrt(across * across + down * down);
        return Type(b, raw, l =>
        {
            double w = (double)l.WidthMm, wi = (double)l.InnerWidthMm, shelf = wi > w ? (double)b.ShelfMm : 0.0;
            var (l1, c1) = OverPlane(w, inside - shelf, z, MoldEr);
            var (l2, c2) = OverPlane(wi, shelf, z, MoldEr);
            return (l1 + l2, c1 + c2 + EdgeToEdge(gap, inside, wi, MoldEr));
        }, (p, q, pitch) =>
        {
            double shelf = (double)p.InnerWidthMm > (double)p.WidthMm ? (double)b.ShelfMm : 0.0;
            return (ImageMutual(inside, pitch, z + (double)b.LeadTMm / 2),
                    CoupledOverPlane(Wider(p, q, outer: true), pitch, inside - shelf, z, MoldEr)
                    + CoupledOverPlane(Wider(p, q, outer: false), pitch, shelf, z, MoldEr));
        });
    }

    /// <summary>A lead on a ceramic frame above the flange: through the wall, then over a shelf inside it where the wires land.</summary>
    private static PackageType Ceramic(PackageBody b, bool raw = false)
        => Type(b, raw, l =>
        {
            const double frame = (double)PackageBody.FrameHeightMm;
            var (l1, c1) = OverPlane((double)l.WidthMm, (double)b.WallMm, frame, CeramicEr);
            var (l2, c2) = OverPlane((double)l.InnerWidthMm, (double)b.ShelfMm, frame, CeramicEr);
            return (l1 + l2, c1 + c2);
        }, (p, q, pitch) =>
        {
            const double frame = (double)PackageBody.FrameHeightMm;
            return (ImageMutual((double)(b.WallMm + b.ShelfMm), pitch, frame + (double)b.LeadTMm / 2),
                    CoupledOverPlane(Wider(p, q, outer: true), pitch, (double)b.WallMm, frame, CeramicEr)
                    + CoupledOverPlane(Wider(p, q, outer: false), pitch, (double)b.ShelfMm, frame, CeramicEr));
        });

    private static PackageType Type(PackageBody b, bool raw, Func<PackageLeadBody, (double L, double C)> estimate,
                                    Func<PackageLeadBody, PackageLeadBody, double, (double M, double C)> coupling)
    {
        // A solved type's factors apply to the leads the solve had; a -2 type's video leads keep the estimate alone.
        var fix = raw ? null : PackageCorrections.Find(b.Name);
        var solved = fix is null ? [] : PackageBodies.Find(fix.Type)?.Leads.Select(l => l.Name).ToHashSet() ?? [];
        bool Fixed(PackageLeadBody l) => solved.Contains(l.Name);
        return new(b.Name, [.. b.Leads.Select(l =>
               {
                   var (h, c) = estimate(l);
                   return Fixed(l) ? new PackageLead(l.Name, l.Side, h * fix!.L, c * fix.C) : new PackageLead(l.Name, l.Side, h, c);
               })],
               b.PadName, (double)b.BodyXMm, (double)b.BodyYMm, (double)b.HeightMm, (double)b.PadTopMm, null)
        {
            Couplings = Neighbours(b.Leads.Select(l => (l.Side, (double)l.CentreMm)).ToList(), (j, k, pitch) =>
            {
                var (m, c) = coupling(b.Leads[j], b.Leads[k], pitch);
                return Fixed(b.Leads[j]) && Fixed(b.Leads[k]) ? (m * fix!.M, c * fix.Cm) : (m, c);
            }),
        };
    }

    /// <summary>The estimates of a cutout type before any 3D correction: what <see cref="PackageCorrections"/>' factors multiply.</summary>
    public static PackageType? Uncorrected(string name)
        => PackageBodies.Find(name) is { Cutout: true } b ? (b.Family == PackageFamily.Ceramic ? Ceramic(b, raw: true) : Molded(b, raw: true)) : null;

    /// <summary>The wider of two neighbours' widths on one section: the gap between them is the pitch less it.</summary>
    private static double Wider(PackageLeadBody p, PackageLeadBody q, bool outer)
        => outer ? Math.Max((double)p.WidthMm, (double)q.WidthMm) : Math.Max((double)p.InnerWidthMm, (double)q.InnerWidthMm);

    /// <summary>Each lead with the next one along its own side, by centre.</summary>
    private static IReadOnlyList<PackageCoupling> Neighbours(IReadOnlyList<(SmtSide Side, double Centre)> leads,
                                                             Func<int, int, double, (double M, double C)> coupling)
    {
        var list = new List<PackageCoupling>();
        foreach (var side in leads.Select(l => l.Side).Distinct())
        {
            int[] on = [.. Enumerable.Range(0, leads.Count).Where(k => leads[k].Side == side).OrderBy(k => leads[k].Centre)];
            for (int n = 0; n + 1 < on.Length; n++)
            {
                int j = Math.Min(on[n], on[n + 1]), k = Math.Max(on[n], on[n + 1]);
                var (m, c) = coupling(j, k, Math.Abs(leads[k].Centre - leads[j].Centre));
                if (m > 0 || c > 0) list.Add(new PackageCoupling(j, k, m, c));
            }
        }
        return [.. list.OrderBy(c => c.A).ThenBy(c => c.B)];
    }

    private static PackageType Surface(PackageBody b, SmtPackage p)
    {
        double leadT = (double)b.LeadTMm;
        var leads = new List<PackageLead>(p.LeadCount);
        var lengths = new List<double>(p.LeadCount);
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
                lengths.Add(length);
            }
        }
        // The exposed pad is numbered after the leads, as a land pattern's pins are.
        return new PackageType(p.Code, leads,
            pad is null ? null : (leads.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            (double)p.BodyXMm, (double)p.BodyYMm, (double)p.HeightMm, pad is null ? 0.0 : (double)b.PadTopMm, p)
        {
            // No plane under a surface lead: partial mutual inductance of two bars, and the coplanar capacitance across their gap.
            Couplings = Neighbours([.. b.Leads.Select(l => (l.Side, (double)l.CentreMm))], (j, k, pitch) =>
            {
                double w = Math.Max((double)b.Leads[j].WidthMm, (double)b.Leads[k].WidthMm), length = lengths[j];
                return pitch <= w ? (0.0, 0.0) : (BarMutual(length, pitch), EdgeToEdge(pitch - w, w, length, MoldEr));
            }),
        };
    }

    // ── the estimates (millimetres in, henries and farads out) ──────────────────────────────────

    /// <summary>Partial self inductance of a straight flat bar.</summary>
    internal static double Bar(double lengthMm, double widthMm, double thicknessMm)
    {
        double wt = widthMm + thicknessMm;
        return Mu0 / (2 * Math.PI) * lengthMm * 1e-3 * (Math.Log(2 * lengthMm / wt) + 0.5 + 0.2235 * wt / lengthMm);
    }

    /// <summary>Partial mutual inductance of two parallel bars <paramref name="lengthMm"/> long, side by side,
    /// <paramref name="pitchMm"/> apart centre to centre.</summary>
    internal static double BarMutual(double lengthMm, double pitchMm)
    {
        double l = lengthMm, d = pitchMm;
        return Mu0 / (2 * Math.PI) * l * 1e-3 * (Math.Log(l / d + Math.Sqrt(1 + l * l / (d * d))) - Math.Sqrt(1 + d * d / (l * l)) + d / l);
    }

    /// <summary>Two leads side by side over a plane, <paramref name="lengthMm"/> long and <paramref name="pitchMm"/> apart, their centres
    /// <paramref name="heightMm"/> above it: the mutual inductance of the two loops each makes with its image in the plane. A lead this
    /// short is no transmission line: its coupling falls off as a loop's does, far faster than two long lines' would.</summary>
    internal static double ImageMutual(double lengthMm, double pitchMm, double heightMm)
        => lengthMm <= 0 ? 0.0 : Math.Max(0.0, BarMutual(lengthMm, pitchMm) - BarMutual(lengthMm, Math.Sqrt(pitchMm * pitchMm + 4 * heightMm * heightMm)));

    /// <summary>Two equal leads side by side over a plane, as a short pair of coupled microstrips: the capacitance between them, half the
    /// difference of the odd and even modes' capacitances. The gap is the pitch less the width; none where they touch.</summary>
    internal static double CoupledOverPlane(double widthMm, double pitchMm, double lengthMm, double heightMm, double er)
    {
        double gapMm = pitchMm - widthMm;
        if (lengthMm <= 0 || gapMm <= 0) return 0.0;
        double u = widthMm / heightMm, g = gapMm / heightMm;
        var (ee, eo) = KirschningJansenCoupled.StaticEeff(u, g, er);
        double ze = KirschningJansenCoupled.StaticZe(u, g, er, ee), zo = KirschningJansenCoupled.StaticZo(u, g, er, eo);
        return Math.Max((Math.Sqrt(eo) / zo - Math.Sqrt(ee) / ze) / (2 * C0), 0.0) * lengthMm * 1e-3;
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

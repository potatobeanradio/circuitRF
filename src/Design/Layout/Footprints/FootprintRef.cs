// The built-in footprint reference grammar — R-fp1-5.
//
//     smt:<case>            density defaults to N
//     smt:<case>@<density>  density is M, N or L
//     smt:<package>@<density>:<pads>  which pads are which port (PadAssignment)
//     smt:<package>+20mil@<density>   a DFN's or QFN's frame thickness, where it is not the type's own (PackageFlange)
//     smt:<package>+straight@<density>  a package's bias leads left straight, out of its ends (PackageBiasLeads)
//
// The parser is TOTAL: it returns a refusal sentence, never throws and never falls back. An unknown
// case lists the codes it does know, which is the rule `--tech` already follows.
//
// The grammar is deliberately NOT a path (R-fp1-5b). A Footprint value that parses as `smt:` is a
// built-in; ANYTHING else is a relative path to a .clay or a cell folder, resolved by brief 3
// exactly as CellRef is. One discriminator, no third case — which is why TryParse's refusal for a
// string with no scheme says only "this is not a built-in" and does not speculate about what it is.

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>
/// A reference to one of circuitRF's built-in land patterns: a two-terminal case size, a multi-pin surface-mount package or a package
/// that sits in a board cutout, and a density level. Exactly one of <see cref="Case"/>, <see cref="Package"/> and
/// <see cref="Cutout"/> is set.
/// </summary>
public sealed record FootprintRef
{
    public FootprintRef(SmtCase c, DensityLevel density) { Case = c; Density = density; }
    public FootprintRef(SmtPackage p, DensityLevel density) { Package = p; Density = density; }
    public FootprintRef(PackageBody cutout, DensityLevel density) { Cutout = cutout; Density = density; }

    /// <summary>The two-terminal case, or null for a package.</summary>
    public SmtCase? Case { get; }

    /// <summary>The multi-pin surface-mount package, or null for anything else.</summary>
    public SmtPackage? Package { get; }

    /// <summary>The package that sits in a board cutout, or null for anything else. Its flange is grounded by the carrier, so its
    /// pattern has a pad for each lead and none for <c>S</c>.</summary>
    public PackageBody? Cutout { get; }

    /// <summary>Whether this is a package of either sort rather than a two-terminal case.</summary>
    public bool IsPackage => Package is not null || Cutout is not null;

    public DensityLevel Density { get; init; }

    /// <summary>Which pads are which port, in <see cref="PadAssignment.Canonical"/>'s spelling; null when pad k is port k.</summary>
    public string? Pads { get; private init; }

    /// <summary>The pads of each port in port order, or null when pad k is port k.</summary>
    public IReadOnlyList<IReadOnlyList<int>>? PadsByPort
        => Pads is not null && PadAssignment.TryParse(Pads, PadCount, out var ports, out _) ? ports : null;

    /// <summary>How many ports a part on this pattern has: its pads, or the ports they are assigned to.</summary>
    public int PortCount => PadsByPort?.Count ?? PadCount;

    /// <summary>This pattern with the pads assigned as <paramref name="text"/> says; blank is pad k to port k. Null and a
    /// sentence when the text does not read.</summary>
    public FootprintRef? WithPads(string? text, out string? refusal)
    {
        refusal = null;
        if (string.IsNullOrWhiteSpace(text)) return this with { Pads = null };
        if (Package is null) { refusal = $"{Code} has one pad for each port."; return null; }
        return PadAssignment.TryParse(text, PadCount, out var ports, out refusal)
            ? this with { Pads = PadAssignment.Canonical(ports, PadCount) } : null;
    }

    /// <summary>This pattern carrying what else <paramref name="other"/> states: its pad assignment where both have the same pads to
    /// assign, and its flange and bias leads where both are one package.</summary>
    public FootprintRef WithChoicesOf(FootprintRef? other)
    {
        var r = other?.Pads is { } pads && Package is not null && other.PadCount == PadCount ? this with { Pads = pads } : this;
        if (other?.Code != Code) return r;
        return (other.FlangeMil is { } mil ? r.WithFlange(mil) : r).WithStraightBias(other.StraightBias);
    }

    /// <summary>A leadless package's frame thickness in mils; null where it is the type's own. The land pattern is the same: this is the
    /// body that stands on it.</summary>
    public int? FlangeMil { get; private init; }

    /// <summary>The frame thicknesses this package can have are <see cref="PackageFlange.Mils"/>; false where it has no such choice.</summary>
    public bool HasFlangeChoice => Package is not null && PackageBodies.Find(Package.Code)?.FlangeMil is not null;

    /// <summary>This pattern with a frame <paramref name="mil"/> thick; null, or the type's own thickness, states none.</summary>
    public FootprintRef WithFlange(int? mil)
        => this with { FlangeMil = HasFlangeChoice && mil != PackageBodies.Find(Package!.Code)!.FlangeMil ? mil : null };

    /// <summary>Whether the package's bias leads are left straight, out of its ends, rather than bent round beside the drain leads.</summary>
    public bool StraightBias { get; private init; }

    /// <summary>This pattern with the package's bias leads <paramref name="straight"/>; itself where it has none.</summary>
    public FootprintRef WithStraightBias(bool straight) => this with { StraightBias = straight && Cutout?.HasBiasLeads == true };

    /// <summary>The body that stands on this pattern, or null for a two-terminal case.</summary>
    public PackageBody? Body => PackageBodies.Find(PackageName)?.WithFlange(FlangeMil).WithBiasLeads(StraightBias);

    /// <summary>The case code or the package's name: what a label on a drawing reads.</summary>
    public string Code => PackageName ?? Case!.Code;

    /// <summary>The package type's name, or null for a two-terminal case.</summary>
    public string? PackageName => Package?.Code ?? Cutout?.Name;

    /// <summary>The picker's row, with no density in it.</summary>
    public string BodyDisplay => Package?.Display ?? Cutout?.Display ?? Case!.Display;

    /// <summary>How many pads the pattern has.</summary>
    public int PadCount => Package?.PadCount ?? Cutout?.Leads.Count ?? 2;

    /// <summary>Every built-in pattern at the default density: the case sizes, then the packages.</summary>
    public static IReadOnlyList<FootprintRef> All { get; } =
        [.. SmtCaseTable.All.Select(c => new FootprintRef(c, DefaultDensity)), .. SmtPackageTable.All.Select(p => new FootprintRef(p, DefaultDensity)),
         .. PackageBodies.All.Where(b => b.Cutout).Select(b => new FootprintRef(b, DefaultDensity))];

    /// <summary>The package type <paramref name="type"/>'s land pattern.</summary>
    public static FootprintRef For(PackageType type, DensityLevel density = DefaultDensity)
        => type.Surface is { } surface ? new(surface, density) : new(PackageBodies.Find(type.Name)!, density);

    /// <summary>
    /// Reserved (R-fp1-5c). A user's own <c>.clay</c> named <c>smt:something</c> cannot exist —
    /// <c>:</c> is not a path character on Windows and is a foot-gun on the others — so the built-in
    /// space and the path space cannot collide.
    /// </summary>
    public const string Scheme = "smt:";

    /// <summary>The default density when a reference names none — general commercial reflow.</summary>
    public const DensityLevel DefaultDensity = DensityLevel.Nominal;

    /// <summary><c>M</c>, <c>N</c> or <c>L</c>.</summary>
    public string DensityCode => CodeOf(Density);

    /// <summary>
    /// The cell-view suffix for this density — <c>-M</c>, <c>""</c> (nominal) and <c>-L</c>.
    ///
    /// <para>R-fp1-2c: this is <c>ComponentImport</c>'s existing variant concept, not a second one.
    /// <c>BuiltLayout.Variant</c> is already R-PL1-25's density suffix, and the nominal pattern is
    /// already the one that becomes <c>PrimaryLayout</c>. A generated pattern and an imported one
    /// must spell a density the same way or the picker lists the same thing twice.</para>
    /// </summary>
    public string VariantSuffix => DensityVariant.SuffixOf(Density);

    /// <summary>The canonical spelling, density always stated: <c>smt:0402@N</c>. This is the
    /// generator id, so two densities of one case are two ids and therefore two generated cells
    /// (R-fp1-2b) rather than one that silently serves both.</summary>
    public override string ToString() => $"{Scheme}{Code}{(FlangeMil is { } mil ? $"+{mil}mil" : "")}{(StraightBias ? "+straight" : "")}@{DensityCode}{(Pads is null ? "" : ":" + Pads)}";

    /// <summary>What a list, a tooltip or a refusal reads — the case's own §1e spelling with the
    /// density named.</summary>
    public string Display => $"{BodyDisplay}   density {DensityCode}";

    public static string CodeOf(DensityLevel d) => d switch
    {
        DensityLevel.Most  => "M",
        DensityLevel.Least => "L",
        _ => "N",
    };

    /// <summary>True when <paramref name="text"/> claims to be a built-in reference at all — i.e.
    /// whether the <c>smt:</c> discriminator fired. A true here with a failed
    /// <see cref="TryParse"/> is a MALFORMED built-in, which is a refusal; a false is a path, which
    /// is brief 3's business.</summary>
    public static bool IsBuiltInReference(string? text)
        => text is not null && text.AsSpan().TrimStart().StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses a built-in footprint reference. Total: returns either a reference or a sentence, never
    /// both and never neither, and never throws (R-fp1-5a).
    /// </summary>
    public static bool TryParse(string? text, out FootprintRef? reference, out string? refusal)
    {
        reference = null;
        refusal = null;

        string s = (text ?? "").Trim();
        if (s.Length == 0)
        {
            refusal = "a footprint reference is empty. A built-in land pattern is spelled " +
                      "smt:<case>[@<density>] — for example smt:0402@N.";
            return false;
        }

        if (!s.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            refusal = $"'{s}' is not a built-in footprint reference. A built-in is spelled " +
                      "smt:<case>[@<density>] — for example smt:0402@N.";
            return false;
        }

        string body = s[Scheme.Length..].Trim();
        if (body.Length == 0)
        {
            refusal = "'smt:' names no case size. " + CodeList();
            return false;
        }

        string? pads = null;
        if (body.IndexOf(':') is >= 0 and var colon) (body, pads) = (body[..colon].TrimEnd(), body[(colon + 1)..]);

        string casePart = body;
        var density = DefaultDensity;

        int at = body.IndexOf('@');
        if (at >= 0)
        {
            if (body.IndexOf('@', at + 1) >= 0)
            {
                refusal = $"'{s}' states a density more than once. A built-in is spelled " +
                          "smt:<case>[@<density>] — for example smt:0402@N.";
                return false;
            }

            casePart = body[..at].Trim();
            string densityPart = body[(at + 1)..].Trim();
            if (!TryParseDensity(densityPart, out density))
            {
                refusal = densityPart.Length == 0
                    ? $"'{s}' ends in '@' and names no density level. {DensityList()}"
                    : $"'{densityPart}' is not a density level. {DensityList()}";
                return false;
            }
        }

        int? flange = null;
        bool straight = false;
        if (casePart.EndsWith("+straight", StringComparison.OrdinalIgnoreCase)) (straight, casePart) = (true, casePart[..^"+straight".Length].Trim());
        if (casePart.IndexOf('+') is >= 0 and var plus)
        {
            string stated = casePart[(plus + 1)..].Trim();
            casePart = casePart[..plus].Trim();
            if (!PackageFlange.TryParse(stated, out flange) || flange is null)
            {
                refusal = $"'{stated}' is not a flange thickness. The choices are {string.Join(", ", PackageFlange.Mils.Select(m => $"+{m}mil"))}.";
                return false;
            }
        }

        if (casePart.Length == 0)
        {
            refusal = $"'{s}' names no case size. " + CodeList();
            return false;
        }

        if (SmtCaseTable.Find(casePart) is { } found) reference = new FootprintRef(found, density);
        else if (SmtPackageTable.Find(casePart) is { } package) reference = new FootprintRef(package, density);
        else if (PackageBodies.Find(casePart) is { } cutout) reference = new FootprintRef(cutout, density);
        else refusal = $"'{casePart}' is not a case size or package circuitRF knows. " + CodeList();
        if (flange is not null && reference is { HasFlangeChoice: false })
        {
            refusal = $"{reference.Code} has no choice of flange thickness: only a DFN or QFN has.";
            reference = null;
            return false;
        }
        if (flange is not null) reference = reference?.WithFlange(flange);
        if (straight && reference is not null && !(reference = reference.WithStraightBias(true)).StraightBias)
        {
            refusal = $"{reference.Code} has no bias leads to leave straight.";
            reference = null;
            return false;
        }
        if (reference is not null && pads is not null) reference = reference.WithPads(pads, out refusal);
        return reference is not null;
    }

    /// <summary>The reference for a case at a density, with no parsing — for a picker, which has the
    /// case in hand and would otherwise have to spell a string in order to read it back.</summary>
    public static FootprintRef For(SmtCase c, DensityLevel density = DefaultDensity) => new(c, density);

    private static bool TryParseDensity(string text, out DensityLevel density)
    {
        density = DefaultDensity;
        if (text.Length == 0) return false;
        switch (text.ToUpperInvariant())
        {
            case "M": density = DensityLevel.Most;    return true;
            case "N": density = DensityLevel.Nominal; return true;
            case "L": density = DensityLevel.Least;   return true;
            default: return false;
        }
    }

    private static string CodeList()
        => "The case sizes circuitRF generates are: " + string.Join(", ", SmtCaseTable.Codes) +
           ". The packages are: " + string.Join(", ", PackageBodies.All.Select(b => b.Name)) + ".";

    private static string DensityList()
        => "IPC-7351B density levels are M (most land protrusion), N (nominal — the default) and " +
           "L (least). Omit '@<density>' for N.";
}

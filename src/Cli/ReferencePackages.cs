// `reference packages` — every package type the Package component offers, generated from the table the component reads, so an
// agent can find the values `Package=` takes and what each one is without reading the whole component catalogue.

using System.Globalization;
using System.Text;
using CircuitRF.Core.Packages;
using RfCore.Export;

namespace CircuitRF.Cli;

internal static partial class Reference
{
    /// <summary>The package types.</summary>
    public const string PackagesTopic = "packages";

    private const string PackagesTitle = "Package types";

    private static string PackagesSummary =>
        $"Generated from the package table the Package component reads: the {PackageTypes.All.Count} values Package= takes, " +
        "each one's body, leads, pad or flange and how it mounts, and how to place one in a .cnl. Name one for its pins and " +
        "each lead's estimated L and C.";

    private static int Packages(string? name)
    {
        string text;
        if (name is null) text = PackagesText();
        else if (PackageTypes.Find(name) is { } type) text = RenderPackage(type);
        else return JsonRun.Fail(CliDiagnostics.ReferenceUnknownPackage(name, string.Join(", ", PackageTypes.Names)));

        JsonRun.Reference = new ReferenceReportJson(null, new ReferenceTopicJson(
            PackagesTopic, PackagesTitle, PackagesSummary, ByteLength(text), text), null);
        Console.Out.Write(text);
        return 0;
    }

    /// <summary>The list's own text — what the topic list and the resource listing measure.</summary>
    public static string PackagesText()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Package types — the values the Package component's Package= takes");
        sb.AppendLine();
        sb.AppendLine("A Package is what connects a die to the board. Each lead has two pins: the outside one (1, G1) is the");
        sb.AppendLine("board's, the inside one (1i, G1i) is where a bond wire lands. The exposed pad or flange is the last pin and");
        sb.AppendLine("has both too. Pins run outside pins in order, then the inside pins in the same order.");
        sb.AppendLine();
        sb.AppendLine("In a .cnl, one net per pin in that order, then the parameters:");
        sb.AppendLine("    Package:PKG1  <outside nets...> <inside nets...>  Package=SOIC-8-EP  Density=Nominal  Flange=Typical");
        sb.AppendLine("  Density: Nominal, Most or Least (land size). Flange (DFN and QFN only): Typical, 8 mil, 10 mil or 20 mil.");
        sb.AppendLine("  L, C: every lead's inductance (nH) and capacitance to the pad (pF); empty is the estimate, 0 removes it.");
        sb.AppendLine("  Put the die's parts on the inside nets and wire them with a wBond; Update Layout places the land pattern.");
        sb.AppendLine("  A surface-mount type is also a footprint any part can take: Footprint=smt:<name>@N (or @M, @L).");
        sb.AppendLine("  'reference components Package' gives the parameters; 'reference component-notes' (#package) the full page.");
        sb.AppendLine();
        sb.AppendLine("  name                 body (mm)          height  leads  pad/flange  mounts");
        foreach (var p in PackageTypes.All)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {p.Name,-20} {Mm(p.BodyXMm) + " x " + Mm(p.BodyYMm),-18} {Mm(p.HeightMm),6}  {p.Leads.Count,5}  {PadWords(p),-10}  {Mounts(p)}"));
        sb.AppendLine();
        sb.AppendLine($"Default: {PackageTypes.DefaultName}. 'reference packages <name>' gives one type's pins and estimates.");
        return sb.ToString();
    }

    private static string RenderPackage(PackageType p)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{p.Name}   body {Mm(p.BodyXMm)} x {Mm(p.BodyYMm)} mm, {Mm(p.HeightMm)} mm high, {Mounts(p)}"));
        sb.AppendLine($"  leads: {p.Leads.Count}   pad/flange: {(p.PadName is null ? "none" : $"pin {p.PadName}, {Mm(p.FlangeMm)} mm thick")}");
        sb.AppendLine($"  pins ({p.PinCount}, the .cnl net order): {string.Join(" ", p.PinNames)}");
        if (p.Surface is not null)
            sb.AppendLine($"  footprint: smt:{p.Name}@N   (@M most, @L least solder)");
        else
            sb.AppendLine("  footprint: a board cutout with a land per lead; the flange S has no land, the carrier grounds it");
        sb.AppendLine();
        sb.AppendLine("  lead  side    L (nH)   C (pF)   estimated from typical dimensions; check the part's drawing");
        foreach (var l in p.Leads)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {l.Name,-5} {l.Side,-7} {l.Inductance * 1e9,6:0.000}   {l.Capacitance * 1e12,6:0.000}"));
        if (p.Couplings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("  leads    M (pH)   Cm (fF)   neighbours on one side; M[j,k] and Cm[j,k] (lead numbers) replace them, 0 removes");
            foreach (var c in p.Couplings)
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {p.Leads[c.A].Name + "-" + p.Leads[c.B].Name,-8} {c.Mutual * 1e12,6:0.00}   {c.Capacitance * 1e15,6:0.00}   M[{c.A + 1},{c.B + 1}]"));
        }
        sb.AppendLine();
        sb.AppendLine($"  {PackageCorrections.Describe(p.Name)}");
        if (PackageBodies.Find(p.Name) is { } body)
        {
            var inside = PackageInside.Of(body);
            sb.AppendLine(inside.Attach.X > 0
                ? string.Create(CultureInfo.InvariantCulture,
                    $"  inside: {Mm(inside.Attach.X)} x {Mm(inside.Attach.Y)} mm to place dies and capacitors on ({Mm(inside.AttachMm2)} mm²), lead ends:")
                : "  inside: no pad or flange to place a die on");
            if (inside.Attach.X > 0)
                foreach (var e in inside.InnerEnds)
                    sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                        $"    {e.Name,-4} {Mm(e.WidthMm)} x {Mm(e.HeightMm)} mm at ({Mm(e.XMm)}, {Mm(e.YMm)})"));
        }
        sb.AppendLine();
        sb.AppendLine($"    Package:PKG1  <{p.PinCount} nets>  Package={p.Name}");
        return sb.ToString();
    }

    private static string Mm(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string PadWords(PackageType p) => p.PadName is null ? "none" : $"pin {p.PadName}";

    private static string Mounts(PackageType p) => p.Surface is null
        ? "board cutout"
        : p.Surface.Style == SmtLeadStyle.NoLead ? "surface, no-lead" : "surface, gull-wing";
}

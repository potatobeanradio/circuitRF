using CircuitRF.Design.Schematic;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>What a package in a board cutout needs said about the carrier it is bolted to, which nothing here draws.</summary>
public static class CutoutPackages
{
    /// <summary>Follows the part's name; <c>{net}</c> is the net the flange is on.</summary>
    public const string FlangeWarning = "pin S is on net {net}: the flange is grounded by the carrier, and the board cannot connect it.";

    /// <summary>The net a cutout package's flange is on when that is not ground, or null.</summary>
    public static string? UngroundedFlange(EditableComponent? comp, IReadOnlyList<string>? nets)
        => comp?.PackageType() is { Surface: null, PadName: not null } type && nets is not null && nets.Count > type.Leads.Count
           && nets[type.Leads.Count] is var net && net != "0" ? net : null;

    /// <summary>How deep the carrier's pocket is under the board, and whether there is one; null with no board thickness to take it from.</summary>
    public static (string Text, bool Fits)? Pocket(PackageType type, Technology? technology)
    {
        if (PackageBodies.Find(type.Name) is not { } body || technology is null) return null;
        // From the top conductor down: a soldermask above it is under no lead.
        var stack = technology.Stackup.Layers.Where(l => l.Kind != StackupKind.Via).SkipWhile(l => l.Kind != StackupKind.Conductor).ToList();
        if (stack.Count == 0) return null;
        decimal Mm(long dbu) => dbu / (1000m * LayoutUnits.DefaultDbuPerMicron);
        decimal copper = Mm(stack[0].ThicknessDbu), board = Mm(stack.Skip(1).Sum(l => l.ThicknessDbu));
        if (board <= 0) return null;
        decimal pocket = CutoutLandPattern.PocketDepthMm(body, copper, board);
        return pocket > 0
            ? (FormattableString.Invariant($"{type.Name}: carrier pocket {pocket:0.00} mm deep"), true)
            : (FormattableString.Invariant($"{type.Name}: the board is {board + copper:0.00} mm thick and the leads are {body.LeadZMm:0.00} mm above the flange's base, so the flange cannot reach the carrier"), false);
    }
}

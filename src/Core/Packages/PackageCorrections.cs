// Correction factors of the lead estimates, from one 3D EM solve of a package type at its default dimensions (package-library.md §5,
// DOH-8 R-doh8-2). PackageTypes multiplies its estimates by them; a type with no row is the estimate alone, and says so.

namespace CircuitRF.Core.Packages;

/// <summary>One type's factors: what the 3D solve gave over what the estimate gives, for each lead's L and C and each neighbouring
/// pair's M and Cm.</summary>
/// <param name="Type">The package type, and the types that share its leads (<see cref="Shared"/>).</param>
/// <param name="MaxGHz">The highest frequency the factors were found at. Above it the lumped model itself, not only the factors, is
/// past what was checked, and the component says so.</param>
/// <param name="Basis">How the factors were found, in a few words.</param>
public sealed record PackageCorrection(string Type, double L, double C, double M, double Cm, double MaxGHz, string Basis)
{
    /// <summary>The types the factors apply to: this one, and a <c>-2</c> type with the same body and leads, whose extra video leads keep
    /// the estimate alone.</summary>
    public IReadOnlyList<string> Shared { get; init; } = [];
}

/// <summary>The solved types.</summary>
public static class PackageCorrections
{
    // Palace, driven, lumped ports at the body's face and at each lead's inner end, the flange or slug and a ground plane level with the
    // package's underside as the return; 1, 2 and 3 GHz; quality Standard with no refinement pass (the package alone fits in about 8 GB).
    // The factors are the 1 GHz values over the estimates; the lumped L and C extracted at 3 GHz differ from them by under 5 %. The
    // stored 3D values are testdata/packages/lead-coupling-3d.json.
    private const string Solve = "3D EM (Palace), package alone, 1 to 3 GHz";

    private static readonly PackageCorrection[] _all =
    [
        new("CER-780S-4", L: 1.178, C: 1.198, M: 2.046, Cm: 1.940, MaxGHz: 3, Solve) { Shared = ["CER-780S-4-2"] },
        new("TO-248-4",   L: 1.954, C: 1.388, M: 2.288, Cm: 1.766, MaxGHz: 3, Solve) { Shared = ["TO-248-4-2"] },
    ];

    public static IReadOnlyList<PackageCorrection> All => _all;

    /// <summary>The factors that apply to <paramref name="type"/>, or null when none was solved for it.</summary>
    public static PackageCorrection? Find(string? type)
        => type is null ? null : _all.FirstOrDefault(c => Same(c.Type, type) || c.Shared.Any(s => Same(s, type)));

    /// <summary>A line for a type's reference page.</summary>
    public static string Describe(string type) => Find(type) is { } c
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"corrected by 3D EM to {c.MaxGHz:0.#} GHz: L x{c.L:0.00}, C x{c.C:0.00}, M x{c.M:0.00}, Cm x{c.Cm:0.00} ({c.Basis})")
        : "not yet solved in 3D: the estimate alone";

    private static bool Same(string a, string b) => string.Equals(a, b.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);
}

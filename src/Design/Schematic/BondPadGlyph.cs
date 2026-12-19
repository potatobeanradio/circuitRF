// BONDPAD's symbol follows the pad's shape: L runs across the sheet and W up it, as the pad lies in the layout, and the pin stays at
// the centre. THE KEY IS EVERYTHING THE DRAWING SHOWS AND NOTHING ELSE (RadialStubGlyph's rule): the two half sides in whole symbol
// units, so a sweep of W or L does not build a symbol per sample.
//
// The short side keeps the square pad's size and the long one grows, to at most MaxGrowth times it; past that ratio the long side holds
// and the short one narrows, down to MinHalf. W or L that does not resolve, or is not positive, draws the square.

using CircuitRF.Core.Expressions;

namespace CircuitRF.Design.Schematic;

/// <summary>The variant of a BONDPAD's symbol: half its size along x (the pad's L) and along y (its W), in symbol units.</summary>
public sealed record BondPadGlyph(int HalfX, int HalfY)
{
    /// <summary>Half the side of a square pad's symbol.</summary>
    public const int SquareHalf = 80;

    /// <summary>The longest side a symbol takes, as a multiple of a square pad's.</summary>
    public const int MaxGrowth = 3;

    /// <summary>The narrowest half side drawn: past it the pin would fill the pad, and the ratio stops being followed.</summary>
    public const int MinHalf = 20;

    /// <summary>A square pad, which is also what a caller with no instance draws.</summary>
    public static BondPadGlyph Default { get; } = new(SquareHalf, SquareHalf);

    /// <summary>The variant of an instance with <paramref name="parameters"/>, resolved in <paramref name="nominal"/> (literals only, when
    /// null).</summary>
    public static BondPadGlyph Of(IEnumerable<EditableParameter> parameters, SchematicNominal? nominal)
    {
        var p = parameters.ToList();
        nominal ??= SchematicNominal.Empty;
        double? Value(string name)
        {
            if (p.FirstOrDefault(q => q.Name == name) is not { } q) return null;
            string? unit = UnitNormalizer.ToEngineUnit(q.Unit) is { Length: > 0 } u ? u : null;
            var (expr, inline) = unit is null ? Units.LiftInlineUnit(q.Expression) : (q.Expression, null);
            return nominal.Real(expr, unit ?? inline);
        }
        return Value("W") is { } w && Value("L") is { } l ? Of(w, l) : Default;
    }

    /// <summary>The variant of a pad <paramref name="w"/> by <paramref name="l"/>, in any one unit.</summary>
    public static BondPadGlyph Of(double w, double l)
    {
        if (!(w > 0 && l > 0 && double.IsFinite(w) && double.IsFinite(l))) return Default;
        double ratio = Math.Max(w, l) / Math.Min(w, l);
        double far = SquareHalf * Math.Min(ratio, MaxGrowth);
        int longHalf = (int)Math.Round(far), shortHalf = Math.Max(MinHalf, (int)Math.Round(far / ratio));
        return l >= w ? new(longHalf, shortHalf) : new(shortHalf, longHalf);
    }
}

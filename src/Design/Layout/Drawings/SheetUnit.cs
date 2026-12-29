// The unit a drawing sheet is dimensioned in: the technology's own unless another is asked for.
using System.Globalization;

namespace CircuitRF.Design.Layout.Drawings;

/// <param name="Word">As a sentence says it.</param>
/// <param name="PerMm">How many make a millimetre.</param>
public sealed record SheetUnit(string Name, string Word, double PerMm, string Format)
{
    public static readonly SheetUnit Mil = new("mil", "mils", 1 / 0.0254, "0.0#"), Um = new("µm", "micrometres", 1000, "0.#"), Mm = new("mm", "millimetres", 1, "0.00#");

    /// <summary>The same as <see cref="Of"/> with the unit after it.</summary>
    public string With(double mm) => $"{Of(mm)} {Name}";

    /// <summary>A length given in millimetres, in this unit; the unit itself is not written.</summary>
    public string Of(double mm)
    {
        string s = Math.Round(mm * PerMm, 6).ToString(Format, CultureInfo.InvariantCulture);
        // a rounded nought has no sign
        return s.Trim('-', '0', '.').Length == 0 ? s.TrimStart('-') : s.Replace('-', '\u2212');
    }

    /// <summary>A board's own width or height with its unit: to the nearest mil or micrometre, which is finer than a board is cut.</summary>
    public string Overall(double mm) => PerMm > 1 ? $"{Math.Round(mm * PerMm).ToString("0", CultureInfo.InvariantCulture)} {Name}" : With(mm);

    public static SheetUnit For(Technology? tech, LayoutView view) => (tech?.DefaultDisplayUnit ?? view.DisplayUnit) switch { LayoutUnit.Mil or LayoutUnit.Inch => Mil, LayoutUnit.Um => Um, _ => Mm };

    /// <summary>Reads <c>mil</c>, <c>um</c> or <c>mm</c>; null for anything else.</summary>
    public static SheetUnit? Find(string text) => text.Trim().ToLowerInvariant() switch
    {
        "mil" or "mils" => Mil, "um" or "µm" or "micron" or "microns" => Um, "mm" => Mm, _ => null,
    };
}

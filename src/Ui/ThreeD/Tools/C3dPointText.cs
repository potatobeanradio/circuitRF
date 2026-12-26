// The point notation of the typed field: "@10,6" from the previous point, "@5<45" a distance and an angle, and for a
// gesture's first point also "10,6", a coordinate on the drawing plane.
//
// Only the SPLIT is here. A part is any text the field takes elsewhere, an expression included, so a comma or a "<" inside
// brackets — max(a, b), if(a<b, a, b) — belongs to the part.

namespace CircuitRF.Ui.ThreeD.Tools;

/// <summary>A typed point, split: whether it began with <c>@</c>, whether a <c>&lt;</c> makes its second part an angle, and
/// its parts, trimmed (an empty one follows the cursor). There is always at least one part.</summary>
public readonly record struct C3dPointText(bool Relative, bool Polar, IReadOnlyList<string> Parts)
{
    public static bool IsRelative(string text) => text.AsSpan().TrimStart().StartsWith("@");

    public static C3dPointText Split(string text)
    {
        string t = text.Trim();
        bool relative = t.StartsWith('@');
        if (relative) t = t[1..];
        bool polar = false;
        var parts = new List<string>();
        int depth = 0, from = 0;
        for (int i = 0; i < t.Length; i++)
        {
            char c = t[i];
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (depth <= 0 && (c is ',' or ';' || (c == '<' && parts.Count == 0)))
            {
                polar |= c == '<';
                parts.Add(t[from..i].Trim());
                from = i + 1;
            }
        }
        parts.Add(t[from..].Trim());
        return new(relative, polar, parts);
    }
}

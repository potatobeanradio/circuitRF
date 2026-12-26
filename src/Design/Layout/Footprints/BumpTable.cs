// A bump map as a table: name, x, y and net, one bump to a row (docs/design/flip-chip.md §10). Read from whatever columns a file has, and it says
// which it took; written as name,x_um,y_um,net.

using System.Globalization;
using CircuitRF.Design.Layout.Em;
using Clipper2Lib;

namespace CircuitRF.Design.Layout.Footprints;

/// <summary>One row, µm.</summary>
public sealed record BumpRow(string Name, double X, double Y, string Net);

/// <param name="Columns">Which column each was read from, in words: <c>name from "Ball", x from "X (mm)"</c>.</param>
/// <param name="Unit">The unit its positions were in.</param>
/// <param name="Skipped">Rows with no position, by line number.</param>
public sealed record BumpTable(IReadOnlyList<BumpRow> Rows, string Columns, string Unit, IReadOnlyList<int> Skipped)
{
    private static readonly (string Unit, double Um)[] Units = [("um", 1), ("µm", 1), ("μm", 1), ("micron", 1), ("microns", 1), ("mm", 1000), ("mil", 25.4), ("mils", 25.4), ("nm", 1e-3), ("inch", 25400), ("in", 25400), ("m", 1e6)];

    private static readonly string[] NetWords = ["net", "netname", "signal", "signalname", "function"],
                                     NameWords = ["name", "bump", "bumpname", "ball", "ballname", "pad", "padname", "pin", "pinname", "pinnumber", "number", "ref", "id", "site", "no"];

    public static bool KnowsUnit(string unit) => Units.Any(u => u.Unit == unit.ToLowerInvariant());

    /// <summary>Reads a table, or says why not. A unit the file does not state is asked for: µm and mm are both usual, and a guess is wrong by a thousand.</summary>
    public static BumpTable? Read(string text, string? unit, out string? refusal)
    {
        refusal = null;
        var lines = text.Split('\n').Select((l, i) => (Text: l.Trim('\r', ' ', '\uFEFF'), Number: i + 1)).Where(l => l.Text.Length > 0 && l.Text[0] is not '#' and not '*').ToList();
        if (lines.Count == 0) { refusal = "it has no rows."; return null; }
        char? comma = new char?[] { '\t', ';', ',' }.FirstOrDefault(c => lines[^1].Text.Contains(c!.Value));
        var rows = lines.Select(l => (Cells: Split(l.Text, comma), l.Number)).ToList();

        // The header is the first row that names an x and a y.
        int head = rows.FindIndex(r => Axis(r.Cells, 'x') >= 0 && Axis(r.Cells, 'y') >= 0), x, y, net, name;
        string[] header = head >= 0 ? rows[head].Cells : [];
        if (head >= 0)
        {
            (x, y) = (Axis(header, 'x'), Axis(header, 'y'));
            net = Array.FindIndex(header, h => NetWords.Contains(Bare(h)));
            name = Array.FindIndex(header, h => NameWords.Contains(Bare(h)));
        }
        else
        {
            var first = rows[0].Cells;
            x = Enumerable.Range(0, Math.Max(0, first.Length - 1)).FirstOrDefault(i => i > 0 && Number(first[i]) is not null && Number(first[i + 1]) is not null, -1);
            if (x < 0) { refusal = "it has no header that names x and y, and its first row is not a name, x, y and a net."; return null; }
            (y, name, net) = (x + 1, x - 1, first.Length > x + 2 ? x + 2 : -1);
        }

        string? stated = head >= 0 ? UnitOf(header[x]) : null;
        if (stated is not null && head >= 0 && UnitOf(header[y]) is { } other && other != stated) { refusal = $"x is in {stated} and y in {other}."; return null; }
        if ((unit ?? stated) is not { } taken) { refusal = "it does not say what unit x and y are in."; return null; }
        double um = Units.First(u => u.Unit == taken.ToLowerInvariant()).Um;

        var found = new List<BumpRow>();
        var skipped = new List<int>();
        foreach (var (cells, number) in rows.Skip(head + 1))
        {
            if (Math.Max(x, y) >= cells.Length || Number(cells[x]) is not { } px || Number(cells[y]) is not { } py) { skipped.Add(number); continue; }
            found.Add(new BumpRow(At(cells, name) is { Length: > 0 } n ? n : $"{found.Count + 1}", Math.Round(px * um, 4), Math.Round(py * um, 4), At(cells, net)));
        }
        if (found.Count == 0) { refusal = "none of its rows has a position."; return null; }
        string Column(int k) => k < 0 ? "none" : head >= 0 ? $"\"{header[k]}\"" : $"column {k + 1}";
        return new BumpTable(found, $"name from {Column(name)}, x from {Column(x)}, y from {Column(y)}, net from {Column(net)}", taken, skipped);

        static string At(string[] cells, int k) => k >= 0 && k < cells.Length ? cells[k] : "";
        static double? Number(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null;
        // "X", "x_um", "X (mm)", "Pos X", "center-x": an axis letter that stands by itself once the unit is gone.
        static int Axis(string[] cells, char axis) => Array.FindIndex(cells, c => Words(c).Where(w => !KnowsUnit(w)).ToList() is { Count: > 0 } words
            && (words.Contains($"{axis}") || words.Any(w => w is [var a, 'c', 'o', 'o', 'r', 'd', ..] && a == axis || w == "pos" + axis || w == "center" + axis)));
        static string? UnitOf(string h) => Words(h).FirstOrDefault(KnowsUnit);
        static IEnumerable<string> Words(string h) => h.ToLowerInvariant().Split([' ', '_', '-', '(', ')', '[', ']', '/', '.'], StringSplitOptions.RemoveEmptyEntries);
        static string Bare(string h) => string.Concat(h.ToLowerInvariant().Where(char.IsLetter));
    }

    private static string[] Split(string line, char? comma)
    {
        if (comma is not { } c) return line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        bool quoted = false;
        foreach (char ch in line)
            if (ch == '"') quoted = !quoted;
            else if (ch == c && !quoted) { cells.Add(cell.ToString().Trim()); cell.Clear(); }
            else cell.Append(ch);
        cells.Add(cell.ToString().Trim());
        return [.. cells];
    }

    /// <summary>The table <see cref="Read"/> reads.</summary>
    public static string Write(IEnumerable<BumpRow> rows)
    {
        return string.Concat(rows.Select(r => string.Create(CultureInfo.InvariantCulture, $"{Quoted(r.Name)},{r.X:0.####},{r.Y:0.####},{Quoted(r.Net)}\n")).Prepend("name,x_um,y_um,net\n"));
        static string Quoted(string s) => s.Contains(',') ? $"\"{s}\"" : s;
    }

    /// <summary>The bumps drawn in a layout, in its own frame. One a map put there has the map's name for it.</summary>
    public static IReadOnlyList<BumpRow> Of(LayoutView view, string clayPath, Technology tech)
    {
        var shapes = EmGeometry.Flatten(view, clayPath, tech).Shapes;
        var types = tech.Bumps.Select(b => b.Layer).ToHashSet();
        var drawn = shapes.Where(s => types.Contains(s.Layer)).Select(s => (Box: LayoutGeometry.BboxOf(s), Shape: s)).ToList();
        double um = 1.0 / view.DbuPerMicron;
        var pin = Footprints.Bumps.PinsAt(view, clayPath, tech);
        return [.. new InsideParts.BoardFaces(tech, shapes, view.DbuPerMicron).Bumps.Select((b, k) =>
        {
            // Use the drawn circle's center for both the coordinates and the pin lookup. The polygon's
            // center can be a few nm past the pad edge, where the lookup finds the back plane instead.
            var (box, shape) = drawn.FirstOrDefault(n => n.Shape.Layer == b.Type.Layer && n.Box.Contains(b.At.X, b.At.Y));
            var (x, y) = shape is null ? (b.At.X, (double)b.At.Y) : ((box.MinX + box.MaxX) / 2.0, (box.MinY + box.MaxY) / 2.0);
            var at = shape is CircleShape circle ? (circle.Cx, circle.Cy) : b.At;
            return new BumpRow(shape?.Pin is { Length: > 0 } name ? name : $"{k + 1}", Math.Round(x * um, 4), Math.Round(y * um, 4), b.Net ?? pin(at, b.Type.On) ?? "");
        })];
    }

    /// <summary>What <see cref="Draw"/> did.</summary>
    /// <param name="Said">Names that match no pin, and bumps on another net's metal or on none.</param>
    public sealed record Drawing(IReadOnlyList<LayoutShape> Shapes, int AlreadyThere, IReadOnlyList<string> Said);

    /// <summary>A bump of a type for each row, where the layout has none yet, added to <paramref name="view"/>.</summary>
    public Drawing Draw(LayoutView view, string clayPath, Technology tech, TechBump type)
    {
        double dbu = view.DbuPerMicron;
        var pins = CellPins.Resolve(view, tech).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var have = Of(view, clayPath, tech);
        bool There(BumpRow r, BumpRow b) => Math.Abs(b.X - r.X) < 0.01 && Math.Abs(b.Y - r.Y) < 0.01;
        long radius = (long)Math.Round(type.DiameterDbu * dbu / LayoutUnits.DefaultDbuPerMicron / 2);
        var added = Rows.Where(r => !have.Any(b => There(r, b))).Select(LayoutShape (r) => new CircleShape
            { Layer = type.Layer, Cx = (long)Math.Round(r.X * dbu), Cy = (long)Math.Round(r.Y * dbu), R = radius, Pin = r.Name }).ToList();
        view.Shapes.AddRange(added);

        var now = Of(view, clayPath, tech);
        var said = Rows.Where(r => r.Net.Length > 0 && !pins.Contains(r.Net)).GroupBy(r => r.Net, StringComparer.OrdinalIgnoreCase)
                       .Select(g => $"{g.Key} matches no pin ({g.Count()} bump{(g.Count() == 1 ? "" : "s")}).").ToList();
        foreach (var row in Rows.Where(r => pins.Contains(r.Net)))
            if (now.FirstOrDefault(b => There(row, b)) is { } drawn && !drawn.Net.Equals(row.Net, StringComparison.OrdinalIgnoreCase))
                said.Add($"{row.Name} is {row.Net} in the map and on {(drawn.Net.Length > 0 ? drawn.Net + "'s metal" : "no named metal")} in the layout.");
        return new Drawing(added, Rows.Count - added.Count, said);
    }
}

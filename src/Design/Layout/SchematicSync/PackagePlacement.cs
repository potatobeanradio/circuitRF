// Framework-free. No Avalonia, no SkiaSharp.
//
// A part the schematic draws inside a package — a die, its capacitors — placed in the layout at a position in that package's
// frame. Update Layout from Schematic leaves such parts out (PackageInterior: they are not on the board), and only someone who
// knows the package's inside can say where each one goes. This is that statement, applied: `circuitrf new layout
// --from-schematic --place U1=x,y,rot` and, for a designer tool, the same call. NewInstance is the one way a new placement is
// built, shared with the layout editor's own Instance tool and drop.

using System.Globalization;
using CircuitRF.Core;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Schematic;
using static CircuitRF.Design.Layout.SchematicSync.SchematicLayoutPlanner;

namespace CircuitRF.Design.Layout.SchematicSync;

/// <summary>Places the schematic's inside-package parts in the layout, in each package's own frame.</summary>
public static class PackagePlacement
{
    /// <summary>One part and where it goes: millimetres in its package's frame (the frame `reference packages` and the package's
    /// inside are stated in, the body's centre at the origin), and a turn in degrees counter-clockwise.</summary>
    public sealed record Request(string Part, decimal XMm, decimal YMm, double RotationDeg);

    /// <summary>What a run placed and why anything was not.</summary>
    public sealed record Outcome(int Placed, int Moved, IReadOnlyList<ReportLine> Lines);

    /// <summary>
    /// A brand-new placement of <paramref name="cellRef"/> — THE shape every new instance has, from the layout editor's Instance
    /// tool, a drop from the project tree, or <see cref="Place"/>: the interface it was placed against recorded, and what it is
    /// when the gesture knows.
    /// </summary>
    /// <param name="baseDir">The folder the layout is in: <paramref name="cellRef"/> is relative to it.</param>
    public static LayoutInstance NewInstance(string cellRef, long x, long y, double rotationDegrees, bool mirrorX, string baseDir,
                                             SymbolKind? partKind = null) => new()
    {
        CellRef = cellRef, X = x, Y = y, Mag = 1.0,
        RotationDegrees = rotationDegrees,
        MirrorX = mirrorX,
        // SL3 R-sl3-4/-6: the interface this instance is being placed against.
        CellInterfaceHash = CellInterfaceHash.For(cellRef, baseDir),
        // R-fp6-2d: on the placement, never on the shared land-pattern cell.
        PartKind = partKind is { } k ? LayoutPartKind.Name(k) : null,
    };

    /// <summary>
    /// Reads <c>U1=2.5mm,-4.445mm,90</c>: the part, x and y each with a length unit (a bare number is refused — it could be
    /// micrometres or millimetres), and an optional turn in degrees.
    /// </summary>
    public static bool TryParse(string text, out Request? request, out string? error)
    {
        request = null;
        error = null;
        int eq = text.IndexOf('=');
        if (eq <= 0) { error = $"'{text}' is not part=x,y[,rotation]."; return false; }
        string part = text[..eq].Trim();
        var bits = text[(eq + 1)..].Split(',', StringSplitOptions.TrimEntries);
        if (bits.Length is < 2 or > 3) { error = $"'{text}' is not part=x,y[,rotation]."; return false; }
        var mm = new decimal[2];
        for (int i = 0; i < 2; i++)
        {
            string b = bits[i];
            if (b.Length == 0 || !char.IsLetter(b[^1]))
            {
                error = $"'{b}' in '{text}' needs a unit: '{b}mm' or '{b}um'.";
                return false;
            }
            // One DBU a nanometre, so the value comes back in nanometres.
            if (!LayoutUnits.TryParse(b, LayoutUnit.Um, 1000, out long nm)) { error = $"'{b}' in '{text}' is not a length."; return false; }
            mm[i] = nm / 1_000_000m;
        }
        double rot = 0;
        if (bits.Length == 3)
        {
            string r = bits[2].EndsWith("deg", StringComparison.OrdinalIgnoreCase) ? bits[2][..^3] : bits[2];
            if (!double.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out rot) || !double.IsFinite(rot))
            {
                error = $"'{bits[2]}' in '{text}' is not a turn in degrees.";
                return false;
            }
        }
        request = new Request(part, mm[0], mm[1], LayoutAngle.Normalize(rot));
        return true;
    }

    /// <summary>A pose in <paramref name="package"/>'s frame carried into the layout's: the package's placement applied, its
    /// mirror included (an instance is mirrored, then turned).</summary>
    public static (long X, long Y, double RotationDeg, bool MirrorX) ToLayout(PlacedPackage package, decimal xMm, decimal yMm,
                                                                              double rotationDeg, int dbuPerMicron)
    {
        var (x, y) = package.At(xMm, yMm, dbuPerMicron);
        var p = package.Placement;
        double rot = LayoutAngle.Normalize(p.RotationDegrees + (p.MirrorX ? -rotationDeg : rotationDeg));
        return ((long)Math.Round(x), (long)Math.Round(y), rot, p.MirrorX);
    }

    /// <summary>
    /// Places each requested part of <paramref name="model"/> in <paramref name="layout"/> (read from <paramref name="clayPath"/>),
    /// in the frame of the package the schematic draws it inside. A part the layout already holds is moved; a new one is linked to
    /// its schematic part by id and designator, so Update Layout keeps it up to date afterwards and LVS pairs the two. Refused,
    /// part by part and said so: a part the schematic does not have, one that is neither inside a package nor on the board of a layout with one package, a package the layout does
    /// not place, a part with no cell to place.
    /// </summary>
    public static Outcome Place(SchematicEditModel model, string schematicDir, LayoutView layout, string clayPath, Technology? technology,
                                IReadOnlyList<Request> requests)
    {
        var lines = new List<ReportLine>();
        if (requests.Count == 0) return new Outcome(0, 0, lines);
        // The cells resolved as Update Layout resolves them: a part that is a cell is in the circuit only when its cell is read.
        var extraction = NetExtractor.Extract(model, "tb", DiskCellResolver.Instance);
        var interior = PackageInterior.Of(model.Components, extraction.TestBench);
        var packages = PlacedPackages.Of(layout, clayPath, technology);
        string layoutDir = Path.GetDirectoryName(Path.GetFullPath(clayPath))!;
        int placed = 0, moved = 0;
        void No(string part, string why) => lines.Add(new ReportLine(part, $"{part} — not placed: {why}", ReportSeverity.Warning));

        foreach (var r in requests)
        {
            if (model.Components.FirstOrDefault(c => c.InstanceName == r.Part) is not { } comp) { No(r.Part, "the schematic has no such part"); continue; }
            if (!interior.Parts.TryGetValue(r.Part, out string? packageId))
            {
                // a part Update Layout has put on the board, moved in the frame of the board's one package: a line run under its lead, say
                if (packages.Count == 1 && layout.Instances.FirstOrDefault(i => i.SchematicId == r.Part) is { } onBoard)
                {
                    (onBoard.X, onBoard.Y, onBoard.RotationDegrees, onBoard.MirrorX) = ToLayout(packages[0], r.XMm, r.YMm, r.RotationDeg, layout.DbuPerMicron);
                    moved++;
                    lines.Add(new ReportLine(r.Part, string.Create(CultureInfo.InvariantCulture,
                        $"{r.Part} — moved to ({r.XMm:0.####}, {r.YMm:0.####}) mm, {r.RotationDeg:0.##}° in {packages[0].Placement.SchematicId}'s frame"), ReportSeverity.Info));
                }
                else No(r.Part, "it is not inside a package in the schematic, so Update Layout places it");
                continue;
            }
            if (packages.FirstOrDefault(p => p.Placement.SchematicId == packageId) is not { } package)
            {
                No(r.Part, $"{packageId} is not in the layout yet");
                continue;
            }
            if (comp.CellRef is not { Length: > 0 } schematicRef) { No(r.Part, "it is not a cell, and only a cell is placed inside a package"); continue; }
            string cellDir = Path.GetFullPath(Path.Combine(schematicDir, schematicRef));
            string cellRef = RefPath.ToStored(Path.GetRelativePath(layoutDir, cellDir));

            var (x, y, rot, mirror) = ToLayout(package, r.XMm, r.YMm, r.RotationDeg, layout.DbuPerMicron);
            string at = string.Create(CultureInfo.InvariantCulture,
                $"({r.XMm:0.####}, {r.YMm:0.####}) mm, {r.RotationDeg:0.##}° in {packageId}'s frame");
            int index = layout.Instances.FindIndex(i => i.SchematicId == r.Part);
            if (index >= 0)
            {
                var inst = layout.Instances[index];
                (inst.X, inst.Y, inst.RotationDegrees, inst.MirrorX, inst.Side) = (x, y, rot, mirror, package.Placement.Side);
                moved++;
                lines.Add(new ReportLine(r.Part, $"{r.Part} — moved to {at}", ReportSeverity.Info));
                continue;
            }
            var made = NewInstance(cellRef, x, y, rot, mirror, layoutDir);
            made.SchematicId = r.Part;
            made.RefDes = r.Part;
            made.Side = package.Placement.Side;
            layout.Instances.Add(made);
            placed++;
            lines.Add(new ReportLine(r.Part, $"{r.Part} — placed at {at}", ReportSeverity.Info));
        }
        return new Outcome(placed, moved, lines);
    }
}
